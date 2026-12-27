using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Onboarding;

namespace Harbor.Ui.App.State;

public abstract partial record HarborAppMsg
{
    /// <summary>Provider auth modal transition (masked state only).</summary>
    public sealed record ProviderAuth(ProviderAuthMsg Message) : HarborAppMsg;

    /// <summary>Onboarding flow transition (masked state only).</summary>
    public sealed record Onboarding(OnboardingMsg Message) : HarborAppMsg;
}
