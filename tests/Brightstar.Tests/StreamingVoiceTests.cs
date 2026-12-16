using Brightstar.Core.Actions;
using Brightstar.Core.Audio;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;
using Brightstar.Core.Orchestration;
using Brightstar.Core.Speech;
using Xunit;

namespace Brightstar.Tests;

public sealed class EagerSplitDecisionDecoderTests
{
    private const int TagCount = 7; // O, B-CMD1, I-CMD1, B-SPLIT, B-REPARANDUM, I-REPARANDUM, B-EDIT
    private const int OBegin = 0;
    private const int BCmd1 = 1;
    private const int ICmd1 = 2;
    private const int BSplit = 3;

    private static float[] BuildTokenLogits(int[] tags, int sequenceLength)
    {
        var logits = new float[sequenceLength * TagCount];
        for (var position = 0; position < sequenceLength; position++)
        {
            var tag = position < tags.Length ? tags[position] : OBegin;
            logits[position * TagCount + tag] = 6f;
        }

        return logits;
    }

    [Fact]
    public void Decode_StopsCmd1ExtractionAtFirstSplitToken_IgnoresClauseTwo()
    {
        var words = new[] { "klick", "auf", "speichern", "und", "dann", "lösche", "die", "datei" };
        // [CLS], 8 words, [SEP]
        var tokenWordIndex = new[] { -1, 0, 1, 2, 3, 4, 5, 6, 7, -1 };
        var tags = new[]
        {
            OBegin,      // [CLS]
            BCmd1,       // klick
            ICmd1,       // auf
            ICmd1,       // speichern
            BSplit,      // und -> strict stop
            OBegin,      // dann
            BCmd1,       // lösche (clause 2, must be ignored)
            ICmd1,       // die
            ICmd1,       // datei
            OBegin       // [SEP]
        };

        var tokenLogits = BuildTokenLogits(tags, tags.Length);
        var gateLogits = new[] { 0f, 4f, 0f, 0f };

        var decision = EagerSplitDecisionDecoder.Decode(
            gateLogits,
            tokenLogits,
            tags.Length,
            tokenWordIndex,
            words);

        Assert.Equal(EagerGate.EmitPrefix, decision.Gate);
        Assert.InRange(decision.Confidence, 0.94f, 0.96f); // softmax([0,4,0,0]) ≈ 0.948
        Assert.Equal("klick auf speichern", decision.Cmd1Text);
        Assert.Equal("und dann lösche die datei", decision.RemainderText);
        Assert.DoesNotContain("lösche", decision.Cmd1Text);
    }

    [Fact]
    public void Decode_SubwordTokensOfSameWord_AreCollectedOnce()
    {
        var words = new[] { "öffne", "chrome", "und", "scrolle", "runter" };
        // "öffne" splits into 3 subwords, "chrome" into 3 subwords.
        var tokenWordIndex = new[] { -1, 0, 0, 0, 1, 1, 1, 2, 3, 4, -1 };
        var tags = new[]
        {
            OBegin,
            BCmd1, ICmd1, ICmd1, // öffne
            BCmd1, ICmd1, ICmd1, // chrome
            BSplit,              // und
            BCmd1,               // scrolle (clause 2)
            ICmd1,               // runter (clause 2)
            OBegin
        };

        var decision = EagerSplitDecisionDecoder.Decode(
            new[] { 0f, 5f, 0f, 0f },
            BuildTokenLogits(tags, tags.Length),
            tags.Length,
            tokenWordIndex,
            words);

        Assert.Equal(EagerGate.EmitPrefix, decision.Gate);
        Assert.Equal("öffne chrome", decision.Cmd1Text);
        Assert.Equal("und scrolle runter", decision.RemainderText);
    }

    [Fact]
    public void Decode_MapsGateLogitsAndComputesSoftmaxConfidence()
    {
        var words = new[] { "test" };
        var tokenWordIndex = new[] { -1, 0, -1 };
        var tokenLogits = BuildTokenLogits(new[] { OBegin, OBegin, OBegin }, 3);

        var commit = EagerSplitDecisionDecoder.Decode(
            new[] { 0f, 0f, 5f, 0f }, tokenLogits, 3, tokenWordIndex, words);
        var abort = EagerSplitDecisionDecoder.Decode(
            new[] { 0f, 0f, 0f, 5f }, tokenLogits, 3, tokenWordIndex, words);
        var wait = EagerSplitDecisionDecoder.Decode(
            new[] { 5f, 0f, 0f, 0f }, tokenLogits, 3, tokenWordIndex, words);

        Assert.Equal(EagerGate.CommitFinal, commit.Gate);
        Assert.Equal(EagerGate.AbortReplace, abort.Gate);
        Assert.Equal(EagerGate.Wait, wait.Gate);
        Assert.InRange(commit.Confidence, 0.98f, 1f);
        Assert.InRange(abort.Confidence, 0.98f, 1f);
        Assert.InRange(wait.Confidence, 0.98f, 1f);
    }
}

public sealed class ReversibleActionGuardTests
{
    [Theory]
    [InlineData("öffne chrome")]
    [InlineData("öffne https://example.com")]
    [InlineData("wechsle zu spotify")]
    [InlineData("neuen tab")]
    [InlineData("neuer Tab")]
    [InlineData("scrolle runter")]
    [InlineData("lauter")]
    [InlineData("maximiere das fenster")]
    [InlineData("fenster größer")]
    public void IsReversible_AllowsSafeReversibleCommands(string command)
    {
        Assert.True(ReversibleActionGuard.IsReversible(command));
    }

    [Theory]
    [InlineData("lösch die datei")]
    [InlineData("Lösche die Datei")]
    [InlineData("entferne den ordner")]
    [InlineData("sende die mail")]
    [InlineData("schick eine nachricht")]
    [InlineData("kauf das buch")]
    [InlineData("bezahl die rechnung")]
    [InlineData("herunterfahren")]
    [InlineData("beende chrome")]
    [InlineData("öffne chrome und lösche alles")]
    [InlineData("stopp")]
    [InlineData("")]
    public void IsReversible_BlocksDestructiveAndCancelCommands(string command)
    {
        Assert.False(ReversibleActionGuard.IsReversible(command));
    }
}

public sealed class StreamingVoiceCoordinatorTests
{
    private static (
        StreamingVoiceCoordinator Coordinator,
        AgentOrchestrator Orchestrator,
        FakeOverlayService Overlays,
        FakeInputEngine Input,
        FakeRouterProvider Router,
        FakeFastBrainProvider Fast,
        FakeSlowBrainProvider Slow,
        MockStreamingSpeechRecognizer Recognizer,
        MockEagerCommandSplitter Splitter,
        FakeMicrophoneCapture Microphone)
        Create(StreamingVoiceOptions? options = null, bool withProviders = true)
    {
        var capture = new FakeScreenCaptureService(FakeScreenCaptureService.CreateFrame(new ScreenRect(0, 0, 2000, 1000)));
        var uia = new FakeUiAutomationService();
        var input = new FakeInputEngine();
        var overlays = new FakeOverlayService();
        var grounder = new FakeGrounder();
        var decision = new FakeDecisionProvider();
        var router = new FakeRouterProvider();
        var fast = new FakeFastBrainProvider();
        var slow = new FakeSlowBrainProvider();
        var orchestrator = new AgentOrchestrator(
            capture,
            uia,
            input,
            overlays,
            withProviders ? router : null,
            withProviders ? fast : null,
            withProviders ? slow : null,
            grounder,
            decision,
            new AgentOrchestratorOptions { MaxSlowBrainSteps = 12 },
            debugLog: null,
            windowTitleProvider: () => "Testfenster");

        var recognizer = new MockStreamingSpeechRecognizer();
        var splitter = new MockEagerCommandSplitter();
        var microphone = new FakeMicrophoneCapture();
        var coordinator = new StreamingVoiceCoordinator(
            recognizer,
            splitter,
            orchestrator,
            overlays,
            options ?? new StreamingVoiceOptions(),
            microphone,
            synchronizationContext: null);

        return (coordinator, orchestrator, overlays, input, router, fast, slow, recognizer, splitter, microphone);
    }

    private static EagerSplitDecision Emit(string cmd1, string remainder = "", float confidence = 0.92f) =>
        new(EagerGate.EmitPrefix, confidence, cmd1, remainder);

    // ---- Stability window ------------------------------------------------------------------

    [Fact]
    public async Task StabilityWindow_OnePartialDoesNotFire_TwoIdenticalPartialsFireExactlyOnce()
    {
        var (coordinator, _, overlays, input, _, _, _, recognizer, splitter, microphone) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => Emit("neuen tab", "und dann scrolle runter");
        coordinator.StartListening();

        Assert.True(coordinator.IsListening);
        Assert.True(microphone.IsCapturing);
        Assert.Equal(AgentVisualState.Listening, overlays.CurrentState);

        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Empty(input.Hotkeys);

        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());

        // Third identical partial must not execute CMD1 again.
        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Single(input.Hotkeys);
    }

    [Fact]
    public async Task StabilityWindow_LowConfidenceOrDifferentCmd1_ResetsCounter()
    {
        var (coordinator, _, _, input, _, _, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = text => text switch
        {
            "low" => Emit("neuen tab", confidence: 0.84f),
            "other" => Emit("scrolle runter"),
            _ => Emit("neuen tab")
        };
        coordinator.StartListening();

        recognizer.EmitPartial("low");
        recognizer.EmitPartial("low");
        recognizer.EmitPartial("neuen tab"); // count 1
        recognizer.EmitPartial("other");     // different Cmd1 -> reset
        recognizer.EmitPartial("neuen tab"); // count 1 again
        await coordinator.WaitForPendingAsync();
        Assert.Empty(input.Hotkeys);
        Assert.Empty(input.Scrolls);

        recognizer.EmitPartial("neuen tab"); // count 2 -> fire
        await coordinator.WaitForPendingAsync();
        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());
        Assert.Empty(input.Scrolls);
    }

    [Fact]
    public async Task StabilityWindow_WaitBetweenEmitPartials_ResetsCounter()
    {
        var (coordinator, _, _, input, _, _, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = text => text == "warte"
            ? new EagerSplitDecision(EagerGate.Wait, 0.1f, "", "")
            : Emit("neuen tab");
        coordinator.StartListening();

        recognizer.EmitPartial("neuen tab");
        recognizer.EmitPartial("warte");
        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Empty(input.Hotkeys);

        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Single(input.Hotkeys);
    }

    // ---- Reversible guard ------------------------------------------------------------------

    [Fact]
    public async Task ReversibleGuard_AllowsOpenChrome_EagerMode()
    {
        var (coordinator, _, _, _, router, fast, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => Emit("öffne chrome", "und dann scrolle runter");
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new DoneAction("Chrome geöffnet.")]));
        coordinator.StartListening();

        recognizer.EmitPartial("öffne chrome");
        recognizer.EmitPartial("öffne chrome");
        await coordinator.WaitForPendingAsync();

        Assert.Equal("öffne chrome", Assert.Single(router.Requests).Command);
        Assert.Single(fast.PlanRequests);
    }

    [Fact]
    public async Task ReversibleGuard_BlocksDeleteDuringEager_UntilFinalTranscript()
    {
        var (coordinator, _, _, input, router, fast, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => Emit("lösch die datei", "und dann öffne chrome", 0.98f);
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new DoneAction("Datei gelöscht.")]));
        coordinator.StartListening();

        recognizer.EmitPartial("lösch die datei");
        recognizer.EmitPartial("lösch die datei");
        recognizer.EmitPartial("lösch die datei und dann öffne chrome");
        await coordinator.WaitForPendingAsync();

        // No eager execution at all while speaking.
        Assert.Empty(router.Requests);
        Assert.Empty(fast.PlanRequests);
        Assert.Empty(input.Hotkeys);

        recognizer.EmitFinal("lösch die datei und dann öffne chrome");
        await coordinator.WaitForPendingAsync();

        Assert.Equal("lösch die datei und dann öffne chrome", Assert.Single(router.Requests).Command);
        Assert.Single(fast.PlanRequests);
    }

    // ---- Remainder without double execution ------------------------------------------------

    [Fact]
    public async Task FinalTranscript_AfterEagerOpen_RunsOnlyRemainder_NotCmd1Again()
    {
        var (coordinator, _, _, input, router, fast, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => Emit("öffne chrome", "und dann scrolle runter");
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new DoneAction("Chrome geöffnet.")]));
        coordinator.StartListening();

        recognizer.EmitPartial("öffne chrome");
        recognizer.EmitPartial("öffne chrome");
        await coordinator.WaitForPendingAsync();
        Assert.Single(router.Requests);

        recognizer.EmitFinal("öffne chrome und dann scrolle runter");
        await coordinator.WaitForPendingAsync();

        // CMD1 stays executed exactly once; the remainder "scrolle runter" runs locally.
        Assert.Single(router.Requests);
        Assert.Equal("öffne chrome", router.Requests[0].Command);
        Assert.Single(fast.PlanRequests);
        var scroll = Assert.Single(input.Scrolls);
        Assert.Equal(-5, scroll.Vertical);
        Assert.Equal(0, scroll.Horizontal);
    }

    [Fact]
    public async Task FinalTranscript_AfterEager_EmptyRemainder_DoesNotSubmitAgain()
    {
        var (coordinator, _, _, input, router, fast, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => Emit("öffne chrome");
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new DoneAction("Chrome geöffnet.")]));
        coordinator.StartListening();

        recognizer.EmitPartial("öffne chrome");
        recognizer.EmitPartial("öffne chrome");
        await coordinator.WaitForPendingAsync();

        recognizer.EmitFinal("öffne chrome");
        await coordinator.WaitForPendingAsync();

        Assert.Single(router.Requests);
        Assert.Single(fast.PlanRequests);
        Assert.Empty(input.Hotkeys);
        Assert.Empty(input.Scrolls);
    }

    [Fact]
    public async Task FinalTranscript_AfterEager_UsesFallbackStrippingWhenFinalDecisionHasNoSplit()
    {
        var (coordinator, _, _, input, router, fast, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = text => text.Contains("und dann", StringComparison.OrdinalIgnoreCase)
            ? new EagerSplitDecision(EagerGate.Wait, 0.2f, "", "")
            : Emit("neuen tab");
        coordinator.StartListening();

        recognizer.EmitPartial("neuen tab");
        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());

        recognizer.EmitFinal("neuen tab und dann scrolle runter");
        await coordinator.WaitForPendingAsync();

        Assert.Single(input.Hotkeys);
        var scroll = Assert.Single(input.Scrolls);
        Assert.Equal(-5, scroll.Vertical);
        Assert.Empty(router.Requests);
        Assert.Empty(fast.PlanRequests);
    }

    // ---- AbortReplace and live barge-in ----------------------------------------------------

    [Fact]
    public async Task AbortReplace_SuppressesEagerTrigger_ThenFinalRunsOnce()
    {
        var (coordinator, _, _, input, router, fast, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => new EagerSplitDecision(EagerGate.AbortReplace, 0.97f, "lösch die datei", "");
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new DoneAction("Erledigt.")]));
        coordinator.StartListening();

        recognizer.EmitPartial("lösch die datei");
        recognizer.EmitPartial("lösch die datei");
        recognizer.EmitPartial("lösch die datei bitte");
        await coordinator.WaitForPendingAsync();

        Assert.Empty(router.Requests);
        Assert.Empty(fast.PlanRequests);
        Assert.Empty(input.Hotkeys);
        Assert.Empty(input.Scrolls);

        recognizer.EmitFinal("lösch die datei");
        await coordinator.WaitForPendingAsync();

        Assert.Equal("lösch die datei", Assert.Single(router.Requests).Command);
        Assert.Single(fast.PlanRequests);
    }

    [Fact]
    public async Task AbortReplace_WhileTaskRuns_PausesActiveRun_AndFinalSteersBargeIn()
    {
        var (coordinator, orchestrator, overlays, _, router, fast, slow, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        router.Enqueue(new RouterResult(RouterRoute.Slow));

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        slow.Handler = async (_, ct) =>
        {
            started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult(true);
                throw;
            }

            return new SlowBrainTurn([], "Fertig", Done: true);
        };
        fast.EnqueueInterruption(new InterruptionResult(InterruptionOutcome.Abort, []));

        var firstTask = orchestrator.SubmitAsync("Räume den Schreibtisch auf");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(orchestrator.IsBusy);

        splitter.Handler = _ => new EagerSplitDecision(EagerGate.AbortReplace, 0.96f, "stopp hör auf", "");
        coordinator.StartListening();

        recognizer.EmitPartial("stopp hör auf");
        var firstResult = await firstTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(firstResult.Paused);
        Assert.True(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(fast.InterruptionRequests);

        recognizer.EmitFinal("stopp hör auf");
        await coordinator.WaitForPendingAsync();

        var interruption = Assert.Single(fast.InterruptionRequests);
        Assert.Equal("Räume den Schreibtisch auf", interruption.RunningGoal);
        Assert.Equal("stopp hör auf", interruption.NewInput);
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
        Assert.Single(slow.Requests);
    }

    [Fact]
    public async Task FinalTranscript_WithoutEager_SubmitsFullCommand()
    {
        var (coordinator, _, _, input, _, _, _, recognizer, splitter, _) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => new EagerSplitDecision(EagerGate.CommitFinal, 0.9f, "neuen tab", "");
        coordinator.StartListening();

        recognizer.EmitFinal("neuen tab");
        await coordinator.WaitForPendingAsync();

        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());
    }

    [Fact]
    public void StopListening_WithoutTranscript_HidesPillAndStopsMicrophone()
    {
        var (coordinator, _, overlays, _, _, _, _, _, _, microphone) = Create();
        using var _ = coordinator;
        coordinator.StartListening();
        Assert.True(microphone.IsCapturing);

        coordinator.StopListening();

        Assert.False(microphone.IsCapturing);
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
    }

    [Fact]
    public void MicrophoneSamples_AreForwardedToRecognizerWhileListening()
    {
        var (coordinator, _, _, _, _, _, _, recognizer, _, microphone) = Create();
        using var _ = coordinator;
        coordinator.StartListening();

        microphone.RaiseSamples(new[] { 0.1f, -0.2f, 0.3f });

        var forwarded = Assert.Single(recognizer.AcceptedWaveforms);
        Assert.Equal(new[] { 0.1f, -0.2f, 0.3f }, forwarded);
    }

    [Fact]
    public async Task Abort_StopsListeningAndCancelsPendingFinalCommand()
    {
        var (coordinator, _, _, input, _, _, _, recognizer, splitter, microphone) = Create();
        using var _ = coordinator;
        splitter.Handler = _ => new EagerSplitDecision(EagerGate.CommitFinal, 0.9f, "", "");
        coordinator.StartListening();
        coordinator.Abort();
        Assert.False(coordinator.IsListening);
        Assert.False(microphone.IsCapturing);
        Assert.True(microphone.StopCount >= 1);

        recognizer.EmitFinal("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Empty(input.Hotkeys);
    }

    [Fact]
    public async Task EagerExecutionDisabled_NeverFiresBeforeFinal()
    {
        var options = new StreamingVoiceOptions { EnableEagerExecution = false };
        var (coordinator, _, _, input, router, fast, _, recognizer, splitter, _) = Create(options);
        using var _ = coordinator;
        splitter.Handler = _ => Emit("neuen tab");
        coordinator.StartListening();

        recognizer.EmitPartial("neuen tab");
        recognizer.EmitPartial("neuen tab");
        recognizer.EmitPartial("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Empty(input.Hotkeys);

        recognizer.EmitFinal("neuen tab");
        await coordinator.WaitForPendingAsync();
        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());
        Assert.Empty(router.Requests);
        Assert.Empty(fast.PlanRequests);
    }

    [Fact]
    public void ComputeRemainder_StripsCmd1AndConnectors()
    {
        Assert.Equal(
            "scrolle runter",
            StreamingVoiceCoordinator.ComputeRemainder(
                "öffne chrome und dann scrolle runter",
                "öffne chrome",
                new EagerSplitDecision(EagerGate.EmitPrefix, 0.9f, "öffne chrome", "und dann scrolle runter")));
        Assert.Equal(
            "scrolle runter",
            StreamingVoiceCoordinator.ComputeRemainder("öffne chrome, dann scrolle runter", "öffne chrome", null));
        Assert.Null(StreamingVoiceCoordinator.ComputeRemainder("öffne chrome und dann", "öffne chrome", null));
        Assert.Null(StreamingVoiceCoordinator.ComputeRemainder("öffne chrome", "öffne chrome", null));
        Assert.Null(StreamingVoiceCoordinator.ComputeRemainder("etwas ganz anderes", "öffne chrome", null));
    }
}

public sealed class SpeechModelDegradationTests
{
    [Fact]
    public void SherpaRecognizer_WithMissingModelDir_DegradesGracefully()
    {
        var missingDir = Path.Combine(Path.GetTempPath(), "brightstar-missing-stt-" + Guid.NewGuid().ToString("N"));
        using var recognizer = new SherpaOnnxSpeechRecognizer(missingDir);

        Assert.False(recognizer.IsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(recognizer.UnavailableReason));

        var partials = new List<string>();
        var finals = new List<string>();
        recognizer.PartialTranscriptReceived += partials.Add;
        recognizer.FinalTranscriptReceived += finals.Add;

        recognizer.AcceptWaveform(new[] { 0.1f, -0.1f });
        recognizer.Reset();
        recognizer.CompleteUtterance();

        Assert.Empty(partials);
        Assert.Empty(finals);
    }

    [Fact]
    public void EagerSplitter_WithMissingModelDir_DegradesGracefully()
    {
        var missingDir = Path.Combine(Path.GetTempPath(), "brightstar-missing-splitter-" + Guid.NewGuid().ToString("N"));
        using var splitter = new OnnxEagerCommandSplitter(missingDir);

        Assert.False(splitter.IsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(splitter.UnavailableReason));

        var decision = splitter.Decide("öffne chrome und dann scrolle runter");
        Assert.Equal(EagerGate.Wait, decision.Gate);
        Assert.Equal(0f, decision.Confidence);
        Assert.Equal(string.Empty, decision.Cmd1Text);
        Assert.Equal(string.Empty, decision.RemainderText);
    }

    [Fact]
    public void SwitchableAudioLevelSource_UsesRealSourceOnlyWhenEnabled()
    {
        var mock = new MockAudioLevelSource();
        var real = new ConstantLevelSource(0.73f);
        var audio = new SwitchableAudioLevelSource(mock, real) { UseRealAudio = true };

        Assert.False(audio.IsMock);
        Assert.Equal("Real", audio.SourceName);
        Assert.Equal(0.73f, audio.GetLevel(0.5));

        audio.UseRealAudio = false;
        Assert.True(audio.IsMock);
        Assert.Equal("Mock-Amplitude", audio.SourceName);
        Assert.Equal(mock.GetLevel(0.5), audio.GetLevel(0.5));
    }

    private sealed class ConstantLevelSource : IAudioLevelSource
    {
        private readonly float _level;

        public ConstantLevelSource(float level) => _level = level;

        public string SourceName => "Real";

        public bool IsMock => false;

        public float GetLevel(double timeSeconds) => _level;
    }
}
