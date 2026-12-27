namespace Harbor.Ui.Framework.State;

/// <summary>Executes the effects a store/reducer returns to its host.</summary>
/// <typeparam name="TEffect">Side-effect type returned by the reducer.</typeparam>
public interface IEffectRunner<in TEffect>
{
    /// <summary>Execute a single effect. May dispatch follow-up messages into the store.</summary>
    void Run(TEffect effect);
}
