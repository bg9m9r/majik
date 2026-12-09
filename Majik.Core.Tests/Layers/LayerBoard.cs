using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4584 — a board for the data-only tests of <see cref="LayerEngine.Compute"/>:
/// objects and effects are values, stamped in the order they are added
/// (CR 613.7). No game, card or service is built.
/// </summary>
internal sealed class LayerBoard
{
    private readonly List<BoardObject> _objects = new();
    private readonly List<ActiveEffect> _effects = new();
    private readonly Dictionary<PlayerRef, int> _life = new();
    private long _clock;
    private int _ids;

    public PlayerRef Alice { get; } = new(new Guid(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
    public PlayerRef Bob { get; } = new(new Guid(2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

    public LayerBoard()
    {
        _life[Alice] = 20;
        _life[Bob] = 20;
    }

    /// <summary>The next stamp of the board's clock.</summary>
    public Timestamp Tick() => new(++_clock);

    public void SetLife(PlayerRef player, int life) => _life[player] = life;

    /// <summary>Put an object on the battlefield (or in <paramref name="zone"/>) under
    /// <paramref name="controller"/>, stamped now.</summary>
    public ObjectRef Add(PlayerRef controller, ObjectCharacteristics printed, ZoneType zone = ZoneType.Battlefield)
    {
        var reference = new ObjectRef(new Guid(100 + ++_ids, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), Incarnation: 1);
        _objects.Add(new BoardObject(reference, controller, zone, printed with { Controller = controller }, Tick()));
        return reference;
    }

    /// <summary>Change an object: attach it, put counters on it, give it a new stamp.</summary>
    public void Change(ObjectRef obj, Func<BoardObject, BoardObject> change)
    {
        var i = _objects.FindIndex(o => o.Ref == obj);
        _objects[i] = change(_objects[i]);
    }

    /// <summary>CR 613.7e — attach <paramref name="attachment"/> to <paramref name="host"/>: it gets a new stamp.</summary>
    public void Attach(ObjectRef attachment, ObjectRef host) =>
        Change(attachment, o => o with { AttachedTo = host, Timestamp = Tick() });

    /// <summary>Put counters on an object, stamped now (CR 613.7c).</summary>
    public void PutCounters(ObjectRef obj, CounterType kind, int count = 1)
    {
        var stamp = Tick();
        Change(obj, o => o with { Counters = o.Counters.Add(new CounterOnObject(kind, count, stamp)) });
    }

    /// <summary>The object leaves the board (it changed zones: CR 400.7).</summary>
    public void Remove(ObjectRef obj) => _objects.RemoveAll(o => o.Ref == obj);

    /// <summary>An effect a resolving spell or ability of <paramref name="controller"/> created
    /// now, locked to <paramref name="locked"/> (CR 611.2c).</summary>
    public ActiveEffect Resolve(PlayerRef controller, ObjectRef source, ObjectRef[] locked, params LayerPart[] parts)
    {
        var effect = new ActiveEffect(
            new ContinuousEffectDef(Selector.Source, parts.ToImmutableArray(), DurationDef.UntilEndOfTurn),
            source, controller, Tick(), locked.ToImmutableArray(), ExpiresAt.EndOfTurn(1));
        _effects.Add(effect);
        return effect;
    }

    /// <summary>As <see cref="Resolve(PlayerRef, ObjectRef, ObjectRef[], LayerPart[])"/>, on one object that is its own source.</summary>
    public ActiveEffect ResolveOn(PlayerRef controller, ObjectRef target, params LayerPart[] parts) =>
        Resolve(controller, target, [target], parts);

    public BoardState State => new(_objects, _life.Select(p => new BoardPlayer(p.Key, p.Value)))
    {
        CreatureTypes = Majik.Core.Effects.CreatureTypes.AllSubtypes.ToImmutableHashSet(),
    };

    public IReadOnlyList<ActiveEffect> Effects => _effects;

    public CharacteristicsView Compute() => LayerEngine.Compute(State, _effects);

    // ---- Cards, as data ----

    public static ObjectCharacteristics Creature(string name, int power, int toughness, params CardSubtype[] subtypes) =>
        new()
        {
            Name = name,
            Types = [CardType.Creature],
            Subtypes = subtypes.ToImmutableHashSet(),
            Power = power,
            Toughness = toughness,
        };

    public static ObjectCharacteristics Land(string name, params CardSubtype[] subtypes) =>
        new() { Name = name, Types = [CardType.Land], Subtypes = subtypes.ToImmutableHashSet() };

    public static ObjectCharacteristics Basic(CardSubtype landType) =>
        Land(landType.ToString(), landType) with { Supertypes = [CardSupertype.Basic] };

    public static ObjectCharacteristics Permanent(string name, params CardType[] types) =>
        new() { Name = name, Types = types.ToImmutableHashSet() };

    public static AbilityDef Keyword(string name) => new AbilityDef.Keyword(name);

    public static AbilityDef Static(Selector affects, params LayerPart[] parts) =>
        new AbilityDef.Static(ContinuousEffectDef.Of(affects, parts));

    public static LayerPart Gets(int power, int toughness) => new LayerPart.PtModify(PtFormula.Of(power, toughness));

    public static LayerPart BaseIs(int power, int toughness) => new LayerPart.PtSet(PtFormula.Of(power, toughness));

    public static LayerPart Has(params string[] keywords) => new LayerPart.Abilities(AbilityChange.AddKeywords(keywords));

    public static LayerPart LosesAllAbilities => new LayerPart.Abilities(AbilityChange.RemoveAll);

    public static LayerPart IsAlso(params CardType[] types) => new LayerPart.Type(TypeChange.Add(types: types));

    public static LayerPart IsAlso(CardType type, params CardSubtype[] subtypes) =>
        new LayerPart.Type(TypeChange.Add(types: [type], subtypes: subtypes));

    public static readonly ObjectFilter CreaturesYouControl = ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl;

    /// <summary>"Other Merfolk get +1/+1 and have islandwalk": one effect, parts in layers 6 and 7c.</summary>
    public static ObjectCharacteristics LordOfAtlantis => Creature("Lord of Atlantis", 2, 2, CardSubtype.Merfolk)
        .WithAbilities(Static(
            Selector.Permanents(ObjectFilter.Is(CardSubtype.Merfolk) & ObjectFilter.Other),
            Has("Islandwalk"), Gets(1, 1)));

    public static ObjectCharacteristics FloodpitsDrowner => Creature("Floodpits Drowner", 2, 1, CardSubtype.Merfolk)
        .WithAbilities(Keyword("Flash"), Keyword("Vigilance"));

    public static ObjectCharacteristics GrizzlyBears => Creature("Grizzly Bears", 2, 2, CardSubtype.Bear);

    public static ObjectCharacteristics Ornithopter =>
        (Creature("Ornithopter", 0, 2, CardSubtype.Thopter) with { Types = [CardType.Artifact, CardType.Creature] })
        .WithAbilities(Keyword("Flying"));

    /// <summary>"Creatures lose all abilities."</summary>
    public static ObjectCharacteristics DressDown => Permanent("Dress Down", CardType.Enchantment)
        .WithAbilities(Static(Selector.Permanents(ObjectFilter.Is(CardType.Creature)), LosesAllAbilities));

    /// <summary>"Creatures you control get +1/+1."</summary>
    public static ObjectCharacteristics AnthemOfChampions => Permanent("Anthem of Champions", CardType.Enchantment)
        .WithAbilities(Static(Selector.Permanents(CreaturesYouControl), Gets(1, 1)));

    /// <summary>"Creatures you control have trample."</summary>
    public static ObjectCharacteristics GarruksUprising => Permanent("Garruk's Uprising", CardType.Enchantment)
        .WithAbilities(Static(Selector.Permanents(CreaturesYouControl), Has("Trample")));

    /// <summary>"Other creatures you control with flying get +1/+1."</summary>
    public static ObjectCharacteristics EmpyreanEagle => Creature("Empyrean Eagle", 2, 3, CardSubtype.Bird)
        .WithAbilities(
            Keyword("Flying"),
            Static(Selector.Permanents(CreaturesYouControl & ObjectFilter.HasKeyword("Flying") & ObjectFilter.Other), Gets(1, 1)));

    /// <summary>Tarmogoyf's */1+*: the number of card types among cards in all graveyards (CR 604.3).</summary>
    public static ObjectCharacteristics Tarmogoyf
    {
        get
        {
            var types = Quantity.CardTypesAmong(Selector.CardsIn(ZoneType.Graveyard));
            return Creature("Tarmogoyf", 0, 1, CardSubtype.Lhurgoyf).WithAbilities(
                new AbilityDef.Static(
                    ContinuousEffectDef.Of(Selector.Source, new LayerPart.PtCda(new PtFormula(types, types + 1))),
                    characteristicDefining: true));
        }
    }

    /// <summary>"Nonbasic lands are Mountains."</summary>
    public static ObjectCharacteristics BloodMoon => Permanent("Blood Moon", CardType.Enchantment)
        .WithAbilities(Static(NonbasicLands, new LayerPart.Type(TypeChange.SetLandTypes(CardSubtype.Mountain))));

    /// <summary>"Nonbasic lands are Islands", on a creature.</summary>
    public static ObjectCharacteristics HarbingerOfTheSeas => Creature("Harbinger of the Seas", 2, 2, CardSubtype.Merfolk)
        .WithAbilities(Static(NonbasicLands, new LayerPart.Type(TypeChange.SetLandTypes(CardSubtype.Island))));

    /// <summary>"Each land is a Swamp in addition to its other land types."</summary>
    public static ObjectCharacteristics Urborg =>
        (Land("Urborg, Tomb of Yawgmoth") with { Supertypes = [CardSupertype.Legendary] })
        .WithAbilities(Static(
            Selector.Permanents(ObjectFilter.Is(CardType.Land)),
            new LayerPart.Type(TypeChange.Add(subtypes: [CardSubtype.Swamp]))));

    /// <summary>"Lands you control are every basic land type in addition to their other types."</summary>
    public static ObjectCharacteristics DryadOfTheIlysianGrove => Creature("Dryad of the Ilysian Grove", 2, 4, CardSubtype.Dryad)
        .WithAbilities(Static(
            Selector.Permanents(ObjectFilter.Is(CardType.Land) & ObjectFilter.YouControl),
            new LayerPart.Type(TypeChange.Add(subtypes: FiveBasicTypes))));

    public static readonly CardSubtype[] FiveBasicTypes =
        [CardSubtype.Plains, CardSubtype.Island, CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Forest];

    public static Selector NonbasicLands =>
        Selector.Permanents(ObjectFilter.Is(CardType.Land) & !ObjectFilter.Is(CardSupertype.Basic));

    public static ObjectCharacteristics Mutavault => Land("Mutavault").WithAbilities(new AbilityDef.Other("{1}: becomes a 2/2 creature with all creature types"));

    /// <summary>Mutavault's resolved "{1}: becomes a 2/2 creature with all creature types until end of turn. It's still a land."
    /// The creature types the tests ask about stand for all of them.</summary>
    public ActiveEffect AnimateMutavault(PlayerRef controller, ObjectRef vault) => ResolveOn(controller, vault,
        IsAlso(CardType.Creature, CardSubtype.Merfolk, CardSubtype.Bear, CardSubtype.Elemental), BaseIs(2, 2));

    public static ObjectCharacteristics InkmothNexus => Land("Inkmoth Nexus").WithAbilities(new AbilityDef.Other("{1}: becomes a 1/1 Phyrexian Blinkmoth artifact creature"));

    /// <summary>Inkmoth Nexus's resolved animation: a 1/1 artifact creature with flying and infect.</summary>
    public ActiveEffect AnimateInkmoth(PlayerRef controller, ObjectRef inkmoth) => ResolveOn(controller, inkmoth,
        new LayerPart.Type(TypeChange.Add(types: [CardType.Artifact, CardType.Creature], subtypes: [CardSubtype.Phyrexian])),
        Has("Flying", "Infect"), BaseIs(1, 1));

    /// <summary>Merfolk Trickster's resolved "it loses all abilities until end of turn".</summary>
    public ActiveEffect Trickster(PlayerRef controller, ObjectRef target) => ResolveOn(controller, target, LosesAllAbilities);
}

internal static class ViewAssertions
{
    /// <summary>Power and toughness, or null for an object with neither.</summary>
    public static (int Power, int Toughness)? PowerToughness(this ObjectCharacteristics c) =>
        c.Power is null && c.Toughness is null ? null : (c.Power ?? 0, c.Toughness ?? 0);
}
