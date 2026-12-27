using Harbor.TestKit;
using Harbor.Ui.App.Onboarding;
using Harbor.Ui.App.State;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
/// First-run onboarding flow ([UX8]): step machine over OnboardingDialogState
/// primitives. Pure state transitions — no painting, no backends.
/// </summary>
public class OnboardingControllerTests
{
    private static readonly OnboardingProvider Kilo =
        new("kilocode", "Kilo Code Gateway", "tencent/hy3:free", true, "Get a free key at https://kilo.ai");

    private static readonly OnboardingProvider Ollama =
        new("ollama", "Ollama (local)", "llama3.2", false, null);

    private static readonly OnboardingProvider Anthropic =
        new("anthropic", "Anthropic (Claude)", "claude-sonnet-4-20250514", true, "Get a key at https://console.anthropic.com");

    private static readonly OnboardingAgent Code = new("code", "Coding agent");
    private static readonly OnboardingAgent Plan = new("plan", "Planning agent");

    private static readonly ConsoleKeyInfo EnterKey = new('\r', ConsoleKey.Enter, false, false, false);
    private static readonly ConsoleKeyInfo EscKey = new('\x1b', ConsoleKey.Escape, false, false, false);
    private static readonly ConsoleKeyInfo TabKey = new('\t', ConsoleKey.Tab, false, false, false);

    private static OnboardingController NewFlow(
        IReadOnlyCollection<string>? configured = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? liveModels = null,
        IReadOnlyList<OnboardingAgent>? agents = null)
    {
        var controller = new OnboardingController(HarborAppReducer.CreateStore());
        controller.Start([Kilo, Ollama, Anthropic], configured, liveModels, agents ?? [Code, Plan]);
        return controller;
    }

    private static OnboardingController NewEmptyFlow()
    {
        var controller = new OnboardingController(HarborAppReducer.CreateStore());
        controller.Start([]);
        return controller;
    }

    // OnboardingDialogState prompt editing only inspects Key for Enter/Backspace —
    // any other Key value types KeyChar verbatim.
    private static ConsoleKeyInfo CharKey(char c) => new(c, ConsoleKey.A, false, false, false);

    private static void Type(OnboardingController flow, string text)
    {
        foreach (char c in text)
        {
            flow.HandleKey(CharKey(c));
        }
    }

    private static void AdvanceToProvider(OnboardingController flow)
    {
        flow.HandleKey(EnterKey);
    }

    [Test]
    public async Task Start_ShowsWelcomeAlert()
    {
        var flow = NewFlow();

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Welcome);
        await Assert.That(flow.Dialog.Visible).IsTrue();
        await Assert.That(flow.Dialog.Kind).IsEqualTo(OnboardingDialogKind.Alert);
        await Assert.That(flow.Dialog.Title).IsEqualTo("Welcome to Harbor");
        await Assert.That(flow.IsComplete).IsFalse();
        await Assert.That(flow.Result.HasNoValue).IsTrue();
    }

    [Test]
    public async Task Welcome_Enter_OpensProviderPromptWithCatalogue()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Provider);
        await Assert.That(flow.Dialog.Kind).IsEqualTo(OnboardingDialogKind.Prompt);
        await Assert.That(flow.Dialog.Message.Contains("kilocode")).IsTrue();
        await Assert.That(flow.Dialog.Message.Contains("ollama")).IsTrue();
    }

    [Test]
    public async Task Provider_ByNumber_SelectsKeyProvider_AndAsksAuth()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);

        Type(flow, "1");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Auth);
        await Assert.That(flow.SelectedProvider.Value).IsEqualTo(Kilo);
        await Assert.That(flow.Dialog.Title.Contains("kilocode")).IsTrue();
    }

    [Test]
    public async Task Provider_ById_CaseInsensitive_LocalSkipsAuth()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);

        Type(flow, "OLLAMA");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Model);
        await Assert.That(flow.SelectedProvider.Value).IsEqualTo(Ollama);
    }

    [Test]
    public async Task Provider_InvalidInput_StaysWithError()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);

        Type(flow, "nope");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Provider);
        await Assert.That(flow.Dialog.Message.Contains("Unknown provider")).IsTrue();
    }

    [Test]
    public async Task Provider_EmptyInput_StaysWithHint()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);

        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Provider);
        await Assert.That(flow.Dialog.Message.Contains("number or id")).IsTrue();
    }

    [Test]
    public async Task Auth_EmptyKey_StaysWithError()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "1");
        flow.HandleKey(EnterKey);

        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Auth);
        await Assert.That(flow.Dialog.Message.Contains("must not be empty")).IsTrue();
    }

    [Test]
    public async Task Auth_ValidKey_AdvancesToModelPrefilledWithDefault()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "1");
        flow.HandleKey(EnterKey);

        Type(flow, "klo_secret");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Model);
        await Assert.That(flow.Dialog.Input).IsEqualTo("tencent/hy3:free");
    }

    [Test]
    public async Task Auth_Skipped_WhenAlreadyConfigured()
    {
        var flow = NewFlow(configured: ["anthropic"]);
        AdvanceToProvider(flow);
        Type(flow, "3");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Model);

        flow.HandleKey(EnterKey); // default model → agent
        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Agent);

        flow.HandleKey(EnterKey); // default agent → done
        flow.HandleKey(EnterKey); // done → finished

        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Result.Value.KeyAlreadyConfigured).IsTrue();
        await Assert.That(flow.Result.Value.Model).IsEqualTo("anthropic/claude-sonnet-4-20250514");
        await Assert.That(flow.Result.Value.Agent).IsEqualTo("code");
    }

    [Test]
    public async Task FullFlow_LocalProvider_DefaultModel_Completes()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Model);
        flow.HandleKey(EnterKey); // accept default → agent

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Agent);
        await Assert.That(flow.Dialog.Message.Contains("code")).IsTrue();
        flow.HandleKey(EnterKey); // accept default agent → done

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Done);
        await Assert.That(flow.Dialog.Kind).IsEqualTo(OnboardingDialogKind.Alert);
        await Assert.That(flow.Dialog.Message.Contains("Agent: code")).IsTrue();
        flow.HandleKey(EnterKey);

        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Dialog.Visible).IsFalse();
        await Assert.That(flow.Result.Value.Completed).IsTrue();
        await Assert.That(flow.Result.Value.ProviderId).IsEqualTo("ollama");
        await Assert.That(flow.Result.Value.Model).IsEqualTo("ollama/llama3.2");
        await Assert.That(flow.Result.Value.KeyAlreadyConfigured).IsFalse();
        await Assert.That(flow.Result.Value.Agent).IsEqualTo("code");
    }

    [Test]
    public async Task FullFlow_KeyProvider_CustomModel_PrefixedWithProvider()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "kilocode");
        flow.HandleKey(EnterKey);
        Type(flow, "klo_123");
        flow.HandleKey(EnterKey);

        Type(flow, "my-model");
        flow.HandleKey(EnterKey);
        Type(flow, "plan");
        flow.HandleKey(EnterKey);
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Result.Value.Completed).IsTrue();
        await Assert.That(flow.Result.Value.ProviderId).IsEqualTo("kilocode");
        await Assert.That(flow.Result.Value.Model).IsEqualTo("kilocode/my-model");
        await Assert.That(flow.Buffer.Length).IsEqualTo("klo_123".Length);
        await Assert.That(flow.Result.Value.Agent).IsEqualTo("plan");
    }

    [Test]
    public async Task Model_SlashedId_KeptAsIs()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);

        Type(flow, "otherprov/some-model");
        flow.HandleKey(EnterKey);
        flow.HandleKey(EnterKey); // default agent → done
        flow.HandleKey(EnterKey); // done → finished

        await Assert.That(flow.Result.Value.Model).IsEqualTo("otherprov/some-model");
        await Assert.That(flow.Result.Value.Agent).IsEqualTo("code");
    }

    [Test]
    public async Task Model_LiveList_NumberSelects()
    {
        var flow = NewFlow(liveModels: new Dictionary<string, IReadOnlyList<string>>
        {
            ["kilocode"] = ["alpha", "beta"],
        });
        AdvanceToProvider(flow);
        Type(flow, "1");
        flow.HandleKey(EnterKey);
        Type(flow, "sk_test");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Dialog.Message.Contains("[1] alpha")).IsTrue();

        Type(flow, "2");
        flow.HandleKey(EnterKey);
        flow.HandleKey(EnterKey); // default agent → done
        flow.HandleKey(EnterKey); // done → finished

        await Assert.That(flow.Result.Value.Model).IsEqualTo("kilocode/beta");
        await Assert.That(flow.Result.Value.Agent).IsEqualTo("code");
    }

    [Test]
    public async Task Agent_ByNumber_Selects()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);

        flow.HandleKey(EnterKey); // default model → agent
        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Agent);
        await Assert.That(flow.Dialog.Message.Contains("[1] code")).IsTrue();
        await Assert.That(flow.Dialog.Message.Contains("[2] plan")).IsTrue();

        Type(flow, "2");
        flow.HandleKey(EnterKey);
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Result.Value.Agent).IsEqualTo("plan");
    }

    [Test]
    public async Task Agent_ById_CaseInsensitive()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);

        flow.HandleKey(EnterKey); // default model → agent
        Type(flow, "PLAN");
        flow.HandleKey(EnterKey);
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Result.Value.Agent).IsEqualTo("plan");
    }

    [Test]
    public async Task Agent_UnknownInput_StaysWithError()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);

        flow.HandleKey(EnterKey); // default model → agent
        Type(flow, "nope");
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Agent);
        await Assert.That(flow.Dialog.Message.Contains("Unknown agent")).IsTrue();
    }

    [Test]
    public async Task Agent_EmptyCatalogue_CompletesWithFallback()
    {
        var flow = NewFlow(agents: []);
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);

        flow.HandleKey(EnterKey); // default model → agent
        await Assert.That(flow.Dialog.Message.Contains("No agents registered")).IsTrue();
        flow.HandleKey(EnterKey); // default agent → done
        flow.HandleKey(EnterKey); // done → finished

        await Assert.That(flow.Result.Value.Completed).IsTrue();
        await Assert.That(flow.Result.Value.Agent).IsEqualTo("code");
    }

    [Test]
    public async Task Esc_Cancels_FromWelcome()
    {
        var flow = NewFlow();
        flow.HandleKey(EscKey);

        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Result.Value.Completed).IsFalse();
        await Assert.That(flow.Dialog.Visible).IsFalse();
    }

    [Test]
    public async Task Esc_Cancels_FromAuth()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "1");
        flow.HandleKey(EnterKey);

        flow.HandleKey(EscKey);

        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Result.Value.Completed).IsFalse();
        await Assert.That(flow.Result.Value.ProviderId).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Esc_Cancels_FromDone()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);
        Type(flow, "2");
        flow.HandleKey(EnterKey);
        flow.HandleKey(EnterKey); // default model → agent
        flow.HandleKey(EnterKey); // default agent → done

        await Assert.That(flow.Step).IsEqualTo(OnboardingStep.Done);
        flow.HandleKey(EscKey);

        await Assert.That(flow.Result.Value.Completed).IsFalse();
    }

    [Test]
    public async Task CancelButtonFocused_Enter_Cancels()
    {
        var flow = NewFlow();
        AdvanceToProvider(flow);

        flow.HandleKey(TabKey); // focus Cancel
        flow.HandleKey(EnterKey);

        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Result.Value.Completed).IsFalse();
    }

    [Test]
    public async Task HandleKey_AfterFinish_ReturnsFalse()
    {
        var flow = NewFlow();
        flow.HandleKey(EscKey);

        await Assert.That(flow.HandleKey(EnterKey)).IsFalse();
    }

    [Test]
    public async Task Start_EmptyCatalogue_FinishesCancelled()
    {
        var flow = NewEmptyFlow();

        await Assert.That(flow.IsComplete).IsTrue();
        await Assert.That(flow.Result.Value.Completed).IsFalse();
    }

    [Test]
    public async Task Provider_LongCatalogue_ShowsHeadPlusTail()
    {
        // #1097: pins the truncation branch (head + "…and N more" tail)
        // that the span rewrite must preserve byte-for-byte.
        var providers = new List<OnboardingProvider>();
        for (int i = 0; i < 12; i++)
            providers.Add(new($"p{i:00}", $"Provider {i:00}", "m", false, null));
        var controller = new OnboardingController(HarborAppReducer.CreateStore());
        controller.Start(providers, null, null, [Code, Plan]);
        var flow = controller;
        flow.HandleKey(EnterKey);

        await Assert.That(flow.Dialog.Message.Contains("[10] p09")).IsTrue();
        await Assert.That(flow.Dialog.Message.Contains("[11]")).IsFalse();
        await Assert.That(flow.Dialog.Message.Contains("…and 2 more (type the id)")).IsTrue();
    }

    [Test]
    public async Task OnboardingFlow_UsesNoHeapBuilder_RelativeGate()
    {
        // #1097 (relative gate, one site): OnboardingFlow.cs must compose its
        // dialog messages without a heap builder — zero `new StringBuilder`
        // in this file. Span-based (interpolated handlers + string.Join), not
        // pooled, on purpose: Harbor.Extensions is not on this assembly's
        // matrix row, so Presentation renders without the Application-layer
        // pool. Scoped to this file: TableBlock keeps its own slice.
        string path = RepoPaths.FindFile(Path.Combine("src", "Harbor.Ui.App", "Onboarding", "OnboardingReducer.cs"));
        string source = await File.ReadAllTextAsync(path);
        await Assert.That(source.Contains("new StringBuilder")).IsFalse();
    }
}
