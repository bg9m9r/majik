using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Sacrifice two artifacts" — activated-ability cost (CR 117 / CR 701.16).
/// Picks two artifacts the controller controls, removes them from the
/// battlefield, and puts them into their owners' graveyards.
///
/// Implements <see cref="ICost"/> so it slots directly into an
/// <see cref="Majik.Core.Abilities.ActivatedAbility"/> cost list — sibling
/// shape to <see cref="SacrificeAnArtifactCost"/>. Used by Sai, Master
/// Thopterist's draw-a-card activation ({2}, Sacrifice two artifacts:
/// Draw a card.).
///
/// CR 117.3 — costs must be paid in full; this cost rejects payment
/// (via <see cref="CanPay"/>) when fewer than two artifacts are on the
/// controller's battlefield (excluding the optional source).
///
/// ## Deferred (v1 gaps)
/// - <see cref="Targets"/> may be set by the agent before <see cref="Pay"/>
///   is called; otherwise the first two eligible artifacts are chosen
///   deterministically. Full agent-driven target prompting is the next
///   step — same gap as <see cref="SacrificeAnArtifactCost"/>.
/// - <b>Source exclusion</b>: callers that want a "sacrifice two artifacts
///   other than ~" shape should pass an <paramref name="excludeSource"/>
///   reference. Sai itself is NOT an artifact, so the default null is
///   correct — Sai cannot be picked even if the printed wording were
///   "any artifact you control".
///
/// ## Re-homable (STAGE 1)
/// Implements <see cref="IRebindableCost"/> so
/// <see cref="Majik.Core.Abilities.ActivatedAbility.RebindTo"/> can re-home the
/// captured <see cref="_excludeSource"/> when the owning ability is re-sourced
/// onto a new permanent (CR 707.2 copy machinery / Agatha's Soul Cauldron
/// granted abilities — CR 613.1f / 702.49). Sai's <c>{2}, Sacrifice two
/// artifacts: Draw a card</c> is granted by Agatha's Soul Cauldron via
/// <c>RebindTo</c> of the REAL ability (a "sacrifice two artifacts" cost is
/// OUTSIDE the <c>OracleActivatedAbilityBinder</c> reconstructable grammar).
/// Without this seam the re-homed cost's <see cref="_excludeSource"/> would
/// still name the EXILED Sai rather than the bearer — a posture-clean no-op
/// today (Sai is not an Artifact, so the original Sai is never an eligible
/// pick anyway), but closing the seam keeps the cost's captured source
/// consistent with the rebound ability so a future Artifact-typed exclude
/// source re-homes correctly. <see cref="RebindTo"/> returns an equivalent
/// cost whose <see cref="_excludeSource"/> is the new source (carrying the
/// same event bus); the per-activation <see cref="Targets"/> state is reset on
/// the fresh copy (it is per-activation, not structural).
/// </summary>
public sealed class SacrificeTwoArtifactsCost : ICost, IRebindableCost, ISacrificeChoiceCost
{
    /// <summary>CR 701.16 — fixed count of artifacts to sacrifice.</summary>
    public const int Count = 2;

    private readonly Permanent? _excludeSource;
    private readonly IEventBus? _eventBus;

    /// <summary>
    /// Optionally set by the agent to indicate which two artifacts to
    /// sacrifice. When null the cost falls back to the first two eligible
    /// artifacts on the controller's battlefield (deterministic v1
    /// behaviour). After <see cref="Pay"/> returns successfully, this
    /// reflects the artifacts actually sacrificed so downstream effects
    /// can reference them.
    /// </summary>
    public IReadOnlyList<Permanent>? Targets { get; set; }

    /// <summary>
    /// Construct a "sacrifice two artifacts" cost. When
    /// <paramref name="excludeSource"/> is supplied, that permanent is
    /// excluded from the picker (use this when the ability text says
    /// "sacrifice two artifacts other than ~"). Default null — the
    /// source is eligible if it is itself an artifact.
    /// </summary>
    /// <param name="eventBus">Optional event bus — publishes a
    /// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) per sacrifice so
    /// aristocrat payoffs fire. Null preserves the legacy posture.</param>
    public SacrificeTwoArtifactsCost(Permanent? excludeSource = null, IEventBus? eventBus = null)
    {
        _excludeSource = excludeSource;
        _eventBus = eventBus;
    }

    public string Description =>
        _excludeSource == null
            ? "sacrifice two artifacts"
            : $"sacrifice two artifacts other than {_excludeSource.Name}";

    /// <inheritdoc/>
    public ICost RebindTo(object oldSource, object newSource)
    {
        // Pure: only re-home when our captured exclude-source IS the rebound
        // ability's original source; otherwise pass through unchanged
        // (CR 707.2). A null exclude-source carries no captured source, so it
        // is never re-homed. A fresh copy is returned so per-activation
        // Targets state never leaks into the source ability's cost.
        if (_excludeSource == null || !ReferenceEquals(_excludeSource, oldSource))
        {
            return this;
        }

        if (newSource is not Permanent newPermanent)
        {
            throw new ArgumentException(
                "SacrificeTwoArtifactsCost can only be re-homed onto a Permanent.",
                nameof(newSource));
        }

        return new SacrificeTwoArtifactsCost(excludeSource: newPermanent, eventBus: _eventBus);
    }

    /// <inheritdoc/>
    public bool CanPay(Player player)
    {
        if (player == null) return false;
        return EligibleArtifacts(player).Take(Count).Count() == Count;
    }

    /// <inheritdoc/>
    public void Pay(Player player)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));

        var picks = Picks(player);

        if (picks.Count < Count)
        {
            throw new InvalidOperationException(
                $"Cannot pay {Description}: only {picks.Count} eligible artifact(s) available.");
        }

        foreach (var pick in picks)
        {
            SacrificeCostHelper.Sacrifice(player, pick, _eventBus);
        }

        Targets = picks;
    }

    private IEnumerable<Permanent> EligibleArtifacts(Player player) =>
        SacrificeChoice.Controlled(player)
            .OfType<Permanent>()
            .Where(p => CurrentTypes.HasType(p, CardType.Artifact)
                     && (_excludeSource == null || !ReferenceEquals(p, _excludeSource)));

    /// <summary>CR 601.2h / 602.2b — the player chooses which permanents the
    /// cost sacrifices (asked through the shared sacrifice choice, with Cancel).</summary>
    int ISacrificeChoiceCost.SacrificeCount => Count;

    /// <summary>CR 701.21a — the permanents of the kind the player controls, least valuable first.</summary>
    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null ? Array.Empty<Permanent>() : SacrificeChoice.Eligible(player, p => CurrentTypes.HasType(p, CardType.Artifact) && (_excludeSource == null || !ReferenceEquals(p, _excludeSource)));

    /// <summary>Stamp the player's choice (CR 601.2h).</summary>
    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        Targets = chosen is { Count: > 0 } ? chosen.ToList() : null;

    /// <summary>The chosen permanents while they are still a legal payment
    /// (CR 400.7); otherwise (nothing asked: a test or an engine-made
    /// activation) the least valuable eligible ones.</summary>
    private List<Permanent> Picks(Player player)
    {
        var eligible = EligiblePermanents(player);
        return Targets is { } chosen && chosen.Count == Count
               && chosen.Distinct(ReferenceEqualityComparer.Instance).Count() == Count
               && chosen.All(c => eligible.Contains(c))
            ? chosen.ToList()
            : eligible.Take(Count).ToList();
    }
}
