using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Services;
using Majik.Core.Api.Tests.Families;

namespace Majik.Core.Api.Tests.NodePilot;

public sealed partial class AbilityRun
{
    private PilotSlice.SliceLine? _occurrence;

    internal Func<LevelBandActivation, LevelBandActivation>? ChangeBand { get; set; }

    public static AbilityRun ArrangeOccurrence(Scene scene, PerCardGames.Game game, Variant variant, bool byName, int index)
    {
        var run = byName ? ArrangeCard(scene, game.Tree, variant, game.Card, index) : Arrange(scene, game.Tree, variant);
        run._occurrence = game.Occurrence;
        if (!byName) run._buildSource = (r, tree) => r.BuildOccurrence(game.Occurrence, tree);
        return run;
    }

    private Permanent BuildOccurrence(PilotSlice.SliceLine line, ActivatedAbilityDef tree)
    {
        var card = line.Card;
        var face = card.Faces.FirstOrDefault(f => f.Name == line.Face);
        var printed = face ?? new CardEntityFace(card.Name, card.ManaCost, card.TypeLine, card.OracleText, card.Power, card.Toughness, card.Loyalty);
        var header = Header(printed, face is null ? CardColors.ParseScryfallColors(card.Colors) : FaceColors(face));
        var abilities = new List<AbilityDef> { tree };
        if (line.Section.Kind == SectionKind.LevelBand)
        {
            abilities.Clear();
            foreach (var section in PrintedLines.Of(card).Where(l => l.Face == line.Face && l.Section.Kind == SectionKind.LevelBand).GroupBy(l => l.Section))
            {
                var (min, max) = Bounds(section.Key);
                var stats = section.Select(l => System.Text.RegularExpressions.Regex.Match(l.Text, @"^(-?\d+)/(-?\d+)$")).Single(m => m.Success);
                var band = new PtEffects.Band(min, max, int.Parse(stats.Groups[1].Value), int.Parse(stats.Groups[2].Value));
                var reads = PerCardGames.Games.Where(g => g.Card == card.Name && g.Occurrence.Face == line.Face && g.Occurrence.Section == section.Key);
                var grant = new LevelBandActivation(band, new(reads.Select(g => g.Tree)));
                abilities.Add(line.Section == section.Key && ChangeBand is not null ? ChangeBand(grant) : grant);
            }
        }
        else if (line.Section.Kind != SectionKind.None)
            throw new InvalidOperationException($"Unarranged printed section {line.Section}");

        var definition = new CardDefinition(printed.Name, Layout.Normal, new([new FaceDef(header, new(abilities))]));
        var source = (Permanent)DefinitionBuild.Build(definition, Owner);
        PlaceOccurrence(source);
        return FinishOccurrence(source, tree);
    }

    private static IReadOnlyList<ValueObjects.ManaColor> FaceColors(CardEntityFace face) =>
        CardColors.ParseScryfallColors(System.Text.Json.JsonSerializer.Serialize(face.Colors));

    private static PrintedFace Header(CardEntityFace printed, IReadOnlyList<ValueObjects.ManaColor> colors)
    {
        var types = TypeLineParser.Parse(printed.TypeLine ?? "");
        int? Number(string? value) => value is null ? null : int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        return new PrintedFace(printed.Name, printed.ManaCost ?? "", new(types.Types.OrderBy(t => t != CardType.Creature)),
            new(types.Subtypes), new(types.Supertypes), Number(printed.Power),
            Number(printed.Toughness), printed.Loyalty, new(colors));
    }

    private Permanent FinishOccurrence(Permanent source, ActivatedAbilityDef tree)
    {
        source.ClearSummoningSickness();
        if (_host is not null) source.AttachTo(_host);
        if (Variant == Variant.Copy) source = CopyOf(source);
        else if (!ReferenceEquals(Owner, You)) Game.Services.Effects.Register(ControlEffects.Gain(source, You));
        // CR 208.3a: a Vehicle or land may receive a P/T change while it is a creature.
        if (!source.IsEffectivelyCreature() && Steps(tree.Effect).OfType<EffectDef.ModifyPt>().Any(s => s.Who is Affected.ThisObject))
            TypeEffects.RegisterLandAnimation(Game.Services.Effects, source, null, 4, 4, false);
        SourceTraits = TraitsOf(source) with { IsSource = true, Mine = true };
        return source;
    }

    private void PlaceOccurrence(Permanent source)
    {
        if (source is Creature { BaseToughness: <= 0 })
        {
            // CR 614.12, 704.5f, 707.2: use normal entry, including modular and other replacements.
            // A standing toughness bonus keeps both the donor and its fresh, counterless copy viable.
            foreach (var seat in new[] { Owner, You }.Distinct())
                Game.Services.Effects.Register(PtEffects.EmblemAnthem(seat, null, power: 0, toughness: 1));
            Game.Services.Zones.PutNewObjectOntoBattlefield(source, Owner);
        }
        else Game.Place(Owner, source);
    }

    // CR 710.2, 712.8: keep the physical card and its layout. A separate normal
    // permanent bearing the back face's name could exercise an unconditional ability.
    private async Task<Permanent> BuildReverseFace(PilotSlice.SliceLine line, ActivatedAbilityDef tree)
    {
        var card = line.Card;
        var faces = card.Faces.Select(face => new FaceDef(Header(face, FaceColors(face)),
            face.Name == line.Face ? new Seq<AbilityDef>([tree]) : default));
        var built = _cardName is null
            ? DefinitionBuild.Build(new CardDefinition(card.Name, Layouts.FromSeed(card.Layout), new(faces)), Owner)
            : Game.Game.CreateCard(Owner, card.Name);
        if (built is not Permanent physical)
            throw new InvalidOperationException($"{card.Name}: {built.GetType().Name} cannot present {line.Face}");

        if (TypeLineParser.Parse(card.Faces[0].TypeLine ?? "").Subtypes.Contains(CardSubtype.Siege))
        {
            // CR 310.11b: the last defense counter triggers exile and an optional cast transformed.
            Game.Services.Zones.PutNewObjectOntoBattlefield(physical, Owner);
            await Game.ResolveAsync();
            var defense = physical.Counters.Count(CounterType.Defense);
            defense.Should().BePositive("the physical Siege entered with defense counters");
            Game.Script(Owner).QueueYesNo(true);
            CountersService.Remove(physical, CounterType.Defense, defense);
            await Game.ResolveAsync();
        }
        else
        {
            PlaceOccurrence(physical);
            if (card.Layout == "transform")
                Primitives.Transforming.Transform(new ResolutionContext(Owner, null, Game.Context(Owner), []), physical);
        }
        if (physical.Zone != Zones.ZoneType.Battlefield || physical.Name != line.Face ||
            (card.Layout == "transform" && physical.UpBackFace is null))
            throw new InvalidOperationException($"{card.Name}: the battlefield permanent cannot present {line.Face} ({card.Layout})");
        return FinishOccurrence(physical, tree);
    }

    private static (int Min, int Max) Bounds(LineSection section)
    {
        var bounds = section.Label.TrimEnd('+').Split('-');
        return (int.Parse(bounds[0]), bounds.Length == 1 ? int.MaxValue : int.Parse(bounds[1]));
    }

    // CR 711.2a–b, 107.8: the interval is inclusive and the grant tracks the counters
    // on this object, including a copy which entered with no level counters (CR 707.2).
    private void ExerciseBand()
    {
        var (min, max) = Bounds(_occurrence!.Section);
        var expected = _tree;
        bool Offered() => Source.Abilities.OfType<ActivatedAbility>().Any(a => Equals(a.Definition, expected));
        void SetLevel(int desired)
        {
            var count = Source.Counters.Count(CounterType.Level);
            if (count < desired) CountersService.Add(Source, CounterType.Level, desired - count);
            if (count > desired) CountersService.Remove(Source, CounterType.Level, count - desired);
            Game.Services.Effects.SyncAbilityGrants();
        }

        SetLevel(min - 1);
        if (_cardName is null) Offered().Should().BeFalse("the activation is below its printed band");
        SetLevel(min);
        if (_cardName is null)
        {
            Offered().Should().BeTrue("the activation is granted at the lower boundary");
            var printed = PrintedLines.Of(_occurrence.Card).Single(l => l.Face == _occurrence.Face && l.Section == _occurrence.Section
                && System.Text.RegularExpressions.Regex.IsMatch(l.Text, @"^-?\d+/-?\d+$"));
            $"{Source.GetEffectivePower()}/{Source.GetEffectiveToughness()}".Should().Be(printed.Text, "the level symbol supplies its printed P/T");
        }
        var granted = AbilityOf(Source);
        if (max == int.MaxValue)
        {
            SetLevel(min + 2);
            if (_cardName is null) Offered().Should().BeTrue("an open-ended band remains active above the minimum");
        }
        else
        {
            SetLevel(max);
            if (_cardName is null) Offered().Should().BeTrue("the activation is granted at the upper boundary");
            SetLevel(max + 1);
            Source.Abilities.Should().NotContain(a => ReferenceEquals(a, granted), "the earlier grant is lost above the band");
            if (_cardName is null) Offered().Should().BeFalse("the activation is lost when the next band is reached");
        }
        SetLevel(min - 1);
        Source.Abilities.Should().NotContain(a => ReferenceEquals(a, granted), "the previous activation is lost below the band");
        if (_cardName is null) Offered().Should().BeFalse("removing level counters removes the grant");
        SetLevel(min);
        SourceTraits = TraitsOf(Source) with { IsSource = true, Mine = true };
    }
}
