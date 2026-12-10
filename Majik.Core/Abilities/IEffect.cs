namespace Majik.Core.Abilities;

/// <summary>
/// Interface for effects that can be executed when spells or abilities resolve.
///
/// <para>
/// The only execution surface is the asynchronous <see cref="ExecuteAsync"/>,
/// which receives the live <see cref="ResolutionContext"/> (controller, agent,
/// game, chosen targets). There is no synchronous execution: an effect may wait
/// for a player's answer, and nothing in the engine blocks on it (#4614).
/// </para>
/// </summary>
public interface IEffect
{
    /// <summary>
    /// Description of the effect.
    /// </summary>
    string Description { get; }

    /// <summary>
    /// Execute the effect against the live resolution context (CR 608).
    /// </summary>
    ValueTask ExecuteAsync(ResolutionContext ctx);
}
