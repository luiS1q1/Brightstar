using Brightstar.Core.Models;

namespace Brightstar.Core.Automation;

/// <summary>Reads visible, interactive UI Automation elements from a top-level window.</summary>
public interface IUiAutomationService
{
    Task<IReadOnlyList<UiElementInfo>> GetForegroundElementsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UiElementInfo>> GetElementsAsync(IntPtr windowHandle, CancellationToken cancellationToken = default);
}
