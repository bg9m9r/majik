namespace Majik.Core.Targeting;

/// <summary>
/// #4601 (structural step 7.4) — one target requirement of a spell or ability,
/// as data (CR 115.1, 601.2c, 602.2b, 603.3d): what can be chosen
/// (<see cref="Filter"/>), how many (<see cref="Min"/> to <see cref="Max"/>; "up
/// to" and "any number" have a minimum of 0, CR 115.1d, 601.2c), and the rules
/// on the choice (<see cref="Rules"/>).
///
/// <para>Every question about a target is answered from the spec by
/// <see cref="TargetEvaluator"/>, one evaluation: the candidates offered when
/// the spell is cast or the ability is put on the stack (CR 601.2c), the
/// client's highlight (the prompt carries exactly those candidates), whether
/// the action can be taken at all (the dry run, CR 601.2c / 602.2b) and whether
/// a chosen target is still legal as the spell or ability resolves (CR 608.2b).
/// They cannot disagree.</para>
///
/// <para><see cref="Description"/> is the printed phrase. It labels the prompt
/// and its kind words ("spell", "player", "ability") are the CR 115.1 check
/// every choice passes (<see cref="TargetCandidateService.IsLegalChoice"/>).</para>
/// </summary>
public sealed record TargetSpec(Selector Filter, int Min, int Max, TargetRules Rules)
{
    /// <summary>The printed target phrase ("target creature an opponent controls").</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>A spec read from a printed phrase: the engine's reading of the
    /// phrase is the filter (<see cref="Selector.Described"/>), and "another"
    /// in it excludes the source (CR 115.1).</summary>
    public static TargetSpec Target(string phrase, int min = 1, int max = 1) =>
        new(Selector.Described(phrase), min, max, TargetRules.FromPhrase(phrase)) { Description = phrase };

    /// <summary>A requirement the phrase reader cannot express yet: the printed
    /// phrase with its filter written as a static function
    /// (<see cref="Selector.Custom"/>, counted with it). "Another" in the phrase
    /// excludes the source, as in <see cref="Target"/>.</summary>
    public static TargetSpec Matching(
        string phrase, Func<SelectorView, IReadOnlyList<object>> select, int min = 1, int max = 1) =>
        new(Selector.Custom(select), min, max, TargetRules.FromPhrase(phrase)) { Description = phrase };

    /// <summary><see cref="Matching(string, Func{SelectorView, IReadOnlyList{object}}, int, int)"/>
    /// for a filter with a parameter
    /// (<see cref="Selector.Custom{TArgument}"/>).</summary>
    public static TargetSpec Matching<TArgument>(
        string phrase, TArgument argument, Func<SelectorView, TArgument, IReadOnlyList<object>> select,
        int min = 1, int max = 1) =>
        new(Selector.Custom(argument, select), min, max, TargetRules.FromPhrase(phrase)) { Description = phrase };

    /// <summary>A choice among objects an effect has already worked out, raised
    /// as it resolves or as a spell's definition is built
    /// (<see cref="Selector.Objects"/>).</summary>
    public static TargetSpec Among(string phrase, IReadOnlyList<object> objects, int min = 1, int max = 1) =>
        new(Selector.Objects(objects), min, max, TargetRules.FromPhrase(phrase)) { Description = phrase };

    // ---- Builders for the common shapes (the histogram in #4601's PR). Each
    // reads exactly what the phrase says through the one engine reading, so a
    // builder and a template that prints the same phrase agree by construction.

    /// <summary>"target creature".</summary>
    public static TargetSpec Creature() => Target("target creature");
    /// <summary>"target creature you control".</summary>
    public static TargetSpec CreatureYouControl() => Target("target creature you control");
    /// <summary>"target creature you don't control".</summary>
    public static TargetSpec CreatureYouDontControl() => Target("target creature you don't control");
    /// <summary>"target creature an opponent controls".</summary>
    public static TargetSpec CreatureAnOpponentControls() => Target("target creature an opponent controls");
    /// <summary>"any target" (CR 115.4: a creature, a player, a planeswalker or a battle).</summary>
    public static TargetSpec AnyTarget() => Target("any target");
    /// <summary>"target player".</summary>
    public static TargetSpec Player() => Target("target player");
    /// <summary>"target opponent".</summary>
    public static TargetSpec Opponent() => Target("target opponent");
    /// <summary>"target planeswalker".</summary>
    public static TargetSpec Planeswalker() => Target("target planeswalker");
    /// <summary>"target creature or planeswalker".</summary>
    public static TargetSpec CreatureOrPlaneswalker() => Target("target creature or planeswalker");
    /// <summary>"target permanent".</summary>
    public static TargetSpec Permanent() => Target("target permanent");
    /// <summary>"target nonland permanent".</summary>
    public static TargetSpec NonlandPermanent() => Target("target nonland permanent");
    /// <summary>"target artifact".</summary>
    public static TargetSpec Artifact() => Target("target artifact");
    /// <summary>"target enchantment".</summary>
    public static TargetSpec Enchantment() => Target("target enchantment");
    /// <summary>"target artifact or enchantment".</summary>
    public static TargetSpec ArtifactOrEnchantment() => Target("target artifact or enchantment");
    /// <summary>"target land".</summary>
    public static TargetSpec Land() => Target("target land");
    /// <summary>"target spell".</summary>
    public static TargetSpec Spell() => Target("target spell");
    /// <summary>"target spell with a single target" (CR 115.9a).</summary>
    public static TargetSpec SpellWithSingleTarget() => Target("target spell with a single target");
    /// <summary>"target creature spell".</summary>
    public static TargetSpec CreatureSpell() => Target("target creature spell");
    /// <summary>"target noncreature spell".</summary>
    public static TargetSpec NoncreatureSpell() => Target("target noncreature spell");

    /// <summary>"up to <paramref name="n"/>" of this spec (CR 115.1d, 601.2c): a minimum of 0.</summary>
    public TargetSpec UpTo(int n) => this with { Min = 0, Max = n };

    /// <summary>Exactly <paramref name="n"/> targets ("two target creatures").</summary>
    public TargetSpec Exactly(int n) => this with { Min = n, Max = n };

    /// <summary>"another …" (CR 115.1): the source is not a candidate.</summary>
    public TargetSpec Another() => this with { Rules = Rules with { NotItsSource = true } };

    /// <summary>"any other target" (Arc Trail): not a target of the earlier
    /// requirement <paramref name="requirement"/> (CR 601.2c).</summary>
    public TargetSpec DistinctFrom(int requirement) => this with { Rules = Rules with { DistinctFromRequest = requirement } };

    /// <summary>"target creature that player controls" (Searing Blaze): controlled
    /// by the earlier requirement <paramref name="requirement"/>'s pick (CR 601.2c).</summary>
    public TargetSpec ControlledByPickOf(int requirement) => this with { Rules = Rules with { ControlledByRequest = requirement } };
}

/// <summary>
/// #4601 — the rules on choosing a requirement's targets that are not a property
/// of each object alone (CR 115.1, 601.2c).
/// </summary>
/// <param name="NotItsSource">"another target …": the spell's or ability's own
/// source is not a candidate.</param>
/// <param name="DistinctFromRequest">"any other target": not one of the targets
/// chosen for that earlier requirement (index among the spell's or ability's
/// requirements).</param>
/// <param name="ControlledByRequest">"target creature that player controls":
/// controlled by the player that earlier requirement chose (or that
/// planeswalker's controller).</param>
public sealed record TargetRules(
    bool NotItsSource = false,
    int? DistinctFromRequest = null,
    int? ControlledByRequest = null)
{
    /// <summary>No rule beyond the filter.</summary>
    public static TargetRules None { get; } = new();

    private static readonly System.Text.RegularExpressions.Regex AnotherRx = new(
        @"\banother\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The rules a printed phrase states: "another" excludes the source.</summary>
    public static TargetRules FromPhrase(string? phrase) =>
        AnotherRx.IsMatch(phrase ?? string.Empty) ? new TargetRules(NotItsSource: true) : None;
}
