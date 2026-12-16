using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;

namespace Brightstar.Core.Automation;

/// <summary>UI Automation client that harvests visible interactive controls from a foreground window.</summary>
public sealed class UiAutomationService : IUiAutomationService
{
    /// <summary>Upper bound for raw candidates inspected, to stay fast on huge windows.</summary>
    private const int MaxRawCandidates = 400;

    public Task<IReadOnlyList<UiElementInfo>> GetForegroundElementsAsync(CancellationToken cancellationToken = default)
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        return hwnd == IntPtr.Zero
            ? Task.FromResult<IReadOnlyList<UiElementInfo>>(Array.Empty<UiElementInfo>())
            : GetElementsAsync(hwnd, cancellationToken);
    }

    public Task<IReadOnlyList<UiElementInfo>> GetElementsAsync(IntPtr windowHandle, CancellationToken cancellationToken = default)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return Task.FromResult<IReadOnlyList<UiElementInfo>>(Array.Empty<UiElementInfo>());
        }

        return Task.Run(() => Harvest(windowHandle, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<UiElementInfo> Harvest(IntPtr windowHandle, CancellationToken cancellationToken)
    {
        try
        {
            var root = AutomationElement.FromHandle(windowHandle);
            if (root is null)
            {
                return Array.Empty<UiElementInfo>();
            }

            var condition = new PropertyCondition(AutomationElement.IsControlElementProperty, true);
            var elements = root.FindAll(TreeScope.Descendants, condition);

            var candidates = new List<UiElementCandidate>(128);
            for (var i = 0; i < elements.Count && candidates.Count < MaxRawCandidates; i++)
            {
                if ((i & 15) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var candidate = TryReadCandidate(elements[i]);
                if (candidate is not null)
                {
                    candidates.Add(candidate);
                }
            }

            return UiElementFilter.Filter(candidates);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // The foreground window can disappear at any moment. An empty list is a valid result.
            return Array.Empty<UiElementInfo>();
        }
    }

    private static UiElementCandidate? TryReadCandidate(AutomationElement element)
    {
        try
        {
            var info = element.Current;

            // Read IsPassword first and drop the element immediately when true.
            if (info.IsPassword)
            {
                return null;
            }

            var controlType = UiElementFilter.NormalizeControlType(info.ControlType?.ProgrammaticName);
            if (!UiElementFilter.InteractiveControlTypesContains(controlType))
            {
                return null;
            }

            if (info.IsOffscreen || !info.IsEnabled)
            {
                return null;
            }

            var rect = info.BoundingRectangle;
            if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1 || double.IsInfinity(rect.Width) || double.IsInfinity(rect.Height))
            {
                return null;
            }

            var bounds = new ScreenRect(
                (int)Math.Round(rect.X),
                (int)Math.Round(rect.Y),
                (int)Math.Round(rect.Width),
                (int)Math.Round(rect.Height));

            if (bounds.IsEmpty)
            {
                return null;
            }

            return new UiElementCandidate(
                controlType,
                info.Name ?? string.Empty,
                bounds,
                info.IsEnabled,
                info.IsOffscreen,
                IsPassword: false,
                info.IsKeyboardFocusable,
                info.AutomationId);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
