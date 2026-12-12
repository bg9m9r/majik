using Majik.Core.Primitives;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using static Majik.Core.CardData.SpellTemplates.SpellTemplateHelpers;

namespace Majik.Core.CardData;

/// <summary>
/// Synthesizes mana abilities from a card's TypeLine + OracleText:
///  - Basic lands (subtype Mountain/Forest/Plains/Island/Swamp) → fixed
///    tap-for-one-color, regardless of oracle text (Scryfall sometimes
///    omits the rules-text on a basic).
///  - Otherwise, scan oracle text for "{T}: Add {COLOR}." patterns —
///    handles Llanowar Elves, Mox, etc.
///
/// Limitations: ignores cost prefixes that aren't pure {T}, multi-color
/// modal mana ("Add one mana of any color"), and conditional triggers.
/// Those are deliberate gaps left for a richer binder.
/// </summary>
public static class OracleManaBinder
{
    // Shared with Majik.Core.Effects.EffectiveManaAbilities so printed
    // basic-land binding and Layer-4 retyping-induced override stay in
    // sync. See <see cref="BasicLandManaColors"/>.
    private static IReadOnlyDictionary<CardSubtype, string> BasicLandColors
        => BasicLandManaColors.Map;

    // A quoted ability is one an effect gives to an object (CR 113.3, 613.1f),
    // mostly to something else: "Equipped creature has \"{T}: Add …\"" (Paradise
    // Mantle), "Enchanted land has …", "Lands you control have …", a token it
    // creates ("a Powerstone token. (It's an artifact with \"{T}: Add {C}. …\")").
    // The card's own only when the words before it give it to the card itself.
    private static readonly Regex QuotedAbilityRegex = new("\"[^\"]*\"", RegexOptions.CultureInvariant);

    // "This Saga gains" (Urza's Saga), "this creature has", "As long as this
    // creature is modified, it has", "(This land isn't a spell, … it has"
    // (Dryad Arbor), "this artifact enter as a copy …, it has". Those gained
    // under a condition are bound without it (#5039).
    private static readonly Regex GivenToThisCardRegex = new(
        @"(?:\bthis (?:Saga|creature|land|artifact|enchantment) (?:gains|has)"
        + @"|\bthis creature is \w+, it has"
        + @"|\bThis land isn't a spell[^""()]*\bit has"
        + @"|\bthis \w+ enter as a copy [^""]*\bit has)(?: \w+ and)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // #3949 — a mana ability whose cost is mana and {T}: "{R/G}, {T}: Add
    // {R}{R}, {R}{G}, or {G}{G}." (the filter lands), "{1}, {T}: Add one mana
    // of any color." The cost is read from the card's text (CR 605.1, 107.4e)
    // and declared on the ability (ManaAbilityCosts.PayMana), so the payment
    // charges it. Anchored at a line start: without it the bare-{T} regexes
    // below matched the "{T}: Add {R}{R}" inside such a line and bound the
    // ability free.
    private static readonly Regex ManaAndTapManaRegex = new(
        @"^(?<cost>(?:\{(?:\d+|[WUBRGC](?:/[WUBRGCP])?)\})+)\s*,\s*\{T\}\s*:\s*Add\s+(?<out>[^.\r\n]+)\.",
        RegexOptions.IgnoreCase | RegexOptions.Multiline);

    // One option of such a line's output list: "{R}{G}".
    private static readonly Regex CounterReplacesTapOutput = new(
        @"\{T\}: Add (\{[WUBRGC]\})\. If [^\n.]+ has an? (\w+) counter on it, instead add one mana of any color\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static void BindCounterOutput(Permanent permanent, Player controller, ManaCost ordinary, Counters.CounterType kind)
    {
        permanent.AddAbility(new ManaAbility(permanent, controller, ordinary, ManaRead.Counters(permanent, kind, static n => n == 0)));
        foreach (var pip in "WUBRG")
            permanent.AddAbility(new ManaAbility(permanent, controller, ManaCost.Parse(pip.ToString()),
                ManaRead.Counters(permanent, kind, static n => n > 0)));
    }

    private static readonly Regex ManaOptionRegex = new(@"^(?:\{[WUBRGC]\})+$", RegexOptions.IgnoreCase);

    // {T}: Add {R}.  or  {T}: Add {R}{R}.  or  {T}: Add one {G}.
    private static readonly Regex TapForManaRegex = new(
        @"\{T\}\s*:\s*Add\s+((?:\{[WUBRGC]\}\s*)+)",
        RegexOptions.IgnoreCase);

    // {T}: Add {R} or {W}.   — dual-color lands (Ravnica shocks, Triomes,
    // checks, painlands, etc.). Binds a separate ManaAbility per option;
    // the bot picks whichever colour it needs at activation time.
    private static readonly Regex TapForModalManaRegex = new(
        @"\{T\}\s*:\s*Add\s+(\{[WUBRGC]\})(?:\s*,\s*(\{[WUBRGC]\}))?(?:\s*,?\s*or\s+(\{[WUBRGC]\}))",
        RegexOptions.IgnoreCase);

    // {T}: Add one mana of any color.  — Mox Opal, City of Brass, etc.
    // Bind as five separate ManaAbility options (one per WUBRG).
    // Not "... of any color in your commander's color identity": that clause
    // is CommanderIdentityManaRegex's, and never five free colours.
    private static readonly Regex TapForAnyColorRegex = new(
        @"\{T\}\s*:\s*Add\s+one\s+mana\s+of\s+any\s+color(?!\s+in\s+your\s+commander)",
        RegexOptions.IgnoreCase);

    // {T}: Add one mana of any color in your commander's color identity.
    // — Command Tower, Arcane Signet, Commander's Sphere, Path of Ancestry,
    // Hidden Hideout (CR 903.4, 106.5). Bound by CommanderIdentityMana: only
    // the colours of the controller's commanders' identity, none without one.
    private static readonly Regex CommanderIdentityManaRegex = new(
        @"(?<!,\s*)\{T\}\s*:\s*Add\s+one\s+mana\s+of\s+any\s+color\s+in\s+your\s+commander's\s+color\s+identity\.?",
        RegexOptions.IgnoreCase);

    // {T}, Pay 1 life: Add {U} or {R}.  — Modern Horizons "Horizon Canopy"
    // painless-dual cycle (Fiery Islet, Sunbaked Canyon, Silent Clearing,
    // Nurturing Peatland, Waterlogged Grove, Horizon Canopy). The cost prefix
    // is "{T}, Pay 1 life:" rather than a bare "{T}:", so the standard
    // tap-for-mana regexes never match it. Each colour is bound as a separate
    // pay-life ManaAbility (life-floor gate, CR 119.4) via HorizonLandBinder.
    private static readonly Regex PayLifeDualManaRegex = new(
        @"\{T\}\s*,\s*Pay\s+1\s+life\s*:\s*Add\s+(\{[WUBRGC]\})\s*or\s+(\{[WUBRGC]\})",
        RegexOptions.IgnoreCase);

    // {T}, Pay 1 life: Add one mana of any color.  — Mana Confluence
    // (Journey into Nyx). The any-colour sibling of the Horizon Canopy
    // pay-life dual above: the cost prefix is "{T}, Pay 1 life:" (NOT a bare
    // {T}), so neither TapForAnyColorRegex nor the dual pay-life regex match
    // it. Binds five pay-life ManaAbility options (one per WUBRG). The
    // life-floor gate is the precise CR 119.4 reading — payable at exactly
    // 1 life (drops to 0), NOT the stricter "> 1" HorizonLandBinder gate.
    private static readonly Regex PayLifeAnyColorRegex = new(
        @"\{T\}\s*,\s*Pay\s+1\s+life\s*:\s*Add\s+one\s+mana\s+of\s+any\s+color\.(?:\s*Activate only if you control an (?<type>artifact)\.)?",
        RegexOptions.IgnoreCase);

    // {T}, Remove a mining counter from this land: Add one mana of any color.
    // If there are no mining counters on this land, sacrifice it.
    //   — Gemstone Mine (Weatherlight + reprints). The cost prefix is
    // "{T}, Remove a mining counter from this land:" (NOT a bare {T}), so the
    // bare TapForAnyColorRegex never matches this line — there is no risk of a
    // free any-colour ability slipping in. Binds five counter-cost ManaAbility
    // options (one per WUBRG); each removes a mining counter as part of the
    // activation cost (CR 119.4 — the cost must be payable) and, when the last
    // counter is gone, sacrifices the land (CR 701.16). The "enters with three
    // mining counters" rider is wired as an ETB trigger (see BindGemstoneMine)
    // because EntersWithCountersReplacement only models +1/+1 counters today.
    private static readonly Regex GemstoneMineCounterManaRegex = new(
        @"\{T\}\s*,\s*Remove\s+a\s+mining\s+counter\s+from\s+this\s+land\s*:\s*"
        + @"Add\s+one\s+mana\s+of\s+any\s+color",
        RegexOptions.IgnoreCase);

    // "This land enters with three mining counters on it." — Gemstone Mine's
    // ETB rider. Parameterised on the count word so a future variant reads
    // cleanly; today only "three" ships.
    private static readonly Regex EntersWithMiningCountersRegex = new(
        @"enters\s+with\s+(?<n>a|an|one|two|three|four|five|six|seven|eight|nine|ten|\d+)"
        + @"\s+mining\s+counters?\s+on\s+it",
        RegexOptions.IgnoreCase);

    // "{T}: Add one mana of any type that a land you control could produce."
    //   — Reflecting Pool (Tempest). The set of producible mana types is NOT
    // fixed — it is recomputed at every legality check from the lands the
    // controller currently controls. Modelled as six fixed-type ManaAbility
    // instances (WUBRG + {C}), each gated so it is legal ONLY while some OTHER
    // land the controller controls could produce that type (CR 605.1a). Lands
    // are never routed through their [CardName] factory, so this binder is the
    // ONLY prod binding path — it ports the (test-only) ReflectingPoolFactory
    // logic verbatim. A "type" is one of W/U/B/R/G plus colorless (CR 107.4c).
    private static readonly Regex ReflectingPoolManaRegex = new(
        @"\{T\}\s*:\s*Add\s+one\s+mana\s+of\s+any\s+type\s+that\s+a\s+land\s+you\s+control\s+could\s+produce",
        RegexOptions.IgnoreCase);

    // "{T}: Add {A} or {B}. Each opponent gains 1 life." — Grove of the
    // Burnwillows (Future Sight), the "reverse painland". The coloured modes
    // produce one of two colours AND give each opponent 1 life (CR 119.3). This
    // is a bare-{T} modal line, so TapForModalManaRegex would otherwise bind the
    // two coloured options WITHOUT the lifegain rider — the rider must be
    // intercepted here. Mana abilities resolve immediately with no
    // ResolutionContext (CR 605.3), so the "each opponent" set is read off the
    // ambient GamePlayersRegistry at activation (CR 102.4 — controller excluded).
    // Group 1/2 = the two producible colours.
    private static readonly Regex EachOpponentGainsLifeDualManaRegex = new(
        @"\{T\}\s*:\s*Add\s+(\{[WUBRGC]\})\s+or\s+(\{[WUBRGC]\})\.\s*Each\s+opponent\s+gains\s+1\s+life",
        RegexOptions.IgnoreCase);

    // "{T}, Pay 2 life: Add {C}." — Boseiju, Who Shelters All (Champions of
    // Kamigawa). A {C}-producing mana ability with an additional "lose 2 life"
    // activation cost (CR 605.1a / 119.4). The "spent on an instant/sorcery →
    // can't be countered" rider (CR 701.5b / 106.4) is wired via the produced
    // {C}'s ManaAbility.Rider (per-slot mana provenance →
    // PendingCastUncounterable → Spell.CannotBeCountered), in lock-step with
    // BoseijuWhoSheltersAllFactory. The pay-life cost prefix is
    // "{T}, Pay 2 life:" (NOT a bare {T}), so the bare tap-for-mana regexes
    // never match it. Ports BoseijuWhoSheltersAllFactory.
    private static readonly Regex PayTwoLifeColorlessManaRegex = new(
        @"\{T\}\s*,\s*Pay\s+2\s+life\s*:\s*Add\s+\{C\}",
        RegexOptions.IgnoreCase);

    // "{T}: Add one mana of the chosen color." — Sunken Citadel /
    // Temple of the Dragon Queen "as it enters, choose a color" cycle
    // (CR 614.12). The chosen colour is decided as the land enters by the ETB
    // ChooseColorReplacement (registered via ChooseColorLandBinder on the
    // ScryfallCardFactory replacement bus), which prompts the controller's
    // agent (IPlayerAgent.ChooseColorAsync) and stamps the pick onto a shared
    // ColorChoice holder. The synthesized ManaAbility reads that holder through
    // a dynamic generator at activation, so exactly the SINGLE chosen colour is
    // producible — the printed restriction, not the old over-permissive
    // five-WUBRG binding. See BindChosenColorLand below.
    private static readonly Regex ChosenColorOneManaRegex = new(
        @"\{T\}\s*:\s*Add\s+one\s+mana\s+of\s+the\s+chosen\s+color",
        RegexOptions.IgnoreCase);

    // "{T}: Add two mana of the chosen color. Spend this mana only to activate
    // abilities of land sources." — Sunken Citadel's restricted double-mana
    // ability (CR 605.1a / 106.4). One dynamic-output double-pip ManaAbility
    // reading the shared ColorChoice (the chosen colour decided at ETB), stamped
    // with a land-ability-only SpendRestriction enforced by the
    // ManaPaymentResolver (CR 106.4).
    private static readonly Regex ChosenColorTwoManaLandAbilityRegex = new(
        @"\{T\}\s*:\s*Add\s+two\s+mana\s+of\s+the\s+chosen\s+color\.\s*Spend\s+this\s+mana\s+only\s+to\s+activate\s+abilities\s+of\s+land\s+sources",
        RegexOptions.IgnoreCase);

    // The five colours plus colorless — the complete set of mana "types" a
    // Reflecting Pool can ever reflect (CR 107.4c / 106.1b).
    private static readonly string[] ReflectingPoolManaTypes = { "W", "U", "B", "R", "G", "C" };

    /// <summary>
    /// Attaches the correct <see cref="ManaAbility"/> to a basic land that
    /// already has its controller set. Idempotent — if the card is not a
    /// Basic land with a known subtype, nothing is added.
    /// </summary>
    public static bool BindBasicLandMana(ICard card, Player controller)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (controller == null) throw new ArgumentNullException(nameof(controller));
        return TryBindBasicLand(card, controller);
    }

    public static void Bind(ICard card, CardEntity entity, Player controller)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (controller == null) throw new ArgumentNullException(nameof(controller));

        if (TryBindBasicLand(card, controller)) return;
        TryBindFromOracle(card, entity, controller);
    }

    /// <summary>
    /// Parse the "{T}: Add …" mana-ability clauses out of <paramref name="oracleText"/>
    /// and return one <see cref="ManaCost"/> per <see cref="ManaAbility"/> that
    /// <see cref="Bind"/> would attach — WITHOUT mutating any card. The same
    /// regexes drive both methods, so a card's printed mana abilities and this
    /// list stay in lock-step.
    ///
    /// <para>This is the card-identity-agnostic core that makes a "{T}: Add {C}"
    /// mana ability RE-HOMABLE to an arbitrary source: a caller can take the
    /// returned costs and build fresh <see cref="ManaAbility"/> instances homed
    /// to any permanent (CR 605.1a). The canonical consumer is Agatha's Soul
    /// Cauldron's ability-grant static — it grants each imprinted creature card's
    /// mana abilities to the bearer by re-running this parse against the imprinted
    /// card's oracle text and constructing mana abilities sourced on the bearer.
    /// Only the {T}-cost mana clauses are returned; non-mana activated abilities
    /// (e.g. "{2}: this gets +1/+1") are not produced by this binder at all.</para>
    /// </summary>
    /// <returns>One <see cref="ManaCost"/> per mana ability the oracle text
    /// implies (an any-colour clause expands to five single-colour costs; a modal
    /// "Add {R} or {W}" to one per option). Empty when the text has no
    /// {T}-cost mana clause.</returns>
    public static IReadOnlyList<ManaCost> ParseTapManaCosts(string? oracleText)
    {
        var result = new List<ManaCost>();
        if (string.IsNullOrWhiteSpace(oracleText)) return result;

        // Only the card's own abilities are re-homed (Agatha's Soul Cauldron),
        // not one it gives to something else (Joraga Treespeaker's LEVEL 5+
        // "Elves you control have …").
        oracleText = StripQuotedGrants(oracleText);

        // #3949 — a line whose cost is mana and {T} is never a free ability.
        oracleText = ManaAndTapManaRegex.Replace(oracleText, string.Empty);

        // Any-colour mana sources (Mox Opal, City of Brass, command tower).
        if (TapForAnyColorRegex.IsMatch(oracleText))
        {
            foreach (var color in new[] { "W", "U", "B", "R", "G" })
                result.Add(ManaCost.Parse(color));
            return result;
        }

        // Dual / triple colour modal — one ManaCost per option.
        foreach (Match m in TapForModalManaRegex.Matches(oracleText))
        {
            for (var i = 1; i <= 3; i++)
            {
                if (!m.Groups[i].Success) continue;
                var raw = m.Groups[i].Value.Replace("{", "").Replace("}", "");
                result.Add(ManaCost.Parse(raw));
            }
            return result; // matched a modal — don't double-add via the non-modal regex
        }

        foreach (Match m in TapForManaRegex.Matches(oracleText))
        {
            var symbols = m.Groups[1].Value;
            var stripped = symbols.Replace("{", "").Replace("}", "").Replace(" ", "");
            if (string.IsNullOrEmpty(stripped)) continue;
            result.Add(ManaCost.Parse(stripped));
        }

        return result;
    }

    /// <summary>
    /// CR 711.2 — what a leveler prints under its "LEVEL 1-4" and "LEVEL 5+"
    /// headings is the creature's only while its level counters are in that
    /// band, so it is not an ability the card has as printed: its factory gives
    /// each band's abilities while the band holds (Joraga Treespeaker's
    /// "{T}: Add {G}{G}" is no mana ability at level 0).
    /// </summary>
    // CR 605.1a. A face can claim the entire paragraph only if it is the
    // unrestricted tap-mana form. The general parser also finds embedded clauses.
    internal static IReadOnlyList<ManaCost> ReadUnrestrictedTapManaLine(string line)
    {
        if (!line.EndsWith('.')) return [];
        var text = line[..^1].TrimEnd();
        foreach (var pattern in new[] { TapForAnyColorRegex, TapForModalManaRegex, TapForManaRegex })
            if (pattern.Match(text) is { Success: true, Index: 0 } match && match.Length == text.Length)
                return ParseTapManaCosts(text);
        return [];
    }

    internal static string StripLevelBands(string text) => LevelBands.Replace(text, string.Empty);

    private static readonly Regex LevelBands = new(
        @"^LEVEL \d+(?:-\d+|\+)[ 	]*$[\s\S]*", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static bool TryBindBasicLand(ICard card, Player controller)
    {
        if (!card.HasSupertype(CardSupertype.Basic)) return false;

        foreach (var (subtype, color) in BasicLandColors)
        {
            if (CurrentTypes.HasSubtype(card, subtype))
            {
                card.AddAbility(new ManaAbility(card, controller, ManaCost.Parse(color)));
                return true;
            }
        }
        return false;
    }

    private static void TryBindFromOracle(ICard card, CardEntity entity, Player controller)
    {
        if (string.IsNullOrWhiteSpace(entity.OracleText)) return;
        var text = StripLevelBands(StripQuotedGrants(entity.OracleText));

        if (card is Card concrete && text.Contains(Keywords.SpeedRules.MaxSpeedPrefix, StringComparison.Ordinal))
        {
            var ordinary = new List<string>();
            foreach (var line in text.Split('\n'))
            {
                if (!line.StartsWith(Keywords.SpeedRules.MaxSpeedPrefix, StringComparison.Ordinal))
                {
                    ordinary.Add(line);
                    continue;
                }

                foreach (var output in ReadUnrestrictedTapManaLine(line[Keywords.SpeedRules.MaxSpeedPrefix.Length..].Trim()))
                {
                    var ability = new ManaAbility(card, controller, output);
                    concrete.AddAbility(Keywords.SpeedRules.Grant(ability, line));
                }
            }
            text = string.Join('\n', ordinary);
        }

        text = BindRestrictedManaLines(card, text, controller);
        if (string.IsNullOrWhiteSpace(text)) return;
        BindManaText(card, text, controller);
    }

    /// <summary>
    /// #4259 — every mana line with a "Spend this mana only …" sentence (CR
    /// 106.4, 106.6), whatever its mana part: the line is bound on its own by the
    /// same binders as any mana line, and each mana ability it adds carries the
    /// sentence's restriction (<see cref="Mana.PrintedSpendRestriction"/>), and the
    /// "that spell can't be countered" rider where printed (CR 701.5b). A line whose
    /// wording is not read makes mana that pays for nothing, never unrestricted
    /// mana. A line whose mana part needs the rest of the text (Sunken Citadel's
    /// "two mana of the chosen color") is left in it; its binder reads the same
    /// restriction. Returns the text without the lines bound here.
    /// </summary>
    private static string BindRestrictedManaLines(ICard card, string text, Player controller)
    {
        if (!Mana.PrintedSpendRestriction.IsRestricted(text)) return text;
        var kept = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (!Mana.PrintedSpendRestriction.IsRestricted(line)) { kept.Add(line); continue; }
            var before = card.Abilities.OfType<ManaAbility>().ToList();
            BindManaText(card, Mana.PrintedSpendRestriction.WithoutSentence(line), controller);
            var added = card.Abilities.OfType<ManaAbility>()
                .Where(a => !before.Any(b => ReferenceEquals(a, b))).ToList();
            if (added.Count == 0) { kept.Add(line); continue; }
            var printed = Mana.PrintedSpendRestriction.Parse(line, card);
            var restriction = printed?.Restriction ?? Mana.PrintedSpendRestriction.Unsupported(line);
            foreach (var ability in added)
            {
                ability.RestrictSpending(restriction);
                if (printed?.Rider is { } rider) ability.Rider = rider;
            }
        }
        return string.Join('\n', kept);
    }

    /// <summary>The mana lines of <paramref name="text"/>, bound by the regexes
    /// below (one line or the whole text).</summary>
    private static void BindManaText(ICard card, string text, Player controller)
    {
        // #3949 — "{R/G}, {T}: Add {R}{R}, {R}{G}, or {G}{G}." and the like:
        // one ability per option, each costing the line's mana. Then the line
        // is removed, so no regex below binds part of it free.
        BindManaAndTapAbilities(card, text, controller);
        text = ManaAndTapManaRegex.Replace(text, string.Empty);

        // Horizon Canopy painless-dual cycle: "{T}, Pay 1 life: Add {A} or {B}."
        // Checked before the bare-{T} regexes because the pay-life prefix is a
        // distinct (richer) activation cost — NOT a bare {T} mana ability, so it
        // is intentionally out of scope for ParseTapManaCosts (which only knows
        // the source-agnostic {T}-cost mana clauses). Each colour binds as its
        // own pay-life ManaAbility (CR 119.4 life-floor gate). Only Land cards
        // carry this shape, so it's a no-op on non-lands.
        if (BuiltCard.AsLand(card) is Permanent payLifeLand)
        {
            // Grove of the Burnwillows — "{T}: Add {R} or {G}. Each opponent
            // gains 1 life." The two coloured modes carry an "each opponent
            // gains 1 life" rider (CR 119.3); the printed line is also a bare-{T}
            // modal, so TapForModalManaRegex would otherwise bind {R}/{G} WITHOUT
            // the rider (the deferral). Bind the riderful coloured modes here,
            // then strip the clause so the remaining "{T}: Add {C}." mode binds
            // normally below. Mana abilities have no ResolutionContext (CR 605.3),
            // so the opponent set is read off the ambient GamePlayersRegistry at
            // activation (CR 102.4 — controller excluded). Lands are never routed
            // through their [CardName] factory, so this binder is the only prod
            // path for the rider (v1-deferrals #3b residual b).
            if (CounterReplacesTapOutput.Match(text) is { Success: true } replacement)
            {
                var name = replacement.Groups[2].Value;
                var kind = new Counters.CounterType(char.ToUpperInvariant(name[0]) + name[1..]);
                BindCounterOutput(payLifeLand, controller, ManaCost.Parse(replacement.Groups[1].Value), kind);
                text = text.Replace(replacement.Value, string.Empty, StringComparison.Ordinal);
            }
            var grove = EachOpponentGainsLifeDualManaRegex.Match(text);
            if (grove.Success)
            {
                var colorA = grove.Groups[1].Value.Replace("{", "").Replace("}", "");
                var colorB = grove.Groups[2].Value.Replace("{", "").Replace("}", "");
                AttachOpponentGainColoredMana(payLifeLand, controller, colorA);
                AttachOpponentGainColoredMana(payLifeLand, controller, colorB);
                // Drop the modal clause so the residual "{T}: Add {C}." mode is
                // bound (once) by the bare-{T} fallback at the end of this method
                // (which reads the local `text`, not entity.OracleText).
                text = EachOpponentGainsLifeDualManaRegex.Replace(text, string.Empty);
            }

            // Reflecting Pool — six dynamic-output mana abilities (WUBRG + {C}),
            // each gated on some OTHER land the controller controls being able
            // to produce that type (recomputed every legality check). Ports the
            // test-only ReflectingPoolFactory into the prod binder path.
            if (ReflectingPoolManaRegex.IsMatch(text))
            {
                BindReflectingPool(payLifeLand, controller);
                return;
            }

            // Boseiju, Who Shelters All — "{T}, Pay 2 life: Add {C}. If that
            // mana is spent on an instant or sorcery spell, that spell can't be
            // countered." A {C} mana ability with a lose-2-life additional cost
            // (CR 605.1a / 119.4) PLUS the pay-time uncounterable rider
            // (CR 701.5b / 106.4). Lands are never routed through their
            // [CardName] factory, so this binder is the only LIVE path — it must
            // wire the same ManaAbility.Rider
            // BoseijuWhoSheltersAllFactory does: the produced {C} slot fires the
            // reaction when ManaPaymentResolver consumes it, and if the object it
            // paid for is an instant/sorcery card, stamps PendingCastUncounterable
            // (which SpellCastFlow copies onto Spell.CannotBeCountered, then
            // clears). Strictly per-pip / per-spell, the same slot-provenance
            // seam as Arena of Glory's exert→haste rider.
            if (PayTwoLifeColorlessManaRegex.IsMatch(text))
            {
                var boseiju = new ManaAbility(
                    source: payLifeLand,
                    controller: controller,
                    manaGenerated: ManaCost.Parse("C"),
                    canActivateCheck: ManaRead.Cost(() =>
                    {
                        if (payLifeLand.IsTapped) return false;
                        var c = payLifeLand.Controller ?? controller;
                        return Majik.Core.Rules.LifePayment.CanPay(c, 2);
                    }),
                    additionalCostPayer: ManaAbilityCosts.PayLife(2));
                boseiju.Rider = new Mana.ManaRider(
                    "if that mana is spent on an instant or sorcery spell, that spell can't be countered",
                    MarkUncounterableIfInstantOrSorcery,
                    static spell => CurrentTypes.HasType(spell, Majik.Core.Cards.Types.CardType.Instant)
                        || CurrentTypes.HasType(spell, Majik.Core.Cards.Types.CardType.Sorcery));
                payLifeLand.AddAbility(boseiju);
                return;
            }

            // Sunken Citadel / Temple of the Dragon Queen — "{T}: Add one mana
            // of the chosen color" (+ Sunken Citadel's restricted double-mana
            // ability). The chosen colour is decided "as it enters" (CR 614.12)
            // by the ETB ChooseColorReplacement and read by a dynamic-output
            // ManaAbility, so exactly the single chosen colour is producible.
            // The double-mana clause additionally stamps a land-ability-only
            // SpendRestriction (CR 106.4).
            if (ChosenColorOneManaRegex.IsMatch(text))
            {
                BindChosenColorLand(payLifeLand, text, controller);
                return;
            }

            var payLife = PayLifeDualManaRegex.Match(text);
            if (payLife.Success)
            {
                var colorA = payLife.Groups[1].Value.Replace("{", "").Replace("}", "");
                var colorB = payLife.Groups[2].Value.Replace("{", "").Replace("}", "");
                HorizonLandBinder.AttachPayLifeMana(payLifeLand, controller, colorA);
                HorizonLandBinder.AttachPayLifeMana(payLifeLand, controller, colorB);
                return;
            }

            // Mana Confluence: "{T}, Pay 1 life: Add one mana of any color."
            // Five pay-life ManaAbility options (one per WUBRG). The life-floor
            // gate is the precise CR 119.4 reading (>= 1 — payable at exactly
            // 1 life), distinct from HorizonLandBinder's stricter > 1 gate, so
            // it is built inline here rather than reusing AttachPayLifeMana.
            if (PayLifeAnyColorRegex.Match(text) is { Success: true } anyColor)
            {
                foreach (var color in new[] { "W", "U", "B", "R", "G" })
                {
                    var mana = ManaCost.Parse(color);
                    payLifeLand.AddAbility(new ManaAbility(
                        source: payLifeLand,
                        controller: controller,
                        manaGenerated: mana,
                        canActivateCheck: anyColor.Groups["type"].Success
                            ? ManaRead.Battlefield(payLifeLand, cards => cards.Any(c => CurrentTypes.HasType(c, CardType.Artifact)))
                            : ManaRead.Cost(() => !payLifeLand.IsTapped),
                        additionalCostPayer: ManaAbilityCosts.PayLife(1)));
                }
                text = text.Replace(anyColor.Value, string.Empty, StringComparison.Ordinal);
            }

            // Gemstone Mine: "{T}, Remove a mining counter from this land: Add
            // one mana of any color. If there are no mining counters on this
            // land, sacrifice it." Five counter-cost ManaAbility options + the
            // "enters with three mining counters" ETB trigger.
            if (GemstoneMineCounterManaRegex.IsMatch(text))
            {
                BindGemstoneMine(payLifeLand, text, controller);
                return;
            }
        }

        // CR 903.4, 106.5 — "{T}: Add one mana of any color in your commander's
        // color identity." is bound for every card that prints it by the one
        // mechanism for the clause, then removed so nothing below reads it.
        if (card is Permanent identityMana && CommanderIdentityManaRegex.IsMatch(text))
        {
            CommanderIdentityMana.AddTo(identityMana, controller);
            text = CommanderIdentityManaRegex.Replace(text, string.Empty);
        }

        // Single source of truth for the bare-{T} mana clauses: ParseTapManaCosts
        // applies the same regexes and produces one ManaCost per ManaAbility.
        // Bind each homed to this card. (Bot's source-picker scans abilities and
        // picks the first that produces the needed colour.)
        foreach (var cost in ParseTapManaCosts(text))
        {
            // "Activate only if you control a Swamp or a Forest." (the Verges,
            // Nimbus Maze; CR 602.5b): the mana ability of that line is
            // activatable only while its controller controls a permanent of
            // one of the named types.
            var condition = ControlledTypeConditionFor(text, cost);
            card.AddAbility(condition is null
                ? new ManaAbility(card, controller, cost)
                : new ManaAbility(card, controller, cost,
                    ManaRead.ControlsSubtype((Permanent)card, condition)));
        }
    }

    // "{T}: Add {B}. Activate only if you control a Swamp or a Forest." — the
    // mana a line adds and the (one or two) types it requires.
    private static readonly Regex ControlledTypeManaCondition = new(
        @"\{T\}\s*:\s*Add\s+((?:\{[WUBRGC]\})+)\.\s*Activate only if you control an? (\w+)(?: or an? (\w+))?\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The activation condition printed on the mana line of
    /// <paramref name="text"/> that adds <paramref name="cost"/>, as a check of
    /// the controller's battlefield; null when that line has none.
    /// </summary>
    internal static CardSubtype[]? ControlledTypeConditionFor(string text, ManaCost cost)
    {
        foreach (Match m in ControlledTypeManaCondition.Matches(text))
        {
            var adds = ManaCost.Parse(m.Groups[1].Value.Replace("{", "").Replace("}", ""));
            if (!adds.Equals(cost)) continue;
            var types = new[] { m.Groups[2], m.Groups[3] }
                .Where(g => g.Success)
                .Select(g => Enum.TryParse<CardSubtype>(g.Value, ignoreCase: true, out var t) ? t : (CardSubtype?)null)
                .ToList();
            if (types.Any(t => t is null)) continue; // a type the engine does not know: leave the line as printed-only
            return types.Select(t => t!.Value).ToArray();
        }
        return null;
    }

    /// <summary>
    /// #3949 — the mana abilities of <paramref name="text"/>'s lines whose cost
    /// is mana and {T} (CR 605.1): one per option ("{R}{R}, {R}{G}, or {G}{G}";
    /// "one mana of any color" is five), each declaring the line's mana cost
    /// (<see cref="ManaAbilityCosts.PayMana"/>) so the payment charges it. A
    /// line whose output is not a plain list of options ("{B} for each Swamp")
    /// is left unbound here.
    /// </summary>
    internal static void BindManaAndTapAbilities(ICard card, string text, Player controller)
    {
        if (card is not Permanent permanent) return;
        foreach (Match m in ManaAndTapManaRegex.Matches(text))
        {
            if (ManaAndTapOutputs(m.Groups["out"].Value) is not { } outputs) continue;
            var cost = ManaCost.Parse(m.Groups["cost"].Value);
            foreach (var produced in outputs)
            {
                card.AddAbility(new ManaAbility(
                    source: permanent,
                    controller: controller,
                    manaGenerated: produced,
                    canActivateCheck: ManaRead.Cost(() => !permanent.IsTapped),
                    additionalCostPayer: ManaAbilityCosts.PayMana(cost)));
            }
        }
    }

    /// <summary>The options of a mana-and-{T} line's output, or null when it is
    /// not a plain list of them.</summary>
    internal static IReadOnlyList<ManaCost>? ManaAndTapOutputs(string output)
    {
        output = output.Trim();
        if (Regex.IsMatch(output, @"^one\s+mana\s+of\s+any\s+color$", RegexOptions.IgnoreCase))
            return new[] { "W", "U", "B", "R", "G" }.Select(ManaCost.Parse).ToList();
        // "six {G}" (Castle Garenbrig, #4259): N mana of one kind (CR 106.1).
        if (Regex.Match(output, @"^(?<n>[a-z]+)\s+\{(?<pip>[WUBRGC])\}$", RegexOptions.IgnoreCase) is { Success: true } counted)
        {
            var n = WordToInt(counted.Groups["n"].Value);
            if (n <= 0) return null;
            return new[] { ManaCost.Parse(string.Concat(Enumerable.Repeat(counted.Groups["pip"].Value.ToUpperInvariant(), n))) };
        }
        var parts = Regex.Split(output, @"\s*,\s*or\s+|\s*,\s*|\s+or\s+", RegexOptions.IgnoreCase);
        if (parts.Length == 0 || !parts.All(p => ManaOptionRegex.IsMatch(p))) return null;
        return parts.Select(p => ManaCost.Parse(p)).ToList();
    }

    /// <summary>The lines of <paramref name="oracleText"/> whose cost is mana
    /// and {T} and that add mana: (cost, output text). For the inventory.</summary>
    internal static IEnumerable<(string Cost, string Output)> ManaAndTapLines(string? oracleText) =>
        string.IsNullOrEmpty(oracleText) ? Enumerable.Empty<(string, string)>()
            : ManaAndTapManaRegex.Matches(oracleText).Select(m => (m.Groups["cost"].Value, m.Groups["out"].Value));

    /// <summary>
    /// Attach a Grove-of-the-Burnwillows coloured mode:
    /// <c>{T}: Add &lt;color&gt;. Each opponent gains 1 life.</c>
    ///
    /// <para>Built on the existing additional-cost overload of
    /// <see cref="ManaAbility"/>: tapping pays {T} (CR 605.1a); the
    /// <c>additionalCostPayer</c> then walks the opponents of
    /// <paramref name="controller"/> — read from the live
    /// <see cref="Majik.Core.Game.GamePlayersRegistry"/> AT ACTIVATION (mana
    /// abilities resolve immediately with no ResolutionContext, CR 605.3) — and
    /// grants each 1 life (CR 119.3). CR 102.4 — the controller is never its own
    /// opponent; <see cref="Majik.Core.Game.GamePlayersRegistry.OpponentsOf"/>
    /// already excludes it. No life-floor gate — granting opponents life is never
    /// a "pay" cost. When no live game scope is installed (shape-only paths) the
    /// opponent set is empty, so the rider is a safe no-op while the mana + tap
    /// still fire.</para>
    /// </summary>
    private static void AttachOpponentGainColoredMana(Permanent land, Player controller, string color)
    {
        const int lifeGainPerOpponent = 1;
        land.AddAbility(new ManaAbility(
            source: land,
            controller: controller,
            manaGenerated: ManaCost.Parse(color),
            canActivateCheck: ManaRead.Cost(() => !land.IsTapped),
            additionalCostPayer: ManaAbilityCosts.WithEffect("Each opponent gains 1 life", activator =>
            {
                // CR 102.4 — "each opponent" of the ability's controller, read
                // from the live player set at activation. The controller passed
                // to the payer (`activator`) IS the ability's controller.
                using var change = Fx.ChangeTogether(activator);
                foreach (var opp in Majik.Core.Game.GamePlayersRegistry.OpponentsOf(activator))
                {
                    Fx.GainLife(opp, lifeGainPerOpponent);
                }
            })));
    }

    /// <summary>
    /// Wire Gemstone Mine's counter-cost any-colour mana abilities plus its
    /// "enters with three mining counters" ETB trigger.
    ///
    /// <para>Mana: five <see cref="ManaAbility"/> options (one per WUBRG). Each
    /// is gated on the land being untapped, on the battlefield, and carrying at
    /// least one <see cref="Majik.Core.Counters.CounterType.Mining"/> counter
    /// (the remove-a-mining-counter cost must be payable — CR 119.4). The
    /// additional-cost payer removes one mining counter and, when none remain,
    /// sacrifices the land to its owner's graveyard (CR 701.16) — both happen
    /// atomically in the mana ability's activation (CR 605.1, no stack). This
    /// mirrors <c>GemstoneMineFactory</c>'s shape exactly (the factory is
    /// test-only; lands bind through this binder in prod).</para>
    ///
    /// <para>ETB: a self-<see cref="TriggeredAbility"/> over
    /// <see cref="Triggers.OnEnterBattlefieldSelf"/> that adds N mining
    /// counters. A true CR 614.1d "enters with N counters" replacement only
    /// models +1/+1 counters today, so non-+1/+1 counter loads use the
    /// trigger-shape (same posture as Blast Zone / Aether Hub).</para>
    /// </summary>
    private static void BindGemstoneMine(Permanent land, string text, Player controller)
    {
        // ETB: "This land enters with three mining counters on it."
        var etbMatch = EntersWithMiningCountersRegex.Match(text);
        if (etbMatch.Success)
        {
            var n = WordToInt(etbMatch.Groups["n"].Value);
            if (n > 0)
            {
                var etbEffect = new Effect(
                    $"{land.Name}: enters with {n} mining counters",
                    () =>
                    {
                        if (land.Zone != Majik.Core.Zones.ZoneType.Battlefield) return;
                        CountersService.Add(land, Majik.Core.Counters.CounterType.Mining, n);
                    });

                land.AddAbility(new TriggeredAbility(
                    source: land,
                    controller: controller,
                    condition: Triggers.OnEnterBattlefieldSelf(land),
                    effects: new IEffect[] { etbEffect },
                    activeZones: new[] { Majik.Core.Zones.ZoneType.Battlefield }));
            }
        }

        // {T}, Remove a mining counter from this land: Add one mana of any
        // color. If there are no mining counters on this land, sacrifice it.
        foreach (var color in new[] { "W", "U", "B", "R", "G" })
        {
            land.AddAbility(new ManaAbility(
                source: land,
                controller: controller,
                manaGenerated: ManaCost.Parse(color),
                canActivateCheck: ManaRead.Cost(() =>
                    !land.IsTapped
                    && land.Zone == Majik.Core.Zones.ZoneType.Battlefield
                    && land.Counters.Count(Majik.Core.Counters.CounterType.Mining) >= 1),
                additionalCostPayer: ManaAbilityCosts.RemovesCounter(Majik.Core.Counters.CounterType.Mining, "Removes a mining counter", _ => RemoveMiningCounterAndMaybeSacrifice(land, controller), sacrificesWhenEmpty: true)));
        }
    }

    /// <summary>
    /// Pay Gemstone Mine's "Remove a mining counter from this land" activation
    /// cost, then enforce "If there are no mining counters on this land,
    /// sacrifice it" (CR 701.16). Uses the inline self-sacrifice move
    /// (controller's battlefield → owner's graveyard) — the same posture every
    /// other binder/factory self-sacrifice takes, since the generic sacrifice
    /// path is a no-op stub.
    /// </summary>
    private static void RemoveMiningCounterAndMaybeSacrifice(Permanent land, Player controller)
    {
        CountersService.Remove(land, Majik.Core.Counters.CounterType.Mining, 1);

        if (land.Counters.Count(Majik.Core.Counters.CounterType.Mining) > 0) return;
        ManaAbilityCosts.SacrificeSource(land);
    }

    /// <summary>
    /// Wire Reflecting Pool's six dynamic-output mana abilities (CR 605.1a).
    /// One per W/U/B/R/G/{C}, each legal ONLY while some OTHER land the
    /// controller currently controls could produce that type — recomputed at
    /// every legality check, so it tracks control changes / lands entering and
    /// leaving. Ports <c>ReflectingPoolFactory.Create</c> into the prod binder
    /// path (lands are never routed through their [CardName] factory).
    /// </summary>
    private static void BindReflectingPool(Permanent land, Player controller)
    {
        foreach (var type in ReflectingPoolManaTypes)
        {
            var thisType = type; // capture per iteration
            land.AddAbility(new ManaAbility(
                source: land,
                controller: controller,
                manaGenerated: ManaCost.Parse(thisType),
                canActivateCheck: () => !land.IsTapped
                                        && land.Zone == Majik.Core.Zones.ZoneType.Battlefield
                                        && ControllerCanProduce(land, thisType)));
        }
    }

    /// <summary>
    /// True when some land the <paramref name="pool"/>'s current controller
    /// controls — other than <paramref name="pool"/> itself (and any other
    /// Reflecting Pool, to break the circular self-reference) — has a mana
    /// ability that produces <paramref name="typeSymbol"/> (one of W/U/B/R/G/C).
    /// This is the "any type that a land you control could produce" gate
    /// (CR 605.1a). Mirrors <c>ReflectingPoolFactory.ControllerCanProduce</c>.
    /// </summary>
    private static bool ControllerCanProduce(Permanent pool, string typeSymbol)
    {
        var target = ManaCost.Parse(typeSymbol).ToString();
        var c = pool.Controller;
        if (c == null) return false;

        foreach (var card in c.Zones.Battlefield.GetCards())
        {
            if (ReferenceEquals(card, pool)
                || card is not Permanent otherLand
                || !CurrentTypes.HasType(otherLand, CardType.Land)
                || otherLand.Name == ReflectingPoolName)
            {
                continue;
            }

            var produces = otherLand.Abilities
                .OfType<ManaAbility>()
                .Any(ma => ma.ManaGenerated.ToString() == target);
            if (produces) return true;
        }
        return false;
    }

    private const string ReflectingPoolName = "Reflecting Pool";

    /// <summary>
    /// Wire the "{T}: Add one mana of the chosen color" cycle (Sunken Citadel /
    /// Temple of the Dragon Queen — CR 614.12). Creates one shared
    /// <see cref="ColorChoice"/> on the card (<see cref="ColorChoice.Of"/>)
    /// and a single dynamic-output
    /// <see cref="ManaAbility"/> whose generator reads it, so exactly the SINGLE
    /// chosen colour is producible — the printed restriction, not the old
    /// over-permissive five-WUBRG binding. The colour is decided "as it enters"
    /// by the ETB <see cref="Majik.Core.Effects.ChooseColorReplacement"/>
    /// (registered via <see cref="ChooseColorLandBinder"/>), which prompts the
    /// controller's agent and stamps the pick onto the holder. When the oracle
    /// also carries Sunken Citadel's "{T}: Add two mana of the chosen color.
    /// Spend this mana only to activate abilities of land sources." clause, a
    /// second dynamic double-pip ability is added, reading the same holder and
    /// stamped with a land-ability-only
    /// <see cref="Majik.Core.Mana.SpendRestriction"/> (CR 106.4).
    /// </summary>
    private static void BindChosenColorLand(Permanent land, string text, Player controller)
    {
        // CR 614.12 — a deterministic default (White) so a no-agent activation
        // produces exactly ONE colour; the ETB ChooseColorReplacement
        // (registered in ScryfallCardFactory) writes the agent's real pick as
        // the land enters, and these dynamic abilities then produce it.
        var choice = ColorChoice.Declare(land, ManaColor.White);

        // "{T}: Add one mana of the chosen color." — a single dynamic-output
        // ManaAbility reading the holder (CR 605.1a). The printed seed (the
        // current chosen colour's pip) lets pre-activation inspectors — the
        // bot's mana picker, UI mana-source hints — see a real colour instead
        // of Zero.
        land.AddAbility(new ManaAbility(
            source: land,
            controller: controller,
            manaGenerator: ManaRead.FixedChoice(choice.SinglePip),
            canActivateCheck: ManaRead.Cost(() => !land.IsTapped),
            printedManaGenerated: choice.SinglePip(),
            spendRestriction: null,
            // CR 614.12 — the colour is stamped onto the holder AFTER this
            // ability is bound (the ETB ChooseColorReplacement). A live preview
            // keeps ManaGenerated reading the CURRENT chosen colour so the bot's
            // mana picker / UI hints never see the stale bind-time default. The
            // generator is pure (just reads the holder), so previewing is safe.
            livePreview: () => choice.SinglePip()));

        if (ChosenColorTwoManaLandAbilityRegex.Match(text) is { Success: true } twoMana)
        {
            // #4259 — the line's printed restriction, read like every other
            // restricted mana line's (CR 106.4): land sources' abilities only.
            var landAbilitiesOnly = Mana.PrintedSpendRestriction.Parse(twoMana.Value + ".", land)?.Restriction
                ?? Mana.PrintedSpendRestriction.Unsupported(twoMana.Value);
            // "{T}: Add two mana of the chosen color. Spend this mana only to
            // activate abilities of land sources." — one dynamic double-pip
            // ability, same holder, carrying the land-ability-only spend rider
            // (CR 106.4). The live preview keeps ManaGenerated reading the
            // current chosen colour so the resolver's spend-restriction gate
            // (ManaPaymentResolver.CountBlocked, which inspects ManaGenerated
            // BEFORE activation) withholds the RIGHT colour's restricted units.
            land.AddAbility(new ManaAbility(
                source: land,
                controller: controller,
                manaGenerator: ManaRead.FixedChoice(choice.DoublePip),
                canActivateCheck: ManaRead.Cost(() => !land.IsTapped),
                printedManaGenerated: choice.DoublePip(),
                spendRestriction: landAbilitiesOnly,
                livePreview: () => choice.DoublePip()));
        }
    }

    /// <summary>
    /// <paramref name="oracleText"/> without the text of the abilities the
    /// card gives to something else, so a mana clause is read only from the
    /// card's own abilities. The quotation marks are left, so no clause is
    /// spliced across a removal.
    /// </summary>
    private static string StripQuotedGrants(string oracleText)
    {
        // CR 714.2. A chapter's text takes effect when its trigger resolves.
        if (oracleText.Contains(" — ", StringComparison.Ordinal))
            oracleText = string.Join('\n', oracleText.Split('\n').Where(static line => !CardText.LineSplitter.IsChapter(line)));
        return !oracleText.Contains('"')
            ? oracleText
            : QuotedAbilityRegex.Replace(oracleText, quoted =>
                GivenToThisCardRegex.IsMatch(oracleText[..quoted.Index]) ? quoted.Value : "\"\"");
    }


    /// <summary>
    /// CR 701.5b — Boseiju, Who Shelters All's provenance reaction. When one of
    /// Boseiju's {C} units is spent on an instant or sorcery <i>spell</i>, stamp
    /// the pay-time uncounterable flag on the underlying card so
    /// <c>SpellCastFlow.StampSpellAndCardSentinels</c> marks the resulting spell
    /// <see cref="Majik.Core.Spells.ISpell.CannotBeCountered"/>. No-op for a
    /// creature/other spell or a non-spell (ability-cost) context
    /// (<paramref name="spentOn"/> is null or not an instant/sorcery card). Kept
    /// in lock-step with <c>BoseijuWhoSheltersAllFactory</c>'s identical reaction.
    /// </summary>
    private static void MarkUncounterableIfInstantOrSorcery(ICard? spentOn)
    {
        if (spentOn is not Card card) return;
        if (!CurrentTypes.HasType(card, CardType.Instant) && !CurrentTypes.HasType(card, CardType.Sorcery)) return;
        card.MarkPendingCastUncounterable();
    }
}
