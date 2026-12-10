using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Sanctum Prelate (Conspiracy: Take the Crown,
/// {1}{W}{W}). Creature — Human Cleric, 2/2. Oracle text (verified against
/// Scryfall):
///   "As this creature enters, choose a number.
///    Noncreature spells with mana value equal to the chosen number can't
///    be cast."
///
/// The card's base shape (name, Creature, Human + Cleric subtypes,
/// {1}{W}{W}, 2/2) is materialised from the embedded JSON definition
/// (<c>sanctum-prelate.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The printed static
/// (ETB-choose-number + mana-value cast block) is layered on top here — the
/// JSON <c>AbilityDefinition</c> schema doesn't express an "as it enters,
/// choose a number" replacement nor a casting-restriction static, so it
/// lives in the factory (same posture as <see cref="MeddlingMageFactory"/>
/// and the other JSON-backed cards whose behaviour outgrows the schema).
///
/// ## Implemented (v1)
/// - Creature {1}{W}{W}, P/T 2/2, Human + Cleric subtypes, owner/controller
///   wired.
/// - <b>ETB number choice (CR 614.12)</b>: a game asks the Prelate's controller
///   as it enters (<see cref="ChooseNumberReplacement"/>,
///   <see cref="Create(CardBuildContext)"/>). The
///   <see cref="Create(Player,int,IEventBus)"/> overload takes a fixed number
///   (<c>-1</c>: none) for unit tests.
/// - <b>Printed static (CR 601.3)</b>: mana-value-targeted noncreature cast
///   restriction. Wired via
///   <see cref="SanctumPrelateCastRestrictionEffect"/>: while the Prelate is
///   on the battlefield, the chosen number is registered into
///   <see cref="Majik.Core.Rules.CastingRestrictions"/> via
///   <c>AddNoncreatureManaValueBlock</c>, and
///   <see cref="Majik.Core.Rules.ActionValidator"/> rejects any
///   <c>CastSpellAction</c> for a noncreature card whose mana value (printed
///   MV + chosen X, CR 202.3b) matches. The block is symmetric — it applies
///   to both players' noncreature spells (the printed text isn't player-
///   scoped). The effect detaches as the Prelate leaves the battlefield via
///   <see cref="Majik.Core.Events.CardMovedEvent"/> on the supplied bus.
/// </summary>
[CardName("Sanctum Prelate")]
public static class SanctumPrelateFactory
{
    public const string CardName = "Sanctum Prelate";
    public const string Slug = "sanctum-prelate";
    public const int Power = 2;
    public const int Toughness = 2;

    /// <summary>
    /// Construct a Sanctum Prelate with no chosen number. Suitable for
    /// card-shape / dispatcher tests — the printed static will not block any
    /// casts (a negative number means "no number chosen"). This is the
    /// overload <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, chosenNumber: -1, eventBus: null);

    /// <summary>
    /// #4415 — the card as a game builds it. CR 614.12: as it enters, its
    /// controller chooses a number. While it is on the battlefield (CR 611.3a)
    /// noncreature spells with that mana value can't be cast.
    /// </summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var prelate = Create(ctx.Owner);
        Permanent source = prelate;
        var choice = new NumberChoice();
        ctx.Services.Replacements.Register(new ChooseNumberReplacement(prelate, choice, ctx.Services.Zones));
        ctx.RestrictCastingWhileOnBattlefield(prelate, () =>
        {
            if (choice.Number is not { } number) return () => { };
            var restriction = new SanctumPrelateCastRestrictionEffect(source, number, ctx.Services.EventBus);
            restriction.Attach();
            return restriction.Detach;
        });
        return prelate;
    }

    /// <summary>
    /// Construct a Sanctum Prelate with <paramref name="chosenNumber"/> as
    /// the ETB-declared number. When <paramref name="eventBus"/> is supplied,
    /// the printed static lifecycle is fully wired (the mana value is
    /// registered into <see cref="Majik.Core.Rules.CastingRestrictions"/>
    /// while the Prelate is on the battlefield; removed on LTB).
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="chosenNumber">The number chosen as the Prelate enters
    /// (CR 614.1c). Noncreature spells with this mana value can't be cast. A
    /// negative number means no restriction (shape tests). Zero is a valid
    /// choice.</param>
    /// <param name="eventBus">Event bus for ETB/LTB tracking. May be null —
    /// the lifecycle will still sync once on Attach (no LTB
    /// unregistration).</param>
    internal static Creature Create(
        Player owner,
        int chosenNumber,
        IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Human + Cleric subtypes, {1}{W}{W}, 2/2). The JSON carries no
        // abilities — the printed static is layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var prelate = (Creature)CardDefinitionFactory.Build(definition, owner);

        if (chosenNumber >= 0)
        {
            var lifecycle = new SanctumPrelateCastRestrictionEffect(
                source: prelate,
                chosenNumber: chosenNumber,
                eventBus: eventBus);
            lifecycle.Attach();
        }

        return prelate;
    }
}
