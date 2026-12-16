using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;

namespace Brightstar.Core.Automation;

/// <summary>
/// UI Automation client that harvests visible interactive controls from a foreground window.
/// A CacheRequest fetches all needed properties in one cross-process batch, so reading a large
/// Chrome/Electron tree does not trigger hundreds of individual COM calls. A hard time budget
/// keeps the harvest loop short even for very large trees. Password fields are always excluded first.
/// </summary>
public sealed class UiAutomationService : IUiAutomationService
{
    /// <summary>Upper bound for raw candidates inspected, to stay fast on huge windows.</summary>
    public const int MaxRawCandidates = 400;

    /// <summary>Hard time budget for the harvest loop in milliseconds.</summary>
    public const int HarvestBudgetMs = 250;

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

    /// <summary>True when the harvest loop has used up its time budget.</summary>
    public static bool IsHarvestBudgetExceeded(long elapsedMilliseconds) =>
        elapsedMilliseconds >= HarvestBudgetMs;

    /// <summary>
    /// Builds a candidate from already cached UIA property values. Pure and unit-testable.
    /// Password fields are rejected first, before any other property is considered.
    /// </summary>
    public static UiElementCandidate? TryBuildCandidate(
        bool isPassword,
        string? controlTypeName,
        bool isOffscreen,
        bool isEnabled,
        Rect boundingRectangle,
        string? name,
        string? automationId,
        bool isKeyboardFocusable = false)
    {
        // Strict password protection: drop the element immediately when IsPassword is true.
        if (isPassword)
        {
            return null;
        }

        var controlType = UiElementFilter.NormalizeControlType(controlTypeName);
        if (!UiElementFilter.InteractiveControlTypesContains(controlType))
        {
            return null;
        }

        if (isOffscreen || !isEnabled)
        {
            return null;
        }

        var rect = boundingRectangle;
        if (rect.IsEmpty ||
            rect.Width < 1 ||
            rect.Height < 1 ||
            double.IsInfinity(rect.Width) ||
            double.IsInfinity(rect.Height) ||
            double.IsNaN(rect.Width) ||
            double.IsNaN(rect.Height))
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
            name ?? string.Empty,
            bounds,
            isEnabled,
            isOffscreen,
            IsPassword: false,
            isKeyboardFocusable,
            automationId);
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

            var cache = new CacheRequest
            {
                TreeScope = TreeScope.Element,
                AutomationElementMode = AutomationElementMode.None
            };
            cache.Add(AutomationElement.IsPasswordProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.IsKeyboardFocusableProperty);

            var condition = new PropertyCondition(AutomationElement.IsControlElementProperty, true);
            AutomationElementCollection elements;
            using (cache.Activate())
            {
                elements = root.FindAll(TreeScope.Descendants, condition);
            }

            var stopwatch = Stopwatch.StartNew();
            var candidates = new List<UiElementCandidate>(128);
            for (var i = 0; i < elements.Count && candidates.Count < MaxRawCandidates; i++)
            {
                if ((i & 15) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (IsHarvestBudgetExceeded(stopwatch.ElapsedMilliseconds))
                {
                    break;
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
            // Read only cached properties. No element.Current.* call is made here.
            var cached = element.Cached;
            return TryBuildCandidate(
                cached.IsPassword,
                cached.ControlType?.ProgrammaticName,
                cached.IsOffscreen,
                cached.IsEnabled,
                cached.BoundingRectangle,
                cached.Name,
                cached.AutomationId,
                cached.IsKeyboardFocusable);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
