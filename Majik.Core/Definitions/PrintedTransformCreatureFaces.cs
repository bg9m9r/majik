using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardText;
using Majik.Core.Costs;
using Majik.Core.Keywords;
using Majik.Core.Layers;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>CR 712.8. Materializes the supported lines of a printed creature-to-creature
/// transform card. A runtime face does not certify the printing or any of its other lines.</summary>
internal static partial class PrintedTransformCreatureFaces
{
    [GeneratedRegex(@"^\{T\}, Tap an untapped (.+) you control$")]
    private static partial Regex TapPair();

    [GeneratedRegex(@"^At the beginning of your end step, if you gained ([1-9][0-9]*) or more life this turn, transform ~\.$")]
    private static partial Regex GainedLifeBeforeEndStep();

    public static bool CanBuild(CardDefinition print)
    {
        if (print is not { Layout: Layout.Transform, Faces.Count: 2 } || !print.Faces.All(face =>
            face.Printed is { Power: not null, Toughness: not null }
            && face.Printed.Types.Contains(CardType.Creature)
            && face.Abilities.All(ability => ability is AbilityDef.Keyword { Name: "Devoid" }))) return false;

        var front = print.Faces[0];
        if (HasKeyword(front, DayboundNightbound.DayboundKeyword)
            && HasKeyword(print.Faces[1], DayboundNightbound.NightboundKeyword)) return true;

        var printed = FaceRow(front.Printed);
        return Lines(front).Any(line =>
        {
            var text = SelfReference.Normalise(line.Text, printed);
            var (mana, tap) = TransformCosts(text);
            return mana is not null || tap is not null || LifeThreshold(text) is not null;
        });
    }

    private static bool HasKeyword(FaceDef face, string name) =>
        PrintedKeywordLines.Parse(face.Printed.OracleText).Any(keyword => keyword.Name == name);

    private static IEnumerable<PrintedLine> Lines(FaceDef face) =>
        LineSplitter.Lines(face.Printed.OracleText, face: face.Printed.Name)
            .Where(line => line.Section.Kind == SectionKind.None && !line.IsModal);

    private static CardEntity FaceRow(PrintedFace face) => new()
    {
        Name = face.Name,
        TypeLine = face.TypeLine ?? "Creature",
    };

    internal static void Materialize(FaceDef face, FrameBuildContext context)
    {
        foreach (var keyword in PrintedKeywordLines.Parse(face.Printed.OracleText))
        {
            if ((KeywordMarkers.IsReadFromMarker(keyword.Name)
                    || keyword.Name is DayboundNightbound.DayboundKeyword or DayboundNightbound.NightboundKeyword)
                && !face.Abilities.OfType<AbilityDef.Keyword>().Any(existing => existing.Name == keyword.Name))
                context.Add(new KeywordAbility(keyword.Name, context.Card, context.Owner, keyword.Arg)
                {
                    Parameter = keyword.Parameter,
                });
        }

        var printed = FaceRow(face.Printed);
        foreach (var line in Lines(face))
        {
            var text = SelfReference.Normalise(line.Text, printed);
            var (mana, tap) = TransformCosts(text);
            if (mana is not null)
            {
                var transform = new ActivatedAbilityDef(Seq.Of<CostDef>(mana), default,
                    new EffectDef.TransformSelf(), TimingDef.AnyTime);
                context.Add(transform.Bind(context.Card, context.Owner, line.Text));
            }
            else if (tap is not null)
                BindTapTransform(tap, line.Text, context);
            else if (LifeThreshold(text) is { } life)
                BindEndStepTransform(life, line.Text, context);
            else if (text.Contains(':') && Grammar.Engine.ReadLine<ActivatedAbilityDef>(line.Text, printed, out _) is { } frame)
                context.Add(frame.Bind(context.Card, context.Owner, line.Text));
        }
    }

    // An activation with a rider or additional instruction belongs to its own shape.
    private static (CostDef.Mana? Mana, PermanentNoun? Tap) TransformCosts(string text)
    {
        const string effect = ": Transform ~.";
        if (!text.EndsWith(effect, StringComparison.Ordinal)) return default;
        var cost = text[..^effect.Length];
        if (TapPair().Match(cost) is { Success: true } tap)
            return (null, PermanentNoun.Parse(tap.Groups[1].Value));
        return (Grammar.Engine.Start().Read<CostDef.Mana>(NodeKind.Cost, new Phrase(cost)), null);
    }

    private static int? LifeThreshold(string text) =>
        GainedLifeBeforeEndStep().Match(text) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
                ? amount : null;

    private static void BindTapTransform(PermanentNoun noun, string line, FrameBuildContext frames)
    {
        var source = (Permanent)frames.Card;
        // CR 118.10: the same creature cannot pay both tap costs.
        frames.Add(new ActivatedAbility(source, frames.Owner,
            costs: [Primitives.Costs.TapSelf(source), new TapUntappedPermanentsCost(1, noun, source)],
            effects: [Turn(source, line)]) { Label = line });
    }

    private static void BindEndStepTransform(int life, string line, FrameBuildContext frames)
    {
        var owner = frames.Owner;
        var source = (Permanent)frames.Card;
        // CR 603.4: check this condition both when the ability triggers and at resolution.
        frames.Add(new TriggeredAbility(source, owner, Triggers.OnStepBegin(owner, StepStateType.End),
            effects: [Turn(source, line)], activeZones: [ZoneType.Battlefield],
            interveningIfFor: ability => (ability.ControllerNow() ?? owner).LifeGainedThisTurn >= life));
    }

    private static IEffect Turn(Permanent source, string line)
    {
        var transform = new EffectDef.TransformSelf();
        return new Effect(line, resolution => transform.Resolve(new EffectContext(resolution, source)));
    }
}
