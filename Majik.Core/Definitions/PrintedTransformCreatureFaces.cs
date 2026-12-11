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
using Majik.Core.ValueObjects;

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
        return Lines(front).Where(line => line.Section.Kind == SectionKind.None && !line.IsModal).Any(line =>
        {
            var text = SelfReference.Normalise(line.Text, printed);
            var (mana, tap) = TransformCosts(text);
            return mana is not null || tap is not null || LifeThreshold(text) is not null;
        });
    }

    private static bool HasKeyword(FaceDef face, string name) =>
        PrintedKeywordLines.Parse(face.Printed.OracleText).Any(keyword => keyword.Name == name);

    private static IReadOnlyList<PrintedLine> Lines(FaceDef face) =>
        LineSplitter.Lines(face.Printed.OracleText, face: face.Printed.Name);

    private static CardEntity FaceRow(PrintedFace face) => new()
    {
        Name = face.Name,
        TypeLine = face.TypeLine ?? "Creature",
    };

    internal static CardDefinition Read(CardDefinition print) =>
        new(print.Name, print.Layout, new Seq<FaceDef>(print.Faces.Select(ReadFace)), print.DefinitionKey);

    private static FaceDef ReadFace(FaceDef face)
    {
        var frames = new List<AbilityDef>();
        var accounts = new List<ParagraphAccount>();
        var printed = FaceRow(face.Printed);
        foreach (var line in Lines(face))
        {
            var bindings = new List<string>();
            string? unread = line.Text;
            if (line.Section.Kind == SectionKind.None && !line.IsModal)
            {
                var keywords = PrintedKeywordLines.Parse(line.Text);
                if (keywords.Count > 0)
                {
                    var missing = new List<string>();
                    foreach (var keyword in keywords)
                    {
                        if (ReadKeyword(keyword, face) is { } frame)
                        {
                            frames.Add(frame);
                            bindings.Add($"{frame.GetType().Name} ({keyword.Printed})");
                        }
                        else missing.Add(keyword.Printed);
                    }
                    unread = missing.Count == 0 ? null : missing.Count == keywords.Count ? line.Text
                        : string.Join(", ", missing.Select(word => PrintedSpelling(line.Text, word)));
                }
                else if (ReadAbility(line, printed) is { } frame)
                {
                    frames.Add(frame);
                    bindings.Add(frame.GetType().Name);
                    unread = null;
                }
            }
            accounts.Add(new(new(line.Number, line.Text), new(bindings), unread));
        }

        return new FaceDef(face.Printed, new Seq<AbilityDef>(frames), face.Spell)
        {
            ParagraphAccounts = new(accounts),
        };
    }

    private static string PrintedSpelling(string line, string keyword)
    {
        var start = line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
        return start >= 0 ? line.Substring(start, keyword.Length) : keyword;
    }

    private static FrameDef? ReadKeyword(PrintedKeyword keyword, FaceDef face)
    {
        if (keyword.Name == "Ward" && keyword.Parameter is { } cost
            && Grammar.Engine.Start().Read<CostDef.Mana>(NodeKind.Cost, new Phrase(cost)) is { } mana
            && !mana.Cost.Contains("{X}", StringComparison.Ordinal))
            return new ManaWard(keyword, mana);
        if (KeywordMarkers.IsReadFromMarker(keyword.Name)
            || keyword.Name is DayboundNightbound.DayboundKeyword or DayboundNightbound.NightboundKeyword
            || keyword.Name == "Devoid" && face.Abilities.OfType<AbilityDef.Keyword>().Any(k => k.Name == keyword.Name))
            return new PrintedMarker(keyword);
        return null;
    }

    internal static FaceDef WithUnread(FaceDef face, List<FaceParagraph> unread)
    {
        if (unread.Count == 0) return face;
        var abilities = face.Abilities.Where(frame =>
            frame is not BinderActivation activation || !unread.Contains(activation.Line));
        return new FaceDef(face.Printed, new Seq<AbilityDef>(abilities), face.Spell)
        {
            ParagraphAccounts = new(face.ParagraphAccounts.Select(account => unread.Contains(account.Line)
                ? new ParagraphAccount(account.Line, default, account.Line.Text) : account)),
        };
    }

    private static FrameDef? ReadAbility(PrintedLine paragraph, CardEntity printed)
    {
        var line = paragraph.Text;
        var text = SelfReference.Normalise(line, printed);
        var (mana, tap) = TransformCosts(text);
        if (mana is not null)
            return new PrintedActivation(new ActivatedAbilityDef(Seq.Of<CostDef>(mana), default,
                new EffectDef.TransformSelf(), TimingDef.AnyTime), line);
        if (tap is not null) return new TapTransform(tap.Text, line);
        if (LifeThreshold(text) is { } life) return new EndStepTransform(life, line);
        if (!text.Contains(':')) return null;
        if (Grammar.Engine.ReadLine<ActivatedAbilityDef>(line, printed, out _) is { } activation)
            return new PrintedActivation(activation, line);
        var tapMana = OracleManaBinder.ReadUnrestrictedTapManaLine(line);
        return tapMana.Count > 0 ? new TapMana(new Seq<string>(tapMana.Select(cost => cost.ToBraceString())))
            : new BinderActivation(new FaceParagraph(paragraph.Number, line), printed.Name);
    }

    internal sealed record PrintedMarker(PrintedKeyword Printed) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context) => context.AddMarker(Marker(Printed, context));
    }

    internal sealed record ManaWard(PrintedKeyword Printed, CostDef.Mana Mana) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            context.AddMarker(Marker(Printed, context));
            var ward = new WardEffect((Permanent)context.Card, ManaCost.Parse(Mana.Cost));
            context.Add(WardTriggerWiring.Build(ward, context.Owner));
        }
    }

    private static KeywordAbility Marker(PrintedKeyword keyword, FrameBuildContext context) =>
        new(keyword.Name, context.Card, context.Owner, keyword.Arg) { Parameter = keyword.Parameter };

    internal sealed record PrintedActivation(ActivatedAbilityDef Ability, string Line) : FrameDef
    {
        internal override IEnumerable<LinkDef> Reads => Ability.Reads;

        internal override void Materialize(FrameBuildContext context) =>
            context.Add(Ability.Bind(context.Card, context.Owner, Line));
    }

    internal sealed record TapMana(Seq<string> Outputs) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            foreach (var output in Outputs)
                context.Add(new ManaAbility(context.Card, context.Owner, ManaCost.Parse(output)));
        }
    }

    internal sealed record BinderActivation(FaceParagraph Line, string FaceName) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context) =>
            context.AddPrintedActivation(Line, FaceName);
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

    internal sealed record TapTransform(string Noun, string Line) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            var source = (Permanent)context.Card;
            var noun = PermanentNoun.Parse(Noun) ?? throw new InvalidOperationException($"Invalid tap cost noun: {Noun}");
            // CR 118.10: the same creature cannot pay both tap costs.
            context.Add(new ActivatedAbility(source, context.Owner,
                costs: [Primitives.Costs.TapSelf(source), new TapUntappedPermanentsCost(1, noun, source)],
                effects: [Turn(source, Line)]) { Label = Line });
        }
    }

    internal sealed record EndStepTransform(int Life, string Line) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context)
        {
            var owner = context.Owner;
            var source = (Permanent)context.Card;
            // CR 603.4: check this condition both when the ability triggers and at resolution.
            context.Add(new TriggeredAbility(source, owner, Triggers.OnStepBegin(owner, StepStateType.End),
                effects: [Turn(source, Line)], activeZones: [ZoneType.Battlefield],
                interveningIfFor: ability => ability.Controller.LifeGainedThisTurn >= Life));
        }
    }

    private static IEffect Turn(Permanent source, string line)
    {
        var transform = new EffectDef.TransformSelf();
        return new Effect(line, resolution => transform.Resolve(new EffectContext(resolution, source)));
    }
}
