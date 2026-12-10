using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.CardData;

/// <summary>
/// #4191 — an Aura's enchant ability (CR 702.5a), read from its printed
/// "Enchant [object]" line into the engine's one description of a set of
/// objects (<see cref="TargetSpec"/>). The one reading answers both
/// questions the rules ask of it:
/// <list type="bullet">
///   <item>what an Aura spell targets as it is cast (CR 303.4a, 601.2c) and
///   whether that target is still legal as it resolves (CR 608.2b), through
///   <see cref="TargetEvaluator"/> like every other target;</item>
///   <item>whether the object an Aura on the battlefield is attached to is
///   still one it can enchant (CR 303.4c, 704.5m):
///   <see cref="CanEnchant"/>.</item>
/// </list>
/// A resolving Aura spell enters the battlefield attached to its target
/// (CR 608.3c): the definition's one effect attaches it before the
/// card moves.
/// <para>
/// Rule 303.4f uses the same reading for a nontargeting entry choice.
/// </para>
/// </summary>
public static class AuraEnchant
{
    private static readonly Regex EnchantLine = new(
        @"(?m)^Enchant (?<what>[^\n(]+?)\s*(?:\(|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly ConcurrentDictionary<string, TargetSpec?> ByName = new(StringComparer.Ordinal);

    private static readonly TargetSpec RoleEnchants = TargetSpec.Target("target creature");

    /// <summary>What the printed text says the Aura enchants ("creature you
    /// control"), without reminder text; null when it has no enchant line.</summary>
    public static string? Clause(string? oracleText)
    {
        if (string.IsNullOrWhiteSpace(oracleText)) return null;
        var m = EnchantLine.Match(oracleText);
        return m.Success ? m.Groups["what"].Value.Trim().TrimEnd('.') : null;
    }

    /// <summary>
    /// The enchant ability of <paramref name="oracleText"/> as a target
    /// requirement (CR 303.4a: "Enchant creature" targets a creature); null
    /// when there is no enchant line or the engine does not read all of it.
    /// </summary>
    public static TargetSpec? Spec(string? oracleText)
    {
        if (Clause(oracleText) is not { } clause) return null;
        var phrase = $"target {clause}";
        if (!EnchantsPermanents(TargetCandidateService.Classify(phrase)) && clause is not
            ("player" or "opponent" or "instant card in a graveyard" or "creature card in a graveyard")) return null;
        if (TargetCandidateService.UnreadRestriction(phrase) is not null) return null;
        // #4908 — types side by side ("artifact creature") and alternatives
        // ("creature or Vehicle") are read exactly by the one reader.
        return TargetSpec.Target(phrase);
    }

    /// <summary>The enchant ability of the card named <paramref name="name"/>,
    /// from the card data; null for a name not in it or a line not read.</summary>
    public static TargetSpec? SpecOf(string? name) =>
        string.IsNullOrEmpty(name)
            ? null
            : ByName.GetOrAdd(name, static n => Spec(EmbeddedCardRepository.Shared.GetByName(n)?.OracleText));

    /// <summary>
    /// The definition an Aura spell is cast with: one target, what its
    /// enchant ability allows (CR 303.4a, 601.2c), and on resolution the
    /// Aura attached to it as it enters (CR 608.3). Null when
    /// <paramref name="oracleText"/> has no enchant line the engine reads.
    /// </summary>
    public static SpellDefinition? Definition(string? oracleText, BotIntent intent = BotIntent.None) =>
        Spec(oracleText) is { } spec
            ? new SpellDefinition(
                Modes: Array.Empty<string>(),
                HasVariableX: false,
                TargetRequests: new[] { TargetRequest.For(spec, intent) },
                EffectFactory: static _ => AttachOnResolution)
            : null;

    private static readonly IReadOnlyList<IEffect> AttachOnResolution = new IEffect[]
    {
        // CR 608.3 — runs as the spell resolves, before the card
        // moves, so the Aura enters attached. The target is the one that
        // passed the CR 608.2b recheck.
        Effect.WithContext("the Aura enters attached to its target", static rc =>
        {
            if (rc.SourceCard is Permanent aura
                && rc.ChosenTargets.Count > 0 && rc.ChosenTargets[0].Count > 0
                && rc.ChosenTargets[0][0] is { } host)
            {
                aura.AttachAura(host);
            }
        }),
    };

    // Rule 707.2. Take the enchant ability from the face being copied, including
    // an in-memory definition or a Role with no printed card in the repository.
    internal static TargetSpec? Printed(Permanent aura)
    {
        if (CurrentTypes.HasSubtype(aura, CardSubtype.Role)) return RoleEnchants;
        foreach (var ability in aura.Abilities.OfType<KeywordAbility>())
            if (ability.Keyword.StartsWith("Enchant ", StringComparison.OrdinalIgnoreCase))
                return Spec(ability.Keyword);
        return aura.UpBackFace is { } back ? Spec(back.OracleText) : SpecOf(aura.PrintedName);
    }

    internal static TargetSpec? Reading(Permanent aura, CopySpec? copy) =>
        copy is null ? Printed(aura) : copy.Enchant is { } text ? Spec(text) : null;

    /// <summary>Rule 303.4c, 704.5m. Ongoing legality on the battlefield.</summary>
    public static bool CanEnchant(Permanent aura, object host)
    {
        var copy = aura.ActiveEffects is { } effects ? CopyGifts.Latest(effects, aura) : null;
        var spec = Reading(aura, (copy?.Def.Parts[0] as LayerPart.Copy)?.Spec);
        if (aura.LiveState.EnchantOnly is { } returned)
        {
            if (!ReferenceEquals(returned.Current, host)) return false;
            spec = RoleEnchants; // "enchant creature put onto the battlefield with [this Aura]"
        }
        return !aura.IsEffectivelyCreature() && aura.Controller is { } you && Allows(aura, spec, host, you, aura, entering: false);
    }

    internal static bool Allows(Permanent aura, TargetSpec? spec, object host, Player you, object source, bool entering)
    {
        if (spec is null || ReferenceEquals(host, aura)) return false;
        var phrase = spec.Description;
        // Rule 113.6. A creature card's protection functions on the battlefield.
        if (TargetCandidateService.Classify(phrase) == TargetCategory.GraveyardCard)
            return host is Card card && TargetCandidateService.MatchesGraveyardCard(card, phrase);
        if (Protection.IsProtectedFrom(host, source)) return false;
        if (host is Player seat)
            return !seat.HasLost && (phrase == "target player" || (phrase == "target opponent" && seat != you));
        if (host is not Permanent { Zone: ZoneType.Battlefield } permanent) return false;
        if (permanent.ActiveEffects?.ForbidsEnchanting(permanent, entering) == true) return false;
        if (phrase.Contains("with another Aura attached to it", StringComparison.OrdinalIgnoreCase)
            && !permanent.Attachments.Any(other => other != aura && CurrentTypes.HasSubtype(other, CardSubtype.Aura))) return false;
        return TargetCandidateService.MatchesPhrase(host, phrase, you);
    }

    private static bool EnchantsPermanents(TargetCategory category) => category is
        TargetCategory.Creature or TargetCategory.Planeswalker or TargetCategory.CreatureOrPlaneswalker
        or TargetCategory.Permanent or TargetCategory.NonlandPermanent or TargetCategory.Artifact
        or TargetCategory.Enchantment or TargetCategory.Land or TargetCategory.ArtifactOrEnchantment
        or TargetCategory.PermanentTypes;
}
