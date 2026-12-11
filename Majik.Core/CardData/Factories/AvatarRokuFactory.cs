using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Avatar Roku — the back face of the transforming Saga
/// The Legend of Roku // Avatar Roku (Avatar: The Last Airbender).
///
/// Legendary Creature — Avatar 4/4. Oracle text:
///   "Firebending 4 (Whenever this creature attacks, add {R}{R}{R}{R}. This
///    mana lasts until end of combat.)
///   {8}: Create a 4/4 red Dragon creature token with flying and
///    firebending 4."
///
/// ## Implemented
/// - 4/4 Legendary <see cref="Creature"/> — Avatar, red (red comes from the
///   factory's explicit colour stamp — the card has no printed mana cost on
///   the back face, so the colour is asserted directly).
/// - <see cref="MdfcState"/> attached (front = "The Legend of Roku",
///   back = "Avatar Roku") pre-flipped to the back face — Avatar Roku only
///   ever exists as the transformed (back) face on the battlefield
///   (CR 712.4). <see cref="TheLegendOfRokuFactory"/>'s chapter III builds
///   this permanent when the Saga transforms.
/// - <b>Firebending 4</b> — a NEW attack-triggered keyword (CR 508.1f). When
///   this creature attacks it adds {R}{R}{R}{R} to its controller's pool. The
///   "this mana lasts until end of combat" rider is the mana's
///   <see cref="Majik.Core.Mana.ManaDuration.Combat"/> duration (CR 500.4). See
///   <see cref="AttachFirebending"/>.
/// - <b>{8}: create a 4/4 red Dragon token with flying + firebending 4</b> —
///   an <see cref="ActivatedAbility"/> (CR 602) that mints a 4/4 red Dragon
///   token (<see cref="TokenFactory"/>) with Flying and the same firebending-4
///   attack trigger attached.
///
/// ## Deferred (v1 gaps)
/// - <b>Mana spent constraint</b>: real firebending mana can only be spent
///   during combat. It is only in the pool during combat, since it empties as
///   the combat phase ends.
/// </summary>
[CardName("Avatar Roku")]
public static class AvatarRokuFactory
{
    public const string FrontName = "The Legend of Roku";
    public const string CardName = "Avatar Roku";
    public const int Power = 4;
    public const int Toughness = 4;
    public const int FirebendingAmount = 4;
    public const string DragonTokenCost = "{8}";

    /// <summary>Construct Avatar Roku with no live runtime wiring. The
    /// firebending attack trigger and the {8} activated ability are attached
    /// structurally for shape tests; without a trigger manager the firebending
    /// trigger is not registered.</summary>
    /// <para>Wired to the owner's game when the owner is seated in one
    /// (the Saga that returns transformed builds this face by name).</para>
    public static Creature Create(Player owner)
        => Create(owner, owner.Game?.Services.Zones, owner.Game?.Services.EventBus, owner.Game?.Services.Triggers);

    /// <summary>Construct Avatar Roku with optional runtime services.</summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="zoneService">Optional zone service — routes the {8}
    /// Dragon-token ETB through <see cref="ZoneService"/>.</param>
    /// <param name="eventBus">Not used; part of the factory shape.</param>
    /// <param name="triggers">Optional trigger manager — registers the
    /// firebending attack trigger (and the Dragon token's firebending
    /// trigger).</param>
    public static Creature Create(
        Player owner,
        ZoneService? zoneService,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // CR 712.4 — Avatar Roku is a 4/4 Legendary Creature — Avatar.
        var card = new Creature(
            name: CardName,
            manaCost: "",
            power: Power,
            toughness: Toughness,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Avatar });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 105 — the back face is red; the printed mana cost is empty so
        // stamp the colour explicitly (same posture as token colour stamping).
        card.SetTokenColors(new[] { ManaColor.Red });

        // CR 712 — this face only exists as the transformed back face.
        card.MdfcState = new MdfcState(FrontName, CardName);
        if (!card.MdfcState.IsBackFace) card.MdfcState.TurnBackFaceUpToEnter();

        BindPrintedAbilities(card, owner, zoneService, triggers);
        return card;
    }

    internal static void BindPrintedAbilities(Permanent card, Player owner, ZoneService? zoneService, TriggerManager? triggers)
    {
        // Firebending 4 — attack trigger adding {R}{R}{R}{R} until end of combat.
        AttachFirebending(card, owner, FirebendingAmount, triggers);

        // {8}: create a 4/4 red Dragon token with flying + firebending 4.
        AddDragonTokenAbility(card, owner, zoneService, triggers);
    }

    /// <summary>
    /// Attach <b>Firebending N</b> to <paramref name="creature"/> — a NEW
    /// attack-triggered keyword: "Whenever this creature attacks, add N {R}.
    /// This mana lasts until end of combat." (CR 508.1f / CR 106.1).
    ///
    /// The mana is added to the controller's pool when the attack trigger
    /// resolves, and lasts until end of combat
    /// (<see cref="Majik.Core.Mana.ManaDuration.Combat"/>): the turn structure
    /// empties it as the combat phase ends (CR 500.4).
    /// </summary>
    public static void AttachFirebending(
        Permanent creature,
        Player owner,
        int amount,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(creature);
        ArgumentNullException.ThrowIfNull(owner);

        var redMana = ManaCost.Parse(new string('R', Math.Max(0, amount)));

        var firebendEffect = Effect.WithContext(
            $"Firebending {amount}: add {amount} red mana until end of combat",
            rc =>
            {
                var controller = rc.You(creature);
                controller.AddManaToPool(redMana, rc.ManaSource(creature), Majik.Core.Mana.ManaDuration.Combat);
            });

        var attackTrigger = new TriggeredAbility(
            source: creature,
            controller: owner,
            condition: Triggers.OnAttackSelf(creature),
            effects: new IEffect[] { firebendEffect },
            activeZones: new[] { ZoneType.Battlefield });

        creature.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);
    }

    /// <summary>
    /// Attach "{8}: Create a 4/4 red Dragon creature token with flying and
    /// firebending 4." (CR 602). The minted Dragon carries a
    /// <see cref="KeywordAbility"/>("Flying") and the same firebending-4
    /// attack trigger via <see cref="AttachFirebending"/>.
    /// </summary>
    public static void AddDragonTokenAbility(
        Permanent card,
        Player owner,
        ZoneService? zoneService,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);

        var makeDragon = Effect.WithContext(
            "Avatar Roku: create a 4/4 red Dragon token with flying + firebending 4",
            rc =>
            {
                var controller = card.Controller ?? owner;
                var dragon = TokenFactory.CreateOnBattlefield(
                    new TokenFactory.TokenSpec(
                        Name: "Dragon",
                        Power: 4,
                        Toughness: 4,
                        Subtypes: new[] { CardSubtype.Dragon },
                        Keywords: new[] { "Flying" },
                        Colors: new[] { ManaColor.Red }),
                    controller,
                    ResolvingGame.Zones(rc, zoneService));

                // The token also has firebending 4.
                AttachFirebending(dragon, controller, FirebendingAmount, ResolvingGame.Triggers(rc, triggers));
            });

        var ability = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(ManaCost.Parse(DragonTokenCost)) },
            effects: new IEffect[] { makeDragon });

        card.AddAbility(ability);
    }
}
