namespace Brightstar.Core.Models;

/// <summary>A captured monitor frame, JPEG encoded and scaled for a multimodal model.</summary>
public sealed record ScreenFrame
{
    public required byte[] JpegBytes { get; init; }
    public required int ImageWidth { get; init; }
    public required int ImageHeight { get; init; }

    /// <summary>Physical monitor bounds in virtual-screen pixels (the coordinate space of the capture).</summary>
    public required ScreenRect MonitorBounds { get; init; }

    public required int SourceWidth { get; init; }
    public required int SourceHeight { get; init; }

    /// <summary>"DXGI Desktop Duplication" or "GDI Fallback".</summary>
    public required string Backend { get; init; }

    public double CaptureMilliseconds { get; init; }

    public string ContentType => "image/jpeg";
}
