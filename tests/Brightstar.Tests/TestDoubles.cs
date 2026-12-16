using Brightstar.Core.Actions;
using Brightstar.Core.Audio;
using Brightstar.Core.Automation;
using Brightstar.Core.Capture;
using Brightstar.Core.Configuration;
using Brightstar.Core.Input;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;
using Brightstar.Core.Speech;

namespace Brightstar.Tests;

internal sealed class FakeScreenCaptureService : IScreenCaptureService
{
    private readonly ScreenFrame _frame;

    public FakeScreenCaptureService(ScreenFrame? frame = null)
    {
        _frame = frame ?? CreateFrame();
    }

    public int CaptureCount { get; private set; }

    public static ScreenFrame CreateFrame(ScreenRect? bounds = null, byte tag = 1)
    {
        var monitorBounds = bounds ?? new ScreenRect(0, 0, 2000, 1000);
        return new ScreenFrame
        {
            JpegBytes = [tag, 1, 2, 3],
            ImageWidth = 1000,
            ImageHeight = 500,
            MonitorBounds = monitorBounds,
            SourceWidth = monitorBounds.Width,
            SourceHeight = monitorBounds.Height,
            Backend = "Fake"
        };
    }

    public Task<ScreenFrame> CaptureActiveMonitorAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CaptureCount++;
        return Task.FromResult(_frame);
    }

    public Task<ScreenFrame> CaptureMonitorAsync(MonitorInfo monitor, CancellationToken cancellationToken = default) =>
        CaptureActiveMonitorAsync(cancellationToken);
}

internal sealed class FakeUiAutomationService : IUiAutomationService
{
    public IReadOnlyList<UiElementInfo> Elements { get; set; } = Array.Empty<UiElementInfo>();

    public int Calls { get; private set; }

    public Task<IReadOnlyList<UiElementInfo>> GetForegroundElementsAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(Elements);
    }

    public Task<IReadOnlyList<UiElementInfo>> GetElementsAsync(IntPtr windowHandle, CancellationToken cancellationToken = default) =>
        GetForegroundElementsAsync(cancellationToken);
}

internal sealed class FakeInputEngine : IInputEngine
{
    public List<ScreenPoint> Clicks { get; } = new();
    public List<ScreenPoint> DoubleClicks { get; } = new();
    public List<ScreenPoint> RightClicks { get; } = new();
    public List<ScreenPoint> Moves { get; } = new();
    public List<(ScreenPoint? Point, int Vertical, int Horizontal)> Scrolls { get; } = new();
    public List<HotkeyGesture> Hotkeys { get; } = new();
    public List<string> TypedTexts { get; } = new();
    public List<VolumeCommand> Volumes { get; } = new();
    public int ReleaseAllCount { get; private set; }

    public Task MoveAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        Moves.Add(point);
        return Task.CompletedTask;
    }

    public Task ClickAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Clicks.Add(point);
        return Task.CompletedTask;
    }

    public Task DoubleClickAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DoubleClicks.Add(point);
        return Task.CompletedTask;
    }

    public Task RightClickAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RightClicks.Add(point);
        return Task.CompletedTask;
    }

    public Task ScrollAsync(ScreenPoint? point, int verticalNotches, int horizontalNotches = 0, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Scrolls.Add((point, verticalNotches, horizontalNotches));
        return Task.CompletedTask;
    }

    public Task HotkeyAsync(HotkeyGesture gesture, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Hotkeys.Add(gesture);
        return Task.CompletedTask;
    }

    public Task TypeTextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TypedTexts.Add(text);
        return Task.CompletedTask;
    }

    public Task VolumeAsync(VolumeCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Volumes.Add(command);
        return Task.CompletedTask;
    }

    public void ReleaseAll() => ReleaseAllCount++;
}

internal sealed class FakeCursorOverlay : ICursorOverlay
{
    public bool IsVisible { get; private set; }
    public List<(ScreenPoint Start, ScreenPoint Target, string? Label)> Shows { get; } = new();
    public List<(ScreenPoint Target, string? Label)> Moves { get; } = new();
    public List<TimeSpan?> ShowGlideDurations { get; } = new();
    public int Pulses { get; private set; }
    public int Hides { get; private set; }
    public string? Label { get; private set; }

    public Task ShowAsync(
        ScreenPoint startPhysical,
        ScreenPoint targetPhysical,
        string? label = null,
        TimeSpan? glideDuration = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Shows.Add((startPhysical, targetPhysical, label));
        ShowGlideDurations.Add(glideDuration);
        Label = label;
        IsVisible = true;
        return Task.CompletedTask;
    }

    public Task MoveToAsync(
        ScreenPoint targetPhysical,
        string? label = null,
        TimeSpan? glideDuration = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Moves.Add((targetPhysical, label));
        Label = label;
        IsVisible = true;
        return Task.CompletedTask;
    }

    public Task PulseClickAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Pulses++;
        return Task.CompletedTask;
    }

    public void SetLabel(string? label) => Label = label;

    public void Hide()
    {
        Hides++;
        IsVisible = false;
    }

    public void HideImmediately()
    {
        Hides++;
        IsVisible = false;
    }
}

internal sealed class FakeOverlayService : IOverlayService
{
    public FakeOverlayService(FakeCursorOverlay? cursor = null)
    {
        CursorFake = cursor ?? new FakeCursorOverlay();
        Cursor = CursorFake;
    }

    public AgentVisualState CurrentState { get; private set; } = AgentVisualState.Hidden;

    public ICursorOverlay Cursor { get; }

    public FakeCursorOverlay CursorFake { get; }

    public List<string> Texts { get; } = new();

    public int HideAllCount { get; private set; }

    public void SetState(AgentVisualState state)
    {
        if (state != AgentVisualState.Text)
        {
            CurrentState = state;
        }
    }

    public void ShowText(string text)
    {
        Texts.Add(text);
        CurrentState = AgentVisualState.Text;
    }

    public void ShowText(string text, TimeSpan duration) => ShowText(text);

    public void HideTop() => CurrentState = AgentVisualState.Hidden;

    public void HideAll()
    {
        HideAllCount++;
        CurrentState = AgentVisualState.Hidden;
        Cursor.HideImmediately();
    }
}

internal sealed class FakeGrounder : IGrounderProvider
{
    private readonly Queue<GroundingResult> _results = new();

    public List<GroundingRequest> Requests { get; } = new();

    public Exception? ThrowOnLocate { get; set; }

    public string ProviderName => "Fake Grounder";

    public void Enqueue(params GroundingResult[] results)
    {
        foreach (var result in results)
        {
            _results.Enqueue(result);
        }
    }

    public Task<GroundingResult> LocateAsync(GroundingRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        if (ThrowOnLocate is not null)
        {
            throw ThrowOnLocate;
        }

        return Task.FromResult(_results.Count == 0 ? new GroundingResult(false, 0, 0) : _results.Dequeue());
    }
}

internal sealed class FakeRouterProvider : IRouterProvider
{
    private readonly Queue<RouterResult> _results = new();

    public List<RouterRequest> Requests { get; } = new();

    public Exception? ThrowOnRoute { get; set; }

    public string ProviderName => "Fake Router";

    public void Enqueue(params RouterResult[] results)
    {
        foreach (var result in results)
        {
            _results.Enqueue(result);
        }
    }

    public Task<RouterResult> RouteAsync(RouterRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        if (ThrowOnRoute is not null)
        {
            throw ThrowOnRoute;
        }

        return Task.FromResult(_results.Count > 0 ? _results.Dequeue() : new RouterResult(RouterRoute.Fast));
    }
}

internal sealed class FakeFastBrainProvider : IFastBrainProvider
{
    private readonly Queue<FastBrainResult> _planResults = new();
    private readonly Queue<InterruptionResult> _interruptionResults = new();

    public List<FastBrainRequest> PlanRequests { get; } = new();
    public List<InterruptionRequest> InterruptionRequests { get; } = new();

    public Exception? ThrowOnPlan { get; set; }
    public Exception? ThrowOnInterruption { get; set; }

    public string ProviderName => "Fake Fast Brain";

    public void EnqueuePlan(params FastBrainResult[] results)
    {
        foreach (var result in results)
        {
            _planResults.Enqueue(result);
        }
    }

    public void EnqueueInterruption(params InterruptionResult[] results)
    {
        foreach (var result in results)
        {
            _interruptionResults.Enqueue(result);
        }
    }

    public Task<FastBrainResult> PlanAsync(FastBrainRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlanRequests.Add(request);
        if (ThrowOnPlan is not null)
        {
            throw ThrowOnPlan;
        }

        return Task.FromResult(_planResults.Count > 0
            ? _planResults.Dequeue()
            : new FastBrainResult([new DoneAction("Fertig.")]));
    }

    public Task<InterruptionResult> EvaluateInterruptionAsync(InterruptionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        InterruptionRequests.Add(request);
        if (ThrowOnInterruption is not null)
        {
            throw ThrowOnInterruption;
        }

        return Task.FromResult(_interruptionResults.Count > 0
            ? _interruptionResults.Dequeue()
            : new InterruptionResult(InterruptionOutcome.Abort, Array.Empty<AgentAction>()));
    }
}

internal sealed class FakeSlowBrainProvider : ISlowBrainProvider
{
    private readonly Queue<SlowBrainTurn> _turns = new();

    public List<SlowBrainRequest> Requests { get; } = new();

    public Exception? ThrowOnPlan { get; set; }

    public Func<SlowBrainRequest, CancellationToken, Task<SlowBrainTurn>>? Handler { get; set; }

    public string ProviderName => "Fake Slow Brain";

    public void Enqueue(params SlowBrainTurn[] turns)
    {
        foreach (var turn in turns)
        {
            _turns.Enqueue(turn);
        }
    }

    public Task<SlowBrainTurn> PlanNextAsync(SlowBrainRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        if (ThrowOnPlan is not null)
        {
            throw ThrowOnPlan;
        }

        if (Handler is not null)
        {
            return Handler(request, cancellationToken);
        }

        return Task.FromResult(_turns.Count > 0
            ? _turns.Dequeue()
            : new SlowBrainTurn([new DoneAction("Fertig.")], "Fertig", Done: true, Summary: "Fertig."));
    }
}

internal sealed class MockStreamingSpeechRecognizer : IStreamingSpeechRecognizer
{
    public bool IsAvailable { get; set; } = true;

    public event Action<string>? PartialTranscriptReceived;
    public event Action<string>? FinalTranscriptReceived;

    public List<float[]> AcceptedWaveforms { get; } = new();
    public int ResetCount { get; private set; }
    public int CompleteCount { get; private set; }
    public bool Disposed { get; private set; }

    public void AcceptWaveform(ReadOnlySpan<float> samples)
    {
        if (IsAvailable)
        {
            AcceptedWaveforms.Add(samples.ToArray());
        }
    }

    public void Reset() => ResetCount++;

    public void CompleteUtterance() => CompleteCount++;

    public void EmitPartial(string text) => PartialTranscriptReceived?.Invoke(text);

    public void EmitFinal(string text) => FinalTranscriptReceived?.Invoke(text);

    public void Dispose() => Disposed = true;
}

internal sealed class MockEagerCommandSplitter : IEagerCommandSplitter
{
    public bool IsAvailable { get; set; } = true;

    public Func<string, EagerSplitDecision> Handler { get; set; } =
        _ => new EagerSplitDecision(EagerGate.Wait, 0f, string.Empty, string.Empty);

    public List<string> Requests { get; } = new();

    public bool Disposed { get; private set; }

    public EagerSplitDecision Decide(string text)
    {
        Requests.Add(text);
        return Handler(text);
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeMicrophoneCapture : IMicrophoneCapture
{
    public bool IsCapturing { get; private set; }

    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public bool Disposed { get; private set; }

    public event Action<float[]>? SamplesAvailable;

    public void Start()
    {
        StartCount++;
        IsCapturing = true;
    }

    public void Stop()
    {
        StopCount++;
        IsCapturing = false;
    }

    public void RaiseSamples(float[] samples) => SamplesAvailable?.Invoke(samples);

    public void Dispose()
    {
        IsCapturing = false;
        Disposed = true;
    }
}

internal sealed class FakeDecisionProvider : IDecisionProvider
{
    private readonly Queue<double> _scores = new();

    public List<DecisionRequest> Requests { get; } = new();

    public Exception? ThrowOnVerify { get; set; }

    public string ProviderName => "Fake Decision";

    public void Enqueue(params double[] scores)
    {
        foreach (var score in scores)
        {
            _scores.Enqueue(score);
        }
    }

    public Task<DecisionResult> VerifyAsync(DecisionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        if (ThrowOnVerify is not null)
        {
            throw ThrowOnVerify;
        }

        return Task.FromResult(new DecisionResult(_scores.Count > 0 ? _scores.Dequeue() : 1.0, 1.0));
    }
}
