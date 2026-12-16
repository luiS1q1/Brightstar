using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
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
/// Captures the active monitor with DXGI Desktop Duplication. The D3D11 device, immediate context,
/// staging texture and output duplication are kept alive per monitor, so a capture does not rebuild
/// the whole DXGI stack every time. When the desktop is static and AcquireNextFrame times out, the
/// last valid frame of the same monitor is returned immediately. GDI remains the last fallback.
/// The result is scaled to at most <c>maxEdge</c> pixels and encoded as JPEG.
/// </summary>
public sealed class DxgiScreenCaptureService : IScreenCaptureService, IDisposable
{
    private const int AcquireTimeoutMs = 50;
    private const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);

    private readonly int _maxEdge;
    private readonly int _jpegQuality;
    private readonly object _gate = new();

    private DuplicationSession? _session;
    private Bitmap? _lastFrame;
    private string _lastFrameDeviceName = string.Empty;
    private ScreenRect _lastFrameBounds;
    private ScreenFrame? _lastEncodedFrame;
    private bool _disposed;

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

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            Bitmap? source = null;
            string backend;

            try
            {
                var outcome = CaptureWithDxgiLocked(monitor, cancellationToken);
                if (outcome.CachedFrame is not null)
                {
                    // Static desktop: no new frame arrived within the short timeout. Return the
                    // last valid frame of this monitor immediately instead of waiting or using GDI.
                    stopwatch.Stop();
                    return outcome.CachedFrame with { CaptureMilliseconds = stopwatch.Elapsed.TotalMilliseconds };
                }

                source = outcome.Bitmap ?? throw new InvalidOperationException("DXGI capture returned no frame.");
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

                try
                {
                    source = CaptureWithGdi(monitor);
                    backend = "GDI Fallback";
                }
                catch
                {
                    if (TryGetCachedFrameLocked(monitor, out var cached))
                    {
                        stopwatch.Stop();
                        return cached with { CaptureMilliseconds = stopwatch.Elapsed.TotalMilliseconds };
                    }

                    throw;
                }
            }

            try
            {
                var encoded = EncodeJpeg(source, _maxEdge, _jpegQuality);
                stopwatch.Stop();

                var frame = new ScreenFrame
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

                RememberFrameLocked(monitor, source, frame);
                source = null; // Ownership moved to the frame cache.
                return frame;
            }
            finally
            {
                source?.Dispose();
            }
        }
    }

    // ---------------------------------------------------------------------
    // Long-lived DXGI duplication per monitor
    // ---------------------------------------------------------------------

    private DxgiOutcome CaptureWithDxgiLocked(MonitorInfo monitor, CancellationToken cancellationToken)
    {
        var session = EnsureSessionLocked(monitor, cancellationToken);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var bitmap = TryCaptureFrameLocked(session, cancellationToken);
                if (bitmap is not null)
                {
                    return new DxgiOutcome(bitmap, null);
                }

                // DXGI_ERROR_WAIT_TIMEOUT: the desktop is static. Return the cached frame at once.
                if (TryGetCachedFrameLocked(monitor, out var cached))
                {
                    return new DxgiOutcome(null, cached);
                }

                // First capture without a cached frame: try once more before falling back to GDI.
                if (attempt == 0)
                {
                    continue;
                }

                throw new InvalidOperationException("DXGI Desktop Duplication did not deliver a frame.");
            }
            catch (DuplicationLostException)
            {
                // ACCESS_LOST / INVALID_CALL / device errors: rebuild the duplication once.
                ResetSessionLocked();
                if (attempt == 0)
                {
                    session = EnsureSessionLocked(monitor, cancellationToken);
                    continue;
                }

                throw;
            }
        }

        throw new InvalidOperationException("DXGI Desktop Duplication did not deliver a frame.");
    }

    private DuplicationSession EnsureSessionLocked(MonitorInfo monitor, CancellationToken cancellationToken)
    {
        if (_session is not null && _session.Matches(monitor))
        {
            return _session;
        }

        ResetSessionLocked();
        _session = CreateSession(monitor, cancellationToken);
        return _session;
    }

    private void ResetSessionLocked()
    {
        _session?.Dispose();
        _session = null;
    }

    private static DuplicationSession CreateSession(MonitorInfo monitor, CancellationToken cancellationToken)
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

                        ID3D11DeviceContext? context = null;
                        IDXGIOutputDuplication? duplication = null;
                        try
                        {
                            context = device.ImmediateContext;
                            duplication = output1.DuplicateOutput(device);

                            var deviceName = description.DeviceName?.TrimEnd('\0') ?? string.Empty;
                            var rect = description.DesktopCoordinates;
                            var bounds = new ScreenRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                            return new DuplicationSession(device, context, duplication, deviceName, bounds);
                        }
                        catch
                        {
                            duplication?.Dispose();
                            context?.Dispose();
                            device.Dispose();
                            throw;
                        }
                    }
                }
            }
        }

        throw new InvalidOperationException("No DXGI output matches the requested monitor.");
    }

    private static unsafe Bitmap? TryCaptureFrameLocked(DuplicationSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var acquireResult = session.Duplication.AcquireNextFrame(AcquireTimeoutMs, out _, out var desktopResource);
        if (acquireResult.Code == DxgiErrorWaitTimeout)
        {
            desktopResource?.Dispose();
            return null;
        }

        if (acquireResult.Failure || desktopResource is null)
        {
            desktopResource?.Dispose();
            throw new DuplicationLostException(acquireResult.Code);
        }

        try
        {
            using var texture = desktopResource.QueryInterface<ID3D11Texture2D>();
            var textureDescription = texture.Description;
            var width = checked((int)textureDescription.Width);
            var height = checked((int)textureDescription.Height);
            if (width <= 0 || height <= 0)
            {
                throw new InvalidOperationException("DXGI frame has empty dimensions.");
            }

            session.EnsureStaging(width, height);
            var staging = session.Staging;
            session.Context.CopyResource(staging, texture);

            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            try
            {
                var mapped = session.Context.Map(staging, 0, Vortice.Direct3D11.MapMode.Read, Vortice.Direct3D11.MapFlags.None);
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
                    session.Context.Unmap(staging, 0);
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
            session.Duplication.ReleaseFrame();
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

    // ---------------------------------------------------------------------
    // Frame cache
    // ---------------------------------------------------------------------

    private void RememberFrameLocked(MonitorInfo monitor, Bitmap source, ScreenFrame frame)
    {
        _lastFrame?.Dispose();
        _lastFrame = source;
        _lastFrameDeviceName = monitor.DeviceName;
        _lastFrameBounds = monitor.Bounds;
        _lastEncodedFrame = frame;
    }

    private bool TryGetCachedFrameLocked(MonitorInfo monitor, out ScreenFrame frame)
    {
        if (_lastEncodedFrame is not null &&
            _lastFrameBounds == monitor.Bounds &&
            (string.IsNullOrEmpty(_lastFrameDeviceName) ||
             string.IsNullOrEmpty(monitor.DeviceName) ||
             string.Equals(_lastFrameDeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase)))
        {
            frame = _lastEncodedFrame;
            return true;
        }

        frame = null!;
        return false;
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

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ResetSessionLocked();
            _lastFrame?.Dispose();
            _lastFrame = null;
            _lastEncodedFrame = null;
        }
    }

    private readonly record struct DxgiOutcome(Bitmap? Bitmap, ScreenFrame? CachedFrame);

    private sealed class DuplicationLostException : Exception
    {
        public DuplicationLostException(int code)
            : base($"DXGI Desktop Duplication lost the output (0x{code:X8}).")
        {
            Code = code;
        }

        public int Code { get; }
    }

    private sealed class DuplicationSession : IDisposable
    {
        private ID3D11Texture2D? _staging;
        private int _stagingWidth;
        private int _stagingHeight;

        public DuplicationSession(
            ID3D11Device device,
            ID3D11DeviceContext context,
            IDXGIOutputDuplication duplication,
            string deviceName,
            ScreenRect bounds)
        {
            Device = device;
            Context = context;
            Duplication = duplication;
            DeviceName = deviceName;
            Bounds = bounds;
        }

        public ID3D11Device Device { get; }

        public ID3D11DeviceContext Context { get; }

        public IDXGIOutputDuplication Duplication { get; }

        public string DeviceName { get; }

        public ScreenRect Bounds { get; }

        public ID3D11Texture2D Staging =>
            _staging ?? throw new InvalidOperationException("Staging texture is not initialized.");

        public bool Matches(MonitorInfo monitor)
        {
            if (Bounds != monitor.Bounds)
            {
                return false;
            }

            if (string.IsNullOrEmpty(DeviceName) || string.IsNullOrEmpty(monitor.DeviceName))
            {
                return true;
            }

            return string.Equals(DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase);
        }

        public void EnsureStaging(int width, int height)
        {
            if (_staging is not null && _stagingWidth == width && _stagingHeight == height)
            {
                return;
            }

            _staging?.Dispose();
            _staging = null;

            var stagingDescription = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            };

            _staging = Device.CreateTexture2D(stagingDescription);
            _stagingWidth = width;
            _stagingHeight = height;
        }

        public void Dispose()
        {
            _staging?.Dispose();
            _staging = null;
            Duplication.Dispose();
            Context.Dispose();
            Device.Dispose();
        }
    }
}
