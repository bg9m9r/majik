using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Abilities;

/// <summary>
/// Represents a mana ability that generates mana.
/// Mana abilities don't use the stack (Rule 605).
/// </summary>
public class ManaAbility : IManaAbility
{
    private readonly Func<bool>? _canActivateCheck;
    private readonly Func<ManaCost> _manaGenerator;
    private readonly Action<Player>? _additionalCostPayer;
    private readonly bool _tapsAsCost;

    internal bool RequiresAttachment { get; set; }

    public object Source { get; }

    private readonly Player _controller;

    /// <summary>
    /// CR 602.2, 605.3a — only the controller of an object can activate its
    /// ability, and that is whoever controls the permanent now: a mana ability
    /// of a permanent on the battlefield follows a control change (#4942).
    /// For any other source (a card in hand, a player's ability) it is the
    /// player the ability was built for.
    /// </summary>
    public Player Controller =>
        Source is Cards.Permanent { Zone: Zones.ZoneType.Battlefield, Controller: { } now } ? now : _controller;

    /// <summary>True when the amount is computed by a generator at activation
    /// (CR 605.1a "Add … for each …") rather than printed.</summary>
    public bool IsDynamic { get; }
    internal ManaRead<bool>? ConditionRead => _canActivateCheck?.Target as ManaRead<bool>;
    internal ManaRead<ManaCost>? OutputRead => _manaGenerator.Target as ManaRead<ManaCost>;
    internal bool HasOpaqueCondition => ConditionRead == null && !ManaRead.IsCost(_canActivateCheck);
    internal bool OpaqueConditionHolds() => _canActivateCheck?.Invoke() ?? true;
    internal bool HasOpaqueOutput => IsDynamic && OutputRead == null;
    internal bool ReadsPaymentState => HasOpaqueCondition || HasOpaqueOutput
        || ConditionRead is { From: not ManaReadFrom.FixedChoice } || OutputRead is { From: not ManaReadFrom.FixedChoice };

    // Backing field for the inspection seed. For DYNAMIC abilities whose
    // generator is side-effect-FREE (chosen-color lands reading a ColorChoice
    // holder), a live preview generator (_livePreview) recomputes the seed on
    // every read so it never goes stale when the underlying choice changes
    // (CR 614.12 — the colour can be stamped AFTER the ability is bound). For
    // fixed-mana abilities and dynamic ones given a printed seed, _livePreview
    // is null and this stored value is used. A dynamic generator with no seed
    // is its own preview (#4126), so a generator must be side-effect-free:
    // costs go in additionalCostPayer, choices are made before it runs.
    private ManaCost _manaGenerated = ManaCost.Zero;
    private readonly Func<ManaCost>? _livePreview = null;

    /// <summary>
    /// The mana this ability produces. After <see cref="Activate"/> this is the
    /// exact amount last produced. BEFORE activation it is the inspection seed:
    /// for fixed-mana abilities the printed amount; for a side-effect-free
    /// dynamic ability (a chosen-color land reading its <c>ColorChoice</c>) the
    /// LIVE preview, recomputed each read so a colour stamped after binding is
    /// reflected (CR 614.12); for any other dynamic ability without a printed
    /// seed, its generator (Cabal Coffers counts Swamps; the {2} is paid by its
    /// additional-cost payer, not here) (#4126).
    /// </summary>
    public ManaCost ManaGenerated
    {
        get => _livePreview is not null ? _livePreview() : _manaGenerated;
        private set => _manaGenerated = value;
    }

    /// <summary>
    /// CR 106.6 — the "Spend this mana only …" restriction of the mana this
    /// ability makes (Cavern of Souls, Eldrazi Temple, Mishra's Workshop);
    /// <c>null</c>: none. Each unit produced carries it
    /// (<see cref="ManaUnit.Restriction"/>), and it is asked when the unit is
    /// to be spent.
    /// </summary>
    public SpendRestriction? SpendRestriction { get; private set; }

    /// <summary>
    /// #4259 — stamp the printed "Spend this mana only …" restriction of the
    /// line this ability was bound from (CR 106.4, 106.6). Used by the text
    /// binder, which builds a restricted line's abilities with the same shapes
    /// as an unrestricted line's and then restricts their mana. Read at every
    /// activation, so the mana made from then on carries it.
    /// </summary>
    internal void RestrictSpending(SpendRestriction restriction) =>
        SpendRestriction = restriction ?? throw new ArgumentNullException(nameof(restriction));

    /// <inheritdoc/>
    public ManaAbilityCost? ExtraCost { get; init; }

    /// <inheritdoc/>
    public bool HasAdditionalCost => _additionalCostPayer is not null;

    /// <inheritdoc/>
    private readonly bool _sacrificesOrDiscards;

    public bool CostSacrificesOrDiscards
    {
        get => _sacrificesOrDiscards || ExtraCost?.Component is Costs.ISacrificeChoiceCost
            or Costs.IChooseCardToDiscardCost
            or Costs.IChooseCardsCost { ChoiceIntent: Cards.BotIntent.DiscardCost or Cards.BotIntent.GraveyardExileCost };
        init => _sacrificesOrDiscards = value;
    }

    /// <summary>
    /// CR 602.5b, 605.1a — set when the ability reads "Activate only once each
    /// turn": the name of its printed line, shared by the abilities one line is
    /// built as ("Add one mana of any color" is five). Counted on the object,
    /// as <see cref="ActivatedAbility.OnceEachTurn"/> is (CR 400.7).
    /// </summary>
    public string? OnceEachTurnLine { get; init; }

    /// <inheritdoc/>
    public bool IsUsedUpThisTurn =>
        OnceEachTurnLine is { } line && Source is Cards.Card card && card.TimesActivatedOnTurn(line, TurnNow) > 0;

    private int TurnNow => Controller.Game?.TurnNumber ?? 0;

    /// <summary>
    /// CR 605.3a / 701.21a — the cost that sacrifices a permanent the player
    /// chooses ("Sacrifice a creature: Add {B}"), when there is one. The
    /// priority loop asks which permanent before the ability is activated
    /// (<c>SacrificeCostPrompt</c>); null for a mana ability without such a
    /// cost or one that sacrifices only its source.
    /// </summary>
    public Majik.Core.Costs.ISacrificeChoiceCost? SacrificeChoiceCost { get; init; }

    /// <inheritdoc/>
    public bool CostSacrificesOnlyItsSource { get; init; }

    /// <summary>CR 707.2 — makes this ability again for a copy of its source:
    /// a mana ability's costs are closures over the source, so a copy cannot
    /// reuse them. An ability without it is not copied.</summary>
    public Func<Cards.Permanent, Player, ManaAbility>? RebuildFor { get; init; }

    /// <summary>
    /// CR 106.6 — what happens when a unit of this ability's mana is spent
    /// (Cavern of Souls: "that spell can't be countered"; Arena of Glory's
    /// exert: the creature spell gains haste); <c>null</c>: nothing. Each unit
    /// produced carries it (<see cref="ManaUnit.Rider"/>).
    /// <para>#4384 — a rider is to the spell's advantage: a payment prefers
    /// this ability's mana for a spell the rider applies to, when the ability
    /// costs nothing beyond tapping
    /// (<see cref="Majik.Core.Costs.ManaPaymentResolver"/>).</para>
    /// </summary>
    public ManaRider? Rider { get; set; }

    public ManaAbility(object source, Player controller, ManaCost manaGenerated, Func<bool>? canActivateCheck = null)
        : this(source, controller, manaGenerated, canActivateCheck, spendRestriction: null)
    {
    }

    /// <summary>
    /// Construct a mana ability whose generated mana carries a
    /// spend-restriction (Cavern of Souls, Eldrazi Temple, future
    /// Mishra's Workshop). <see cref="SpendRestriction"/> is stamped on
    /// every unit produced; the payment-gate enforcement is LIVE — the
    /// a restricted unit does not pay for a spell or ability its restriction
    /// does not name (CR 106.6; see property xmldoc).
    /// </summary>
    public ManaAbility(
        object source,
        Player controller,
        ManaCost manaGenerated,
        Func<bool>? canActivateCheck,
        SpendRestriction? spendRestriction)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        ManaGenerated = manaGenerated ?? throw new ArgumentNullException(nameof(manaGenerated));
        _canActivateCheck = canActivateCheck;
        _manaGenerator = () => manaGenerated;
        _tapsAsCost = true;
        SpendRestriction = spendRestriction;
    }

    /// <param name="printedManaGenerated">Optional inspection seed for
    /// <see cref="ManaGenerated"/> BEFORE the first <see cref="Activate"/>.
    /// Dynamic-generator abilities otherwise expose <see cref="ManaCost.Zero"/>
    /// until activated, which mis-informs pre-activation readers that inspect
    /// the produced colour (the bot's mana picker in
    /// <c>HeuristicBotAgent</c>, UI mana-source hints). When supplied — e.g. a
    /// Treasure's base "one mana of colour X" while a Goldspan-style modifier
    /// could later double the LIVE production — the printed amount is shown for
    /// inspection without evaluating the generator (which may have side effects,
    /// like Cabal Coffers paying {2}). The generator still computes the real
    /// amount on activation.</param>
    public ManaAbility(
        object source,
        Player controller,
        Func<ManaCost> manaGenerator,
        Func<bool>? canActivateCheck = null,
        ManaCost? printedManaGenerated = null)
        : this(source, controller, manaGenerator, canActivateCheck, printedManaGenerated, spendRestriction: null)
    {
    }

    /// <summary>
    /// Construct a DYNAMIC-output mana ability whose generated mana also
    /// carries a <see cref="SpendRestriction"/> — Sunken Citadel's
    /// "{T}: Add two mana of the chosen color. Spend this mana only to activate
    /// abilities of land sources." (the chosen colour is decided "as it enters"
    /// per CR 614.12, so the produced colour is dynamic, read from a
    /// <see cref="Majik.Core.CardData.ColorChoice"/> holder at activation).
    /// Composes the dynamic <paramref name="manaGenerator"/> with the
    /// <paramref name="spendRestriction"/> the resolver stamps onto every
    /// produced unit (CR 106.4).
    /// </summary>
    /// <param name="livePreview">Optional side-effect-FREE preview generator for
    /// the inspection seed (CR 614.12). When supplied — chosen-color lands pass
    /// their pure <c>() =&gt; choice.DoublePip()</c> — <see cref="ManaGenerated"/>
    /// recomputes it on every read, so a colour stamped onto the
    /// <c>ColorChoice</c> AFTER this ability was bound is reflected immediately
    /// (the static <paramref name="printedManaGenerated"/> seed would otherwise
    /// stay at the bind-time default and mis-report the produced colour to the
    /// resolver's spend-restriction gate and the bot's mana picker). Pass ONLY a
    /// pure generator here — it is evaluated on inspection. When null and no
    /// seed is printed, <paramref name="manaGenerator"/> is the preview (#4126).</param>
    public ManaAbility(
        object source,
        Player controller,
        Func<ManaCost> manaGenerator,
        Func<bool>? canActivateCheck,
        ManaCost? printedManaGenerated,
        SpendRestriction? spendRestriction,
        Func<ManaCost>? livePreview = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _manaGenerator = manaGenerator ?? throw new ArgumentNullException(nameof(manaGenerator));
        _canActivateCheck = canActivateCheck;
        // #4126 — with no printed seed, the generator is the preview: what
        // the ability would make now (a count of Swamps, devotion, Tron).
        _livePreview = livePreview ?? (printedManaGenerated is null ? manaGenerator : null);
        IsDynamic = true;
        ManaGenerated = printedManaGenerated ?? ManaCost.Zero;
        _tapsAsCost = true;
        SpendRestriction = spendRestriction;
    }

    /// <summary>
    /// Construct a DYNAMIC-mana ability ("{N},{T}: Add … for each …") whose
    /// activation also pays an additional cost via
    /// <paramref name="additionalCostPayer"/> — Cabal Coffers'
    /// "{2},{T}: Add {B} for each Swamp you control" (deferral #2). Composes
    /// the additional-cost payer with the <paramref name="manaGenerator"/>
    /// <c>Func&lt;ManaCost&gt;</c> so the {N} mana payment is declared cleanly
    /// instead of being inlined inside the generator lambda.
    ///
    /// <para>Order in <see cref="Activate"/>: evaluate the generator
    /// (counts the dynamic quantity, e.g. Swamps), tap the source ({T}), then
    /// run <paramref name="additionalCostPayer"/> (pay the {N}). The {N}
    /// payment and the mana production are part of the same atomic activation
    /// cost (CR 602.2a / 605.1) — the observable post-activation state is the
    /// same regardless of intra-step ordering. <paramref name="canActivateCheck"/>
    /// gates legality (untapped AND can afford {N}) so the generator is only
    /// ever reached when the full cost is payable (CR 119.4).</para>
    /// </summary>
    public ManaAbility(
        object source,
        Player controller,
        Func<ManaCost> manaGenerator,
        Func<bool> canActivateCheck,
        Action<Player> additionalCostPayer,
        ManaCost? printedManaGenerated = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _manaGenerator = manaGenerator ?? throw new ArgumentNullException(nameof(manaGenerator));
        _canActivateCheck = canActivateCheck ?? throw new ArgumentNullException(nameof(canActivateCheck));
        _additionalCostPayer = additionalCostPayer ?? throw new ArgumentNullException(nameof(additionalCostPayer));
        ExtraCost = ManaAbilityCosts.DeclaredFor(additionalCostPayer);
        // Inspection seed (printed amount) when provided; else (#4126) the
        // generator is the preview. It only counts: the {N} is paid by
        // additionalCostPayer, never by the generator.
        _livePreview = printedManaGenerated is null ? manaGenerator : null;
        IsDynamic = true;
        ManaGenerated = printedManaGenerated ?? ManaCost.Zero;
        _tapsAsCost = true;
    }

    /// <summary>
    /// Construct a mana ability whose activation also pays an additional
    /// non-mana cost beyond {T} — Horizon Canopy cycle "Pay 1 life",
    /// painlands' "deals N damage to you", etc. The
    /// <paramref name="additionalCostPayer"/> runs after tapping and before
    /// returning the generated mana; the <paramref name="canActivateCheck"/>
    /// gates legality (e.g. life total &gt; 1 for Pay 1 life — CR 119.4).
    ///
    /// CR 605.1 — the ability is still a mana ability (doesn't use the
    /// stack); the extra cost is part of the activation cost, not a
    /// resolution effect. The activator/bot treats it like any other mana
    /// ability — the side-effect happens transparently.
    /// </summary>
    public ManaAbility(
        object source,
        Player controller,
        ManaCost manaGenerated,
        Func<bool> canActivateCheck,
        Action<Player> additionalCostPayer)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        ManaGenerated = manaGenerated ?? throw new ArgumentNullException(nameof(manaGenerated));
        _canActivateCheck = canActivateCheck ?? throw new ArgumentNullException(nameof(canActivateCheck));
        _additionalCostPayer = additionalCostPayer ?? throw new ArgumentNullException(nameof(additionalCostPayer));
        ExtraCost = ManaAbilityCosts.DeclaredFor(additionalCostPayer);
        _manaGenerator = () => manaGenerated;
        _tapsAsCost = true;
    }

    /// <summary>
    /// Construct a mana ability whose activation cost does NOT include
    /// {T}. Wall of Roots' "Put a -0/-1 counter on this: Add {G}" is the
    /// canonical shape — the activation cost is the additional non-mana
    /// cost payer alone; the permanent stays untapped. Distinct from the
    /// standard "{T}, &lt;extra cost&gt;: Add …" overload which always taps
    /// the source.
    ///
    /// <para>Caller MUST supply both <paramref name="canActivateCheck"/>
    /// (the legality gate — typically a per-turn lock and/or a resource
    /// check) and <paramref name="additionalCostPayer"/> (the side-effect
    /// that actually pays the printed cost — e.g. place a -0/-1 counter on
    /// self).</para>
    ///
    /// CR 605.1 — the ability is still a mana ability (doesn't use the
    /// stack); the activation cost is paid up front and the generated
    /// mana is returned in the same atomic step.
    /// </summary>
    public ManaAbility(
        object source,
        Player controller,
        ManaCost manaGenerated,
        Func<bool> canActivateCheck,
        Action<Player> additionalCostPayer,
        bool tapsAsCost)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        ManaGenerated = manaGenerated ?? throw new ArgumentNullException(nameof(manaGenerated));
        _canActivateCheck = canActivateCheck ?? throw new ArgumentNullException(nameof(canActivateCheck));
        _additionalCostPayer = additionalCostPayer ?? throw new ArgumentNullException(nameof(additionalCostPayer));
        ExtraCost = ManaAbilityCosts.DeclaredFor(additionalCostPayer);
        _manaGenerator = () => manaGenerated;
        _tapsAsCost = tapsAsCost;
    }

    /// <summary>Whether the activation cost includes {T}.</summary>
    public bool TapsAsCost => _tapsAsCost;

    public bool CanActivate()
    {
        // CR 302.6 / 605.3a — central summoning-sickness gate. When the
        // activation cost includes {T} (the standard mana-ability shape;
        // _tapsAsCost == true) and the source is a summoning-sick creature
        // without haste, the ability can't be activated. Mana abilities are
        // NOT exempt (CR 605.3a). Checked BEFORE the per-card
        // canActivateCheck (which only tests !IsTapped) so custom gates can't
        // bypass the rule. No-tap mana abilities (Wall of Roots,
        // _tapsAsCost == false) and lands are unaffected.
        if (_tapsAsCost && !SummoningSicknessTapGate.CanTapForAbility(Source))
        {
            return false;
        }

        // CR 605.1a / 602.5c — a mana ability is an activated ability, so a
        // restriction whose text has no mana exemption (Stony Silence's
        // "Activated abilities of artifacts can't be activated") stops it.
        // Checked here so every path that offers, pays with or activates a
        // mana ability sees it.
        if (Majik.Core.Rules.ActivatedAbilityRestrictions.IsManaAbilityRestricted(this))
        {
            return false;
        }

        // #4094 — CR 106.4, 106.6: a cost in mana is payable only from mana
        // that may be spent on this ability (Cavern of Souls' coloured mana,
        // restricted to a creature spell, cannot pay a Signet's {1}).
        if (ExtraCost?.Mana is { IsZero: false } manaCost
            && !Controller.SpendablePool(Mana.ManaSpendContext.ForAbilityCost(Source as Cards.ICard)).CanPay(manaCost.ForPaymentBy(Controller)))
        {
            return false;
        }
        if (CostSacrificesOnlyItsSource && Source is Cards.Permanent sacrifice
            && !Primitives.SacrificeChoice.CanSacrifice(Controller, sacrifice, new(sacrifice, IsCost: true)))
            return false;

        if (ExtraCost?.Energy > Controller.EnergyCounters)
        {
            return false;
        }
        // CR 119.4, 119.8 — life is paid only by a player who has it and can
        // lose it. A painland's damage is not a payment.
        if (ExtraCost is { Life: > 0, DamageToController: 0 } paid
            && !Majik.Core.Rules.LifePayment.CanPay(Controller, paid.Life))
        {
            return false;
        }

        if (IsUsedUpThisTurn)
        {
            return false;
        }

        if (ConditionRead != null && TapsAsCost && Source is Cards.Permanent { IsTapped: true })
            return false;

        if (_canActivateCheck != null)
        {
            return _canActivateCheck();
        }

        // Default: can activate if source is a permanent that can tap
        if (Source is Cards.Permanent permanent)
        {
            return !permanent.IsTapped;
        }

        return true;
    }

    public ManaCost Activate() => ActivateWithPayment(null);

    ManaCost IManaAbility.ActivateWithPayment(IReadOnlyList<Mana.ManaUnit>? units) => ActivateWithPayment(units);

    private ManaCost ActivateWithPayment(IReadOnlyList<Mana.ManaUnit>? units)
    {
        if (!CanActivate())
        {
            throw new InvalidOperationException("Cannot activate mana ability");
        }

        // Generate mana
        var mana = _manaGenerator();

        // #4492 — CR 601.2h, 602.2b, 605.3: the costs that can be refused are
        // paid before anything else happens. A refusal reverses the
        // activation (CR 732.1): nothing tapped, sacrificed or added.
        PayDeclaredCost(units);
        ManaGenerated = mana;
        if (OnceEachTurnLine is { } line && Source is Cards.Card card) card.NoteActivatedOnTurn(line, TurnNow);

        // Tap the source if it's a permanent AND the printed cost
        // includes {T} (default). Wall of Roots' "Put a -0/-1 counter on
        // this: Add {G}" ability does NOT tap — the no-tap overload sets
        // _tapsAsCost = false so the permanent stays untapped through
        // multiple cost-counter activations across consecutive turns.
        if (_tapsAsCost && Source is Cards.Permanent permanent)
        {
            Majik.Core.Primitives.Fx.Tap(permanent, Controller, asCost: true);
        }

        // Pay any other cost wired in via the
        // ctor (Horizon Canopy cycle "Pay 1 life", painlands' self-damage,
        // …). Runs after tapping so the failure mode (no-op for legal
        // activations) matches the rules-engine assumption that
        // CanActivate gated legality up front.
        if (ExtraCost?.Component is { } component)
            ManaAbilityCosts.PayComponent(component, Controller, ManaSpendContext.ForAbilityCost(Source as Cards.ICard));
        else
            _additionalCostPayer?.Invoke(Controller);

        // CR 120.3 / 605.3 — "this land deals N damage to you" is damage from
        // the ability's source, dealt through the funnel.
        if (ExtraCost is { DamageToController: > 0 } dmg)
        {
            Majik.Core.Effects.DamageFunnel.Deal(Controller, dmg.DamageToController, source: Source);
        }

        return mana;
    }

    /// <summary>The declared mana and energy (<see cref="ManaAbilityCost"/>),
    /// or a throw with neither paid. #4094 — CR 106.4, 106.6: only mana that
    /// may be spent on this ability pays, never mana restricted to a
    /// spell.</summary>
    private void PayDeclaredCost(IReadOnlyList<Mana.ManaUnit>? units)
    {
        if (ExtraCost is not { } cost) return;
        if (cost.Energy > Controller.EnergyCounters
            || (cost.Mana is { IsZero: false } manaCost
                && !Payment.PayFromPool(
                    TotalCost.OfMana(manaCost, ManaSpendContext.ForAbilityCost(Source as Cards.ICard)),
                    PaymentContext.For(Controller), units).Paid)
            || !Controller.PayEnergy(cost.Energy))
        {
            throw new InvalidOperationException("Cannot pay the mana ability's cost");
        }
    }
}
