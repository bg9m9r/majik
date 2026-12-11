namespace Majik.Core.Abilities;

/// <summary>
/// Base implementation of an effect.
/// Effects are executed when spells or abilities resolve.
///
/// <para>
/// PLAN 01 migration lever — the class carries BOTH ctors:
/// <list type="bullet">
/// <item>The <c>Effect(string, Action)</c> ctor is for an effect that asks
/// nobody anything: the stored <see cref="Action"/> runs and
/// <see cref="ExecuteAsync"/> returns a completed <see cref="ValueTask"/>.</item>
/// <item>The new <c>Effect(string, Func&lt;ResolutionContext, ValueTask&gt;)</c>
/// ctor lets effects that need the live agent / game / chosen targets do
/// real async work and read off the <see cref="ResolutionContext"/>.</item>
/// </list>
/// </para>
/// </summary>
public class Effect : IEffect
{
    // Exactly one of these is non-null. _syncAction is set by the legacy ctor;
    // _asyncBody by the async ctor.
    private readonly Action? _syncAction;
    private readonly Func<ResolutionContext, ValueTask>? _asyncBody;

    public string Description { get; }

    /// <summary>
    /// Legacy synchronous effect. The <paramref name="executeAction"/> ignores
    /// the resolution context (captures everything in its closure).
    /// </summary>
    public Effect(string description, Action executeAction)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _syncAction = executeAction ?? throw new ArgumentNullException(nameof(executeAction));
    }

    /// <summary>
    /// Asynchronous effect. The <paramref name="executeBody"/> receives the
    /// live <see cref="ResolutionContext"/> and may await agent prompts /
    /// game-state work.
    /// </summary>
    public Effect(string description, Func<ResolutionContext, ValueTask> executeBody)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _asyncBody = executeBody ?? throw new ArgumentNullException(nameof(executeBody));
    }

    /// <summary>
    /// A synchronous effect that reads the <see cref="ResolutionContext"/>
    /// (the live game, its stack, the controller's agent). A named factory
    /// rather than a constructor overload so existing lambdas never change
    /// which constructor they bind to.
    /// </summary>
    public static Effect WithContext(string description, Action<ResolutionContext> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new Effect(description, ctx =>
        {
            execute(ctx);
            return ValueTask.CompletedTask;
        });
    }

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        // An exception of a synchronous body surfaces synchronously.
        var running = ValueTask.CompletedTask;
        if (_asyncBody != null) running = _asyncBody(ctx);
        else _syncAction!();

        // CR 610.3 - what a departure of this instruction returns is back before the next one.
        return running.IsCompletedSuccessfully ? ctx.AwaitReturnsAsync() : ThenReturnsAsync(running, ctx);
    }

    private static async ValueTask ThenReturnsAsync(ValueTask running, ResolutionContext ctx)
    {
        await running.ConfigureAwait(false);
        await ctx.AwaitReturnsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Run an effect that has no asynchronous part, for a caller that cannot
    /// wait (a CR 610.3 "until" return, made inside an event handler). Throws
    /// for an async-bodied effect rather than block on it.
    /// </summary>
    internal void ExecuteNow()
    {
        if (_syncAction is null)
            throw new InvalidOperationException($"'{Description}' is asynchronous and cannot run at once.");
        _syncAction();
    }
}
