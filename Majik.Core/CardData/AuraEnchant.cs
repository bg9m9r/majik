using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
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
/// An Aura whose line the engine does not read in full (a player, a card in
/// a graveyard, a restriction with unread words) has no spec: it gets no
/// cast definition here, and <see cref="CanEnchant"/> does not judge it.
/// A wording must be read whole or not at all: a spec that leaves out a
/// printed restriction would offer targets the Aura cannot enchant.
/// </para>
/// </summary>
public static class AuraEnchant
{
    private static readonly Regex EnchantLine = new(
        @"(?m)^Enchant (?<what>[^\n(]+?)\s*(?:\(|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TwoTypesSideBySide = new(
        @"\b(?:artifact|creature|enchantment|land|planeswalker|battle)\s+(?:artifact|creature|enchantment|land|planeswalker|battle)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly ConcurrentDictionary<string, TargetSpec?> ByName = new(StringComparer.Ordinal);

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
        if (!EnchantsPermanents(TargetCandidateService.Classify(phrase))) return null;
        if (TargetCandidateService.UnreadRestriction(phrase) is not null) return null;
        // "creature or Vehicle": the reader would ask for a creature that is
        // a Vehicle. A subtype beside "or" is not read as an alternative.
        if (clause.Contains(" or ", StringComparison.Ordinal)
            && TargetCandidateService.SubtypeRider(phrase) is not null) return null;
        // "artifact creature" (Domineer): the reader would ask for any
        // creature. Two card types side by side are both required, and it
        // reads only one of them.
        if (TwoTypesSideBySide.IsMatch(clause)) return null;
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
                && rc.ChosenTargets[0][0] is Permanent host)
            {
                aura.AttachTo(host);
            }
        }),
    };

    /// <summary>
    /// CR 303.4c, 704.5m — whether <paramref name="host"/> is an object
    /// <paramref name="aura"/>'s enchant ability allows, as things are now:
    /// its current types and characteristics, and "you" as the Aura's
    /// controller ("Enchant creature you control" after the creature changes
    /// controller, CR 303.4e). Not a targeting question: hexproof and shroud
    /// do not matter (protection is its own rule, CR 702.16c). True for an
    /// Aura whose enchant line the engine does not read.
    /// </summary>
    public static bool CanEnchant(Permanent aura, Permanent host)
    {
        ArgumentNullException.ThrowIfNull(aura);
        ArgumentNullException.ThrowIfNull(host);
        if (SpecOf(aura.Name) is not { } spec) return true;
        return aura.Controller is not { } you
            || TargetCandidateService.MatchesPhrase(host, spec.Description, you);
    }

    private static bool EnchantsPermanents(TargetCategory category) => category is
        TargetCategory.Creature or TargetCategory.Planeswalker or TargetCategory.CreatureOrPlaneswalker
        or TargetCategory.Permanent or TargetCategory.NonlandPermanent or TargetCategory.Artifact
        or TargetCategory.Enchantment or TargetCategory.Land or TargetCategory.ArtifactOrEnchantment
        or TargetCategory.PermanentTypes;
}
