using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;
using GdiInterpolationMode = System.Drawing.Drawing2D.InterpolationMode;

namespace Brightstar.Core.Capture;

/// <summary>
/// Captures the active monitor with DXGI Desktop Duplication. Falls back to GDI screen copy
/// when Desktop Duplication is unavailable (for example in some remote sessions).
/// The result is scaled to at most <c>maxEdge</c> pixels and encoded as JPEG.
/// </summary>
public sealed class DxgiScreenCaptureService : IScreenCaptureService
{
    private readonly int _maxEdge;
    private readonly int _jpegQuality;

    public DxgiScreenCaptureService(int maxEdge = 1280, int jpegQuality = 75)
    {
        if (maxEdge < 64) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        if (jpegQuality is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(jpegQuality));

        _maxEdge = maxEdge;
        _jpegQuality = jpegQuality;
    }

    public Task<ScreenFrame> CaptureActiveMonitorAsync(CancellationToken cancellationToken = default)
    {
        var monitor = MonitorService.GetActiveMonitor();
        return CaptureMonitorAsync(monitor, cancellationToken);
    }

    public Task<ScreenFrame> CaptureMonitorAsync(MonitorInfo monitor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (monitor.Bounds.IsEmpty)
        {
            throw new ArgumentException("Monitor bounds must not be empty.", nameof(monitor));
        }

        return Task.Run(() => CaptureCore(monitor, cancellationToken), cancellationToken);
    }

    private ScreenFrame CaptureCore(MonitorInfo monitor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();

        Bitmap? source = null;
        string backend;

        try
        {
            source = CaptureWithDxgi(monitor, cancellationToken);
            backend = "DXGI Desktop Duplication";
        }
        catch (OperationCanceledException)
        {
            source?.Dispose();
            throw;
        }
        catch
        {
            source?.Dispose();
            source = null;
            cancellationToken.ThrowIfCancellationRequested();
            source = CaptureWithGdi(monitor);
            backend = "GDI Fallback";
        }

        using (source)
        {
            var encoded = EncodeJpeg(source, _maxEdge, _jpegQuality);
            stopwatch.Stop();

            return new ScreenFrame
            {
                JpegBytes = encoded.Bytes,
                ImageWidth = encoded.Width,
                ImageHeight = encoded.Height,
                MonitorBounds = monitor.Bounds,
                SourceWidth = source.Width,
                SourceHeight = source.Height,
                Backend = backend,
                CaptureMilliseconds = stopwatch.Elapsed.TotalMilliseconds
            };
        }
    }

    private static unsafe Bitmap CaptureWithDxgi(MonitorInfo monitor, CancellationToken cancellationToken)
    {
        using var factory = CreateDXGIFactory1<IDXGIFactory1>();
        if (factory is null)
        {
            throw new InvalidOperationException("DXGI factory could not be created.");
        }

        for (uint adapterIndex = 0; ; adapterIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var adapterResult = factory.EnumAdapters1(adapterIndex, out var adapter);
            if (adapterResult.Failure)
            {
                break;
            }

            using (adapter)
            {
                for (uint outputIndex = 0; ; outputIndex++)
                {
                    var outputResult = adapter.EnumOutputs(outputIndex, out var output);
                    if (outputResult.Failure)
                    {
                        break;
                    }

                    using (output)
                    {
                        var description = output.Description;
                        if (!description.AttachedToDesktop || !MatchesMonitor(description, monitor))
                        {
                            continue;
                        }

                        using var output1 = output.QueryInterface<IDXGIOutput1>();
                        var deviceResult = D3D11CreateDevice(
                            adapter,
                            DriverType.Unknown,
                            DeviceCreationFlags.BgraSupport,
                            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                            out var device);

                        if (deviceResult.Failure || device is null)
                        {
                            throw new InvalidOperationException($"D3D11CreateDevice failed: {deviceResult}.");
                        }

                        using (device)
                        using (var duplication = output1.DuplicateOutput(device))
                        using (var context = device.ImmediateContext)
                        {
                            return CaptureFrame(duplication, device, context, cancellationToken);
                        }
                    }
                }
            }
        }

        throw new InvalidOperationException("No DXGI output matches the requested monitor.");
    }

    private static unsafe Bitmap CaptureFrame(
        IDXGIOutputDuplication duplication,
        ID3D11Device device,
        ID3D11DeviceContext context,
        CancellationToken cancellationToken)
    {
        IDXGIResource? desktopResource = null;
        var frameAcquired = false;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var acquireResult = duplication.AcquireNextFrame(350, out _, out desktopResource);
            if (acquireResult.Success && desktopResource is not null)
            {
                frameAcquired = true;
                break;
            }

            // DXGI_ERROR_WAIT_TIMEOUT = 0x887A0027. Retry a few times; a fresh duplication normally delivers a frame.
            if (acquireResult.Code != unchecked((int)0x887A0027))
            {
                desktopResource?.Dispose();
                desktopResource = null;
                break;
            }
        }

        if (!frameAcquired || desktopResource is null)
        {
            throw new InvalidOperationException("DXGI Desktop Duplication did not deliver a frame.");
        }

        try
        {
            using var texture = desktopResource.QueryInterface<ID3D11Texture2D>();
            var textureDescription = texture.Description;
            var width = checked((int)textureDescription.Width);
            var height = checked((int)textureDescription.Height);

            var stagingDescription = new Texture2DDescription
            {
                Width = textureDescription.Width,
                Height = textureDescription.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            };

            using var staging = device.CreateTexture2D(stagingDescription);
            context.CopyResource(staging, texture);

            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            try
            {
                var mapped = context.Map(staging, 0, Vortice.Direct3D11.MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    var data = bitmap.LockBits(
                        new Rectangle(0, 0, width, height),
                        ImageLockMode.WriteOnly,
                        PixelFormat.Format32bppRgb);

                    try
                    {
                        var rowBytes = width * 4;
                        var sourceStride = checked((int)mapped.RowPitch);
                        var destinationStride = data.Stride;
                        var sourceBase = (byte*)mapped.DataPointer;
                        var destinationBase = (byte*)data.Scan0;

                        for (var y = 0; y < height; y++)
                        {
                            Buffer.MemoryCopy(
                                sourceBase + (long)y * sourceStride,
                                destinationBase + (long)y * destinationStride,
                                rowBytes,
                                rowBytes);
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                }
                finally
                {
                    context.Unmap(staging, 0);
                }
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }

            return bitmap;
        }
        finally
        {
            desktopResource.Dispose();
            duplication.ReleaseFrame();
        }
    }

    private static Bitmap CaptureWithGdi(MonitorInfo monitor)
    {
        var width = monitor.Bounds.Width;
        var height = monitor.Bounds.Height;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(
                new Point(monitor.Bounds.X, monitor.Bounds.Y),
                new Point(0, 0),
                new Size(width, height),
                CopyPixelOperation.SourceCopy | CopyPixelOperation.CaptureBlt);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static bool MatchesMonitor(OutputDescription description, MonitorInfo monitor)
    {
        var deviceName = description.DeviceName?.TrimEnd('\0');
        if (!string.IsNullOrEmpty(deviceName) &&
            string.Equals(deviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var rect = description.DesktopCoordinates;
        return rect.Left == monitor.Bounds.Left &&
               rect.Top == monitor.Bounds.Top &&
               rect.Right == monitor.Bounds.Right &&
               rect.Bottom == monitor.Bounds.Bottom;
    }

    private static (byte[] Bytes, int Width, int Height) EncodeJpeg(Bitmap source, int maxEdge, int quality)
    {
        var longest = Math.Max(source.Width, source.Height);
        var scale = Math.Min(1.0, maxEdge / (double)longest);
        var targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale, MidpointRounding.AwayFromZero));
        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale, MidpointRounding.AwayFromZero));

        using var target = new Bitmap(targetWidth, targetHeight, PixelFormat.Format24bppRgb);
        target.SetResolution(96f, 96f);

        using (var graphics = Graphics.FromImage(target))
        {
            graphics.InterpolationMode = scale < 1.0 ? GdiInterpolationMode.HighQualityBicubic : GdiInterpolationMode.Bilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, targetWidth, targetHeight),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel);
        }

        var jpegEncoder = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(codec => codec.FormatID == ImageFormat.Jpeg.Guid)
            ?? throw new InvalidOperationException("JPEG encoder is not available.");

        using var encoderParameters = new EncoderParameters(1);
        encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);

        using var stream = new MemoryStream(64 * 1024);
        target.Save(stream, jpegEncoder, encoderParameters);
        return (stream.ToArray(), targetWidth, targetHeight);
    }
}
