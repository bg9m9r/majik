using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Effects;
using Majik.Core.Targeting;
using Majik.Core.Layers;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>CR 710. Read complete printed paragraphs into the ordinary face materializer.
/// Unsupported paragraphs remain visible in the printed-face ledger.</summary>
internal static partial class PrintedFlipFaces
{
    [GeneratedRegex(@"^(\{[^:]+\}), \{T\}: Create a ([1-9][0-9]*)/([1-9][0-9]*) (white|blue|black|red|green) (\w+) creature token\. If you control (\w+) or more creatures, flip ~\.$")]
    private static partial Regex TokenThenFlip();

    [GeneratedRegex(@"^(\{[^:]+\}), \{T\}: Draw a card\. If you have (\w+) or more cards in hand, flip ~\.$")]
    private static partial Regex DrawThenFlip();

    [GeneratedRegex(@"^When you have ([1-9][0-9]*) or more life, flip ~\.$")]
    private static partial Regex LifeToFlip();

    [GeneratedRegex("""^Creatures you control get \+([0-9]+)/\+([0-9]+) and have ([a-z]+) and "([^"]+\.)"$""")]
    private static partial Regex CreatureGrant();

    internal static CardDefinition Read(CardDefinition print) =>
        new(print.Name, print.Layout, new Seq<FaceDef>(print.Faces.Select(ReadFace)), print.DefinitionKey);

    private static FaceDef ReadFace(FaceDef face)
    {
        var frames = new List<AbilityDef>();
        var printed = new CardEntity { Name = face.Printed.Name, TypeLine = face.Printed.TypeLine ?? "" };
        foreach (var line in LineSplitter.Lines(face.Printed.OracleText, face: printed.Name))
        {
            if (line.IsModal || line.Section.Kind != SectionKind.None) continue;
            var paragraph = new FaceParagraph(line.Number, line.Text);
            foreach (var frame in ReadLine(line.Text, printed))
                frames.Add(frame with { SourceParagraph = paragraph });
        }
        return new FaceDef(face.Printed, new Seq<AbilityDef>(frames), face.Spell);
    }

    internal static IEnumerable<FrameDef> ReadLine(string line, CardEntity printed)
    {
        var keywords = PrintedKeywordLines.Parse(line);
        if (keywords.Count > 0)
            return keywords.Where(k => KeywordMarkers.IsReadFromMarker(k.Name))
                .Select(k => new PrintedTransformCreatureFaces.PrintedMarker(k));

        var text = SelfReference.Normalise(line, printed);
        var frame = (FrameDef?)OracleTriggeredAbilityBinder.ReadWholeDiesTrigger(text)
            ?? ReadTrigger(text, line) ?? ReadFlipActivation(text, line) ?? ReadCreatureGrant(line);
        if (frame is not null) return [frame];
        if (Grammar.Engine.ReadLine<ActivatedAbilityDef>(line, printed, out _) is { } activation)
            return [new PrintedTransformCreatureFaces.PrintedActivation(activation, line)];
        return [];
    }

    private static FrameDef? ReadCreatureGrant(string line)
    {
        if (CreatureGrant().Match(line) is not { Success: true } match) return null;
        var keyword = PrintedKeywordLines.Parse(match.Groups[3].Value);
        if (keyword is not [{ } marker] || !KeywordMarkers.IsReadFromMarker(marker.Name)) return null;
        var grantedLine = match.Groups[4].Value;
        // "This creature" inside the quotation refers to the recipient (CR 201.5).
        var recipient = new CardEntity { Name = "~", TypeLine = "Creature" };
        return Grammar.Engine.ReadLine<ActivatedAbilityDef>(grantedLine, recipient, out _) is { } ability
            ? new CreatureBoostAndGrant(Number(match, 1), Number(match, 2), marker.Name, ability, grantedLine) : null;
    }

    internal sealed record CreatureBoostAndGrant(int Power, int Toughness, string GrantedKeyword,
        ActivatedAbilityDef Ability, string GrantedLine) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            context.WhileOnBattlefield(this, source =>
            [
                PtEffects.Lord(source, matchingSubtype: null, power: Power, toughness: Toughness,
                    grantedKeywords: [GrantedKeyword], includeSelf: true),
                AbilityEffects.PermanentsHave(source, ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl,
                    GrantedAbility.Activated(GrantedLine, bearer => Ability.Bind(bearer, bearer.Controller!, GrantedLine)),
                    candidates: BattlefieldGroupGatherer.WholeBattlefield(() => source.Controller?.Game?.Players)),
            ]);
        }
    }

    private static FrameDef? ReadTrigger(string text, string line) => text switch
    {
        "Whenever ~ deals damage to an opponent, flip it." => new FlipTrigger(TriggerKind.OpponentDamage, 0, line),
        "Whenever the fourth spell of a turn is cast, flip ~." => new FlipTrigger(TriggerKind.FourthSpell, 4, line),
        "When ~ has flying, flip it." => new FlipTrigger(TriggerKind.Flying, 0, line),
        "At the beginning of the end step, if there are two or more ki counters on ~, you may flip it."
            => new FlipTrigger(TriggerKind.Ki, 2, line),
        "Whenever you cast a Spirit or Arcane spell, you may put a ki counter on ~." => new SpiritOrArcaneCounter(line),
        _ when LifeToFlip().Match(text) is { Success: true } life
            => new FlipTrigger(TriggerKind.Life, Number(life, 1), line),
        _ => null,
    };

    private static FrameDef? ReadFlipActivation(string text, string line)
    {
        if (TokenThenFlip().Match(text) is { Success: true } token
            && Enum.TryParse<ManaColor>(token.Groups[4].Value, ignoreCase: true, out var color)
            && Enum.TryParse<CardSubtype>(token.Groups[5].Value, out var subtype)
            && SpellTemplateHelpers.WordToInt(token.Groups[6].Value) is > 0 and var creatures)
            return Activation(token.Groups[1].Value,
                new EffectDef.TokenAndFlip(Number(token, 2), Number(token, 3), color, subtype, creatures), line);
        if (DrawThenFlip().Match(text) is { Success: true } draw
            && SpellTemplateHelpers.WordToInt(draw.Groups[2].Value) is > 0 and var cards)
            return Activation(draw.Groups[1].Value, new EffectDef.DrawAndFlip(cards), line);
        return null;
    }

    private static int Number(Match match, int index) =>
        int.Parse(match.Groups[index].Value, System.Globalization.CultureInfo.InvariantCulture);

    private static FrameDef? Activation(string cost, EffectDef effect, string line)
    {
        if (Grammar.Engine.Start().Read<CostDef.Mana>(NodeKind.Cost, new Phrase(cost)) is not { } mana) return null;
        return new PrintedTransformCreatureFaces.PrintedActivation(
            new ActivatedAbilityDef(Seq.Of<CostDef>(mana, new CostDef.TapSelf()), default, effect, TimingDef.AnyTime), line);
    }

    private static readonly EffectDef.FlipSelf Flip = new();

    internal enum TriggerKind { OpponentDamage, FourthSpell, Flying, Ki, Life }

    internal sealed record FlipTrigger(TriggerKind Kind, int Threshold, string Line) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            var source = (Permanent)context.Card;
            ITriggerCondition condition = Kind switch
            {
                TriggerKind.OpponentDamage => new EventTriggerCondition<DamageDealtEvent>((e, _) =>
                    e.SourceCard == source && e.TargetPlayer is { } damaged && damaged != source.Controller),
                TriggerKind.FourthSpell => new EventTriggerCondition<SpellCastEvent>((e, _) =>
                    // SpellCastEvent is published before BecomeCast records this cast.
                    e.Spell.Controller.Game?.Players.Sum(Rules.CastingRestrictions.SpellsCastThisTurn) + 1 == Threshold),
                TriggerKind.Flying => new StateChangeTriggerCondition(() => Combat.CombatAbilities.HasFlying(source)),
                TriggerKind.Ki => new EventTriggerCondition<StepStartedEvent>((e, _) => e.StepType == StepStateType.End),
                TriggerKind.Life => new StateChangeTriggerCondition(() => source.Controller?.LifeTotal >= Threshold),
                _ => throw new ArgumentOutOfRangeException(),
            };
            context.Add(new TriggeredAbility(source, context.Owner, condition,
                effects: [new BoundTrigger(this, Line, async rc =>
                {
                    if (Kind == TriggerKind.Ki && !await May(rc, source, "Flip this creature?").ConfigureAwait(false)) return;
                    await Flip.Resolve(new EffectContext(rc, source)).ConfigureAwait(false);
                })],
                activeZones: [ZoneType.Battlefield],
                interveningIfFor: Kind == TriggerKind.Ki ? _ => source.Counters.Count(CounterType.Ki) >= Threshold : null));
        }
    }

    private static Task<bool> May(ResolutionContext rc, Permanent source, string question) =>
        rc.Decisions.MayAsync(rc.YouOf(source.Controller!), rc.Game, question, BotIntent.None, source.Name, rc.Ct);

    internal sealed class BoundTrigger(FrameDef frame, string line, Func<ResolutionContext, ValueTask> execute)
        : Effect(line, execute)
    {
        internal FrameDef Frame { get; } = frame;
    }

    internal sealed record SpiritOrArcaneCounter(string Line) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            var source = (Permanent)context.Card;
            context.Add(new TriggeredAbility(source, context.Owner,
                new EventTriggerCondition<SpellCastEvent>((e, _) => e.Spell.Controller == source.Controller
                    && e.Spell.Card is { } card
                    && (CurrentTypes.HasSubtype(card, CardSubtype.Spirit) || CurrentTypes.HasSubtype(card, CardSubtype.Arcane))),
                effects: [new BoundTrigger(this, Line, async rc =>
                {
                    if (source.Zone == ZoneType.Battlefield && !rc.SourceHasLeft(source)
                        && await May(rc, source, "Put a ki counter on this creature?").ConfigureAwait(false))
                        Services.CountersService.Add(source, CounterType.Ki, 1);
                })], activeZones: [ZoneType.Battlefield]));
        }
    }
}

public abstract partial record EffectDef
{
    internal sealed record TokenAndFlip(int Power, int Toughness, ManaColor Color, CardSubtype Subtype, int Threshold) : EffectDef
    {
        internal override async ValueTask Resolve(EffectContext context)
        {
            var player = context.Controller;
            var services = player.Game?.Services;
            TokenFactory.CreateOnBattlefield(new TokenFactory.TokenSpec(Subtype.ToString(), Power, Toughness,
                [Subtype], Colors: [Color]), player, 1, services?.Zones, services?.Replacements);
            if (player.Zones.Battlefield.GetCards().Count(c => CurrentTypes.HasType(c, CardType.Creature)) >= Threshold)
                await new FlipSelf().Resolve(context).ConfigureAwait(false);
        }
    }

    internal sealed record DrawAndFlip(int Threshold) : EffectDef
    {
        internal override async ValueTask Resolve(EffectContext context)
        {
            await Fx.DrawCardsAsync(context.Controller, 1, context.Resolution).ConfigureAwait(false);
            if (context.Controller.Zones.Hand.GetCards().Count() >= Threshold)
                await new FlipSelf().Resolve(context).ConfigureAwait(false);
        }
    }
}
