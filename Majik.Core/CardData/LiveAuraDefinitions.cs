using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData;

/// <summary>
/// #4191 — the live cast path's definition for an Aura spell (CR 303.4a,
/// 303.4f, 601.2c). An Aura spell targets what its enchant ability allows,
/// and resolves by entering the battlefield attached to that target; if the
/// target is illegal by then it is countered (CR 608.2b). Each Aura factory
/// already builds that definition from the battlefield
/// (<c>BuildSpellDefinition(aura, battlefield)</c>, via
/// <see cref="AuraSpellDefinitionBuilder"/>), with the card's own enchant
/// restriction and bot intent; this registry hands it the card being cast
/// and the battlefield at cast time. An Aura without an entry falls back to
/// its printed enchant clause
/// (<see cref="AuraSpellDefinitionBuilder.ForAuraFromOracle"/>).
/// <para>
/// Before this, the live path bound no definition for any permanent spell,
/// so every Aura was cast with no target, entered unattached and was put
/// into the graveyard (CR 704.5m). The guard
/// (<c>LiveAuraDefinitionsGuardTests</c>) checks every Aura factory has a
/// live definition here.
/// </para>
/// </summary>
public static class LiveAuraDefinitions
{
    private static readonly Dictionary<string, Func<Enchantment, Player, IEnumerable<Permanent>, SpellDefinition>> ByName =
        new(StringComparer.Ordinal)
    {
        ["All That Glitters"] = (aura, caster, battlefield) => AllThatGlittersFactory.BuildSpellDefinition(aura, battlefield),
        ["Bound in Gold"] = (aura, caster, battlefield) => BoundInGoldFactory.BuildSpellDefinition(aura, battlefield),
        ["Cartouche of Solidarity"] = (aura, caster, battlefield) => CartoucheOfSolidarityFactory.BuildSpellDefinition(aura, caster, battlefield),
        ["Combat Research"] = (aura, caster, battlefield) => CombatResearchFactory.BuildSpellDefinition(aura, battlefield),
        ["Crippling Blight"] = (aura, caster, battlefield) => CripplingBlightFactory.BuildSpellDefinition(aura, battlefield),
        ["Curiosity"] = (aura, caster, battlefield) => CuriosityFactory.BuildSpellDefinition(aura, battlefield),
        ["Daybreak Coronet"] = (aura, caster, battlefield) => DaybreakCoronetFactory.BuildSpellDefinition(aura, battlefield),
        ["Dead Weight"] = (aura, caster, battlefield) => DeadWeightFactory.BuildSpellDefinition(aura, battlefield),
        ["Ensoul Artifact"] = (aura, caster, battlefield) => EnsoulArtifactFactory.BuildSpellDefinition(aura, battlefield),
        ["Ethereal Armor"] = (aura, caster, battlefield) => EtherealArmorFactory.BuildSpellDefinition(aura, battlefield),
        ["Fertile Ground"] = (aura, caster, battlefield) => FertileGroundFactory.BuildSpellDefinition(aura, battlefield),
        ["Frantic Strength"] = (aura, caster, battlefield) => FranticStrengthFactory.BuildSpellDefinition(aura, battlefield),
        ["Lure"] = (aura, caster, battlefield) => LureFactory.BuildSpellDefinition(aura, battlefield),
        ["Madcap Skills"] = (aura, caster, battlefield) => MadcapSkillsFactory.BuildSpellDefinition(aura, battlefield),
        ["Overgrowth"] = (aura, caster, battlefield) => OvergrowthFactory.BuildSpellDefinition(aura, battlefield),
        ["Pacifism"] = (aura, caster, battlefield) => PacifismFactory.BuildSpellDefinition(aura, battlefield),
        ["Rancor"] = (aura, caster, battlefield) => RancorFactory.BuildSpellDefinition(aura, battlefield),
        ["Sea's Claim"] = (aura, caster, battlefield) => SeasClaimFactory.BuildSpellDefinition(aura, battlefield),
        ["Senseless Rage"] = (aura, caster, battlefield) => SenselessRageFactory.BuildSpellDefinition(aura, battlefield),
        ["Sentinel's Eyes"] = (aura, caster, battlefield) => SentinelsEyesFactory.BuildSpellDefinition(aura, battlefield),
        ["Sheltered by Ghosts"] = (aura, caster, battlefield) => ShelteredByGhostsFactory.BuildSpellDefinition(aura, battlefield),
        ["Spirit Mantle"] = (aura, caster, battlefield) => SpiritMantleFactory.BuildSpellDefinition(aura, battlefield),
        ["Splinter Twin"] = (aura, caster, battlefield) => SplinterTwinFactory.BuildSpellDefinition(aura, battlefield),
        ["Spreading Seas"] = (aura, caster, battlefield) => SpreadingSeasFactory.BuildSpellDefinition(aura, battlefield),
        ["Steel of the Godhead"] = (aura, caster, battlefield) => SteelOfTheGodheadFactory.BuildSpellDefinition(aura, battlefield),
        ["Sticky Fingers"] = (aura, caster, battlefield) => StickyFingersFactory.BuildSpellDefinition(aura, battlefield),
        ["Sunbond"] = (aura, caster, battlefield) => SunbondFactory.BuildSpellDefinition(aura, battlefield),
        ["Tezzeret's Touch"] = (aura, caster, battlefield) => TezzeretsTouchFactory.BuildSpellDefinition(aura, battlefield),
        ["Utopia Sprawl"] = (aura, caster, battlefield) => UtopiaSprawlFactory.BuildSpellDefinition(aura, battlefield),
    };

    /// <summary>The Aura names with a factory-built live definition.</summary>
    public static IReadOnlyCollection<string> Names => ByName.Keys;

    /// <summary>
    /// The definition for casting <paramref name="card"/>, an Aura, with
    /// <paramref name="players"/>' battlefields as the candidates; null when
    /// the card is not an Aura permanent or no target restriction can be read.
    /// </summary>
    public static SpellDefinition? For(string name, ICard? card, string? oracleText, Player caster, IEnumerable<Player>? players)
    {
        if (card is not Enchantment aura || !aura.IsAura || players is null) return null;
        var battlefield = players
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .OfType<Permanent>()
            .Where(p => !ReferenceEquals(p, aura))
            .ToList();
        if (ByName.TryGetValue(name, out var build) || ByName.TryGetValue(aura.Name, out build))
            return CasterSideFirst(build(aura, caster, battlefield), caster);
        try
        {
            return oracleText is not null && AuraEnchantClauseParser.ParseTargetPredicate(oracleText) is not null
                ? CasterSideFirst(AuraSpellDefinitionBuilder.ForAuraFromOracle(aura, oracleText, battlefield), caster)
                : null;
        }
        catch (NotSupportedException)
        {
            return null; // "Enchant player" (a Curse): not a permanent target.
        }
    }

    /// <summary>
    /// Candidates ordered for a chooser that takes the first of equals: the
    /// caster's own permanents first, unless the Aura is removal (Pacifism),
    /// then the opponents' first. Legality is unchanged (every candidate stays).
    /// </summary>
    private static SpellDefinition CasterSideFirst(SpellDefinition definition, Player caster)
    {
        if (definition.TargetRequests.Count != 1) return definition;
        var request = definition.TargetRequests[0];
        var removal = (request.Intent & BotIntent.Removal) != 0;
        bool Mine(object c) => c is Permanent p && ReferenceEquals(p.Controller ?? p.Owner, caster);
        var ordered = request.LegalCandidates.OrderBy(c => Mine(c) == removal ? 1 : 0).ToList();
        return definition with { TargetRequests = new[] { request with { LegalCandidates = ordered, PoolIsExact = true } } };
    }
}
