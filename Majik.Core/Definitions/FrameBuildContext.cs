using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Definitions;

/// <summary>Where the runtime objects a frame makes go (<see cref="FrameDef.Materialize"/>): onto
/// the card being built, or, for a copy effect (CR 707.2), onto the permanent that is the copy,
/// for as long as the copy lasts. A frame never knows which; it asks the context.</summary>
internal interface IFrameHost
{
    /// <summary>An ability of the card or of the copy.</summary>
    void Add(IAbility ability);

    /// <summary>A replacement effect of the card or of the copy (CR 614.12: as it enters).</summary>
    void Replace<TIntent>(IReplacementEffect<TIntent> replacement, IAbility? requirement) where TIntent : class;

    void WhileOnBattlefield(Func<Action> register);
}

/// <summary>What a frame is materialized onto: the card being built, or the permanent that is a
/// copy of one, and the build context (the owner, and the game's services when a game builds it).</summary>
public sealed class FrameBuildContext
{
    private readonly IFrameHost? _host;
    private readonly Card _card;
    internal FaceParagraph? SourceParagraph { private get; set; }
    internal int FaceOrdinal { get; }

    internal FrameBuildContext(Card card, CardBuildContext build, int faceOrdinal, IFrameHost? host = null)
    {
        _card = card;
        _build = build;
        _host = host;
        FaceOrdinal = faceOrdinal;
    }

    /// <summary>The card being built, or the permanent that is the copy.</summary>
    public ICard Card => _card;

    internal FrameBuildContext(Card card, int faceOrdinal)
    {
        _card = card;
        FaceOrdinal = faceOrdinal;
    }

    private readonly CardBuildContext? _build;
    public CardBuildContext Build => _build ?? throw new InvalidOperationException("This face has no build services.");

    public Player Owner => Build.Owner;

    /// <summary>Put an ability on the card, or on the copy for as long as it lasts.</summary>
    internal IAbility Add(IAbility ability, bool atMaxSpeed = false)
    {
        if (_maxSpeed || atMaxSpeed) ability = Keywords.SpeedRules.Grant(ability, SourceParagraph?.Text);
        if (_gate is { } gate) _card.GateAbility(ability, gate);
        if (_host is not null) _host.Add(ability);
        else _card.AddFaceAbility(FaceOrdinal, ability, SourceParagraph);
        return ability is ConditionalSelfGrant grant ? grant.Ability : ability;
    }

    // Set while the abilities of a section are materialized.
    private SectionGate? _gate;
    private bool _maxSpeed;

    internal void AtMaxSpeed(FrameDef frame)
    {
        var previous = _maxSpeed;
        _maxSpeed = true;
        try { frame.Materialize(this); }
        finally { _maxSpeed = previous; }
    }

    /// <summary>The abilities printed in a section of a Class or a Case: the permanent has them only while
    /// <paramref name="gate"/> holds (CR 716.2a, 719.3c).</summary>
    internal void AddSection(SectionGate gate, Seq<FrameDef> frames)
    {
        var (paragraph, outer) = (SourceParagraph, _gate);
        _gate = gate;
        foreach (var frame in frames)
        {
            SourceParagraph = frame.SourceParagraph;
            frame.Materialize(this);
        }
        (SourceParagraph, _gate) = (paragraph, outer);
    }

    /// <summary>One ability under <paramref name="gate"/>.</summary>
    internal void Add(IAbility ability, SectionGate gate)
    {
        _card.GateAbility(ability, gate);
        Add(ability);
    }

    private void RefuseInASection()
    {
        if (_gate is not null)
            throw new NotSupportedException($"{_card.Name}: a section's replacement or static ability has no frame yet.");
    }

    // The existing binder returns unattached abilities. Put them on this face or
    // copy through the same host as any other frame.
    internal void AddPrintedActivation(string line, string faceName)
    {
        var abilities = OracleActivatedAbilityBinder.RebuildActivatedAbilities(
            line, (Permanent)Card, Owner, faceName);
        foreach (var ability in abilities) Add(ability);
    }

    // CR 707.2. A copy effect gets its keyword markers from the copiable values.
    internal void AddMarker(KeywordAbility marker)
    {
        if (_host is null || _maxSpeed) Add(marker);
    }

    /// <summary>Register a replacement effect for the card, or for the copy for as long as it lasts.</summary>
    internal void Replace<TIntent>(IReplacementEffect<TIntent> replacement) where TIntent : class
    {
        RefuseInASection();
        IAbility? requirement = _maxSpeed ? new ReplacementAbility() : null;
        if (requirement is not null) Add(requirement);
        if (_host is null)
            Build.Services.Replacements.Register(new FaceReplacement<TIntent>(_card, FaceOrdinal, replacement, requirement: requirement));
        else _host.Replace(replacement, requirement);
    }

    private sealed class ReplacementAbility : IAbility;
    internal sealed class StaticAbility : IAbility;

    internal void WhileOnBattlefield(
        FrameDef frame, Func<Permanent, IReadOnlyList<ContinuousEffect>> build, bool requireAbility = false)
    {
        var maxSpeed = _maxSpeed;
        var requirement = maxSpeed || requireAbility ? Add(new StaticAbility()) : null;
        WhileOnBattlefield(() =>
        {
            var effects = build((Permanent)Card);
            using var change = Majik.Core.Primitives.Fx.ChangeTogether(Build.Services.Effects);
            foreach (var effect in effects)
            {
                if (requirement is not null) effect.RequiredAbility = (_card, requirement);
                Build.Services.Effects.Register(effect);
            }
            return () =>
            {
                using var removal = Build.Services.Effects.ChangeTogether();
                foreach (var effect in effects) Build.Services.Effects.Unregister(effect);
            };
        }, maxSpeed ? new MaxSpeedDef(frame) { SourceParagraph = SourceParagraph } : frame, rebindAfterEffects: requireAbility);
    }

    // CR 611.3a. Static effects and permissions follow the same face as abilities on the card.
    internal void WhileOnBattlefield(Func<Action> register, FrameDef? frame = null, bool rebindAfterEffects = false)
    {
        RefuseInASection();
        if (_host is null) _card.InstallBattlefieldRegistration(new Cards.BattlefieldRegistrations.Entry(register, false, FaceOrdinal)
        { PrintedFrame = frame, RebindAfterEffects = rebindAfterEffects });
        else _host.WhileOnBattlefield(register);
    }
}
