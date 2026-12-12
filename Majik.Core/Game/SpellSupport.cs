using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>
/// Whether the engine can cast an instant or sorcery at all. CR 608.2 — an
/// instant or sorcery resolves by following its instructions; when the cast
/// path has no definition for one (no oracle template binds its text), a cast
/// would do nothing. Such a card is not offered as a cast, a remote cast of it
/// is rejected, and the cast dispatcher reports it as a contained fault
/// instead of silently leaving it in hand.
/// </summary>
public static class SpellSupport
{
    /// <summary>
    /// True when <paramref name="card"/> is an instant or sorcery for which
    /// <paramref name="definitions"/> (the cast dispatcher's own resolver)
    /// returns no definition. False when there is no resolver (a bare context
    /// casts vanilla spells), for permanent spells (they resolve onto the
    /// battlefield, CR 608.3), and for cards whose face is chosen as the cast
    /// begins (modal double-faced and split cards, CR 712.3), whose definition
    /// depends on that choice (<see cref="FrontFaceIsUnsupported"/> narrows
    /// that choice instead).
    /// </summary>
    public static bool IsUnsupported(
        ICard card, Player caster, Func<ICard, Player, SpellDefinition?>? definitions)
    {
        if (card is Card { MdfcState: { CanCastEitherFace: true } }) return false;
        return HasNoDefinition(card, caster, definitions);
    }

    /// <summary>
    /// CR 712.3 — for a card whose face is chosen as the cast begins: true
    /// when its front face is an instant or sorcery the dispatcher has no
    /// definition for, so only the other face can be chosen.
    /// </summary>
    public static bool FrontFaceIsUnsupported(
        ICard card, Player caster, Func<ICard, Player, SpellDefinition?>? definitions) =>
        HasNoDefinition(card, caster, definitions);

    private static bool HasNoDefinition(
        ICard card, Player caster, Func<ICard, Player, SpellDefinition?>? definitions)
    {
        if (definitions is null) return false;
        if (!CurrentTypes.HasType(card, CardType.Instant) && !CurrentTypes.HasType(card, CardType.Sorcery)) return false;
        return definitions(card, caster) is null;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> CastableByName = new(StringComparer.Ordinal);

    private static readonly Lazy<(Func<ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?>? Resolve, Player Caster)> GameDefinitions = new(() =>
    {
        var game = GameBuilder.BuildDetached("Caster");
        return (Majik.Core.CardData.SpellDefinitionResolverFactory.Create(new Majik.Core.CardData.EmbeddedCardRepository(), game.Services), game.Players[0]);
    });

    /// <summary>
    /// #3963 — whether <paramref name="card"/> can be cast in a game at all:
    /// false for an instant or sorcery the game's spell-definition resolver
    /// (<see cref="Majik.Core.CardData.SpellDefinitionResolverFactory"/>, the
    /// same one a game's cast options read through
    /// <see cref="FrontFaceIsUnsupported"/>) has no definition for. A cast
    /// option keyword on such a spell (flashback, spectacle) is never offered,
    /// so it is not proven. Cached by name: the resolver binds by name.
    /// </summary>
    public static bool HasADefinitionInAGame(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!CurrentTypes.HasType(card, CardType.Instant) && !CurrentTypes.HasType(card, CardType.Sorcery)) return true;
        return CastableByName.GetOrAdd(card.Name, _ =>
        {
            var (resolve, caster) = GameDefinitions.Value;
            if (resolve is null) return true;
            try
            {
                return resolve(card, caster, null) is not null;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        });
    }

    /// <summary>
    /// The spell cannot be cast now: it is unsupported
    /// (<see cref="IsUnsupported"/>), or an additional cost its definition
    /// carries (the printed "As an additional cost to cast this spell, …",
    /// #4014) cannot be paid (CR 601.2g). Every site that offers or proposes a
    /// cast asks this.
    /// </summary>
    public static bool CannotBeCast(
        ICard card, Player caster, Func<ICard, Player, SpellDefinition?>? definitions)
    {
        if (IsUnsupported(card, caster, definitions)) return true;
        if (definitions is null) return false;
        return definitions(card, caster) is { } definition
            && definition.AdditionalCostsOrEmpty.Any(c => !Costs.CostWithSource.CanPayForSpell(c, caster, card));
    }

    /// <summary>The reason shown to a player whose cast of an unsupported spell is rejected.</summary>
    public static string NotSupportedMessage(ICard card) =>
        $"{card.Name} is not supported yet: the engine has no rules for this spell, so it can't be cast.";
}
