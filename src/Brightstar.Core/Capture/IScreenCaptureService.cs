using Brightstar.Core.Models;

namespace Brightstar.Core.Capture;

/// <summary>Captures the active monitor or a specific monitor as a scaled JPEG.</summary>
public interface IScreenCaptureService
{
    Task<ScreenFrame> CaptureActiveMonitorAsync(CancellationToken cancellationToken = default);

    Task<ScreenFrame> CaptureMonitorAsync(MonitorInfo monitor, CancellationToken cancellationToken = default);
}
