using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Keywords;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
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
        return run;
    }

    private async Task<Permanent> BuildOccurrence(PilotSlice.SliceLine line, ActivatedAbilityDef tree)
    {
        var print = line.Card.Print;
        var built = _cardName is null
            ? DefinitionBuild.Build(ReadOccurrence(print, line, tree), Owner)
            : Game.Game.CreateCard(Owner, line.Card.Name);
        if (built is not Permanent source)
            throw new InvalidOperationException($"Expected a permanent for the {print.Faces[0].Printed.TypeLine} front, but the build returned {built.GetType().Name}.");

        var front = print.Faces[0].Printed;
        var requested = line.Face ?? front.Name;
        if (DayboundNightbound.HasDaybound(source)) Game.Game.DayNight.BecomeDay();
        await PlaceOccurrence(source);
        source.ClearSummoningSickness();
        if (source.IsTapped) source.Untap();
        if (requested != front.Name) await ReachFace(source, print, requested);
        return await FinishOccurrence(source, tree, print, requested);
    }

    private CardDefinition ReadOccurrence(CardDefinition print, PilotSlice.SliceLine line, ActivatedAbilityDef tree)
    {
        // The production builder reads both faces of these layouts and registers each paragraph on its own face.
        if (print.Layout == Layout.Flip || PrintedTransformCreatureFaces.CanBuild(print)) return print;

        var read = PrintedTransformCreatureFaces.Read(print);
        var faces = read.Faces.Select(face =>
        {
            var abilities = face.Abilities.ToList();
            var printedLines = PrintedLines.Of(line.Card).Where(l => l.Face == line.Face);
            if (line.Section.Kind == SectionKind.LevelBand)
            {
                foreach (var section in printedLines.Where(l => l.Section.Kind == SectionKind.LevelBand).GroupBy(l => l.Section))
                {
                    var (min, max) = Bounds(section.Key);
                    var stats = section.Select(l => System.Text.RegularExpressions.Regex.Match(l.Text, @"^(-?\d+)/(-?\d+)$")).Single(m => m.Success);
                    var band = new PtEffects.Band(min, max, int.Parse(stats.Groups[1].Value), int.Parse(stats.Groups[2].Value));
                    var reads = PerCardGames.Games.Where(g => g.Card == line.Card.Name && g.Occurrence.Face == line.Face && g.Occurrence.Section == section.Key);
                    var grant = new LevelBandActivation(band, new(reads.Select(g => g.Number == line.Number ? tree : g.Tree)));
                    abilities.Add(line.Section == section.Key && ChangeBand is not null ? ChangeBand(grant) : grant);
                }
            }
            else if (line.Section.Kind == SectionKind.None && (line.Face is null || face.Printed.Name == line.Face))
            {
                var paragraph = LineSplitter.Lines(face.Printed.OracleText, face: face.Printed.Name).Single(l => l.Text == line.Printed);
                abilities.RemoveAll(a => a is FrameDef f && f.SourceParagraph?.Number == paragraph.Number);
                abilities.Add(new PrintedTransformCreatureFaces.PrintedActivation(tree, line.Printed)
                {
                    SourceParagraph = new FaceParagraph(paragraph.Number, paragraph.Text),
                });
            }
            return new FaceDef(face.Printed, new(abilities), face.Spell);
        });
        return new CardDefinition(print.Name, print.Layout, new(faces), print.DefinitionKey) { Meld = print.Meld };
    }

    private async Task<Permanent> FinishOccurrence(Permanent source, ActivatedAbilityDef tree, CardDefinition? print = null, string? requested = null)
    {
        source.ClearSummoningSickness();
        if (source.IsTapped) source.Untap();
        if (_host is not null && !ReferenceEquals(source.AttachedTo, _host)) source.AttachTo(_host);
        if (Variant == Variant.Copy)
        {
            source = CopyOf(source);
            // A flip status is not copiable (CR 710.2, 707.2). The token can use its own printed flip instruction.
            if (print?.Layout == Layout.Flip && requested != print.Faces[0].Printed.Name)
                await ReachFace(source, print, requested!);
        }
        else if (!ReferenceEquals(Owner, You)) Game.Services.Effects.Register(ControlEffects.Gain(source, You));
        // CR 208.3a: a Vehicle or land may receive a P/T change while it is a creature.
        if (!source.IsEffectivelyCreature() && Steps(tree.Effect).OfType<EffectDef.ModifyPt>().Any(s => s.Who is Affected.ThisObject))
            TypeEffects.RegisterLandAnimation(Game.Services.Effects, source, null, 4, 4, false);
        SourceTraits = TraitsOf(source) with { IsSource = true, Mine = true };
        return source;
    }

    private async Task PlaceOccurrence(Permanent source)
    {
        if (_linkedCreature is { } linked)
        {
            var choice = ReferenceEquals(Owner, You) ? linked : Game.Place(Owner, "Grizzly Bears", Zones.ZoneType.Battlefield);
            if (!ReferenceEquals(choice, linked))
            {
                _linkedCreature = (Permanent)choice;
                _others.Add((_linkedCreature, TraitsOf(_linkedCreature) with { Mine = false }));
            }
            Game.Script(Owner).QueueChoice(_ => [choice]);
            await Game.EnterAsync(Owner, source);
        }
        else if (_host is not null && source.GetEffectiveSubtypes().Contains(CardSubtype.Aura))
        {
            Game.Services.Zones.PutNewObjectOntoBattlefield(source, Owner, auraEntry: AuraEntry.AttachedTo(_host));
            source.AttachedTo.Should().BeSameAs(_host, "the Aura enters attached to the legal host (CR 303.4f)");
        }
        else if (source is Creature { BaseToughness: <= 0 })
        {
            // CR 614.12, 704.5f, 707.2: use normal entry, including modular and other replacements.
            // A standing toughness bonus keeps both the donor and its fresh, counterless copy viable.
            foreach (var seat in new[] { Owner, You }.Distinct())
                Game.Services.Effects.Register(PtEffects.EmblemAnthem(seat, null, power: 0, toughness: 1));
            Game.Services.Zones.PutNewObjectOntoBattlefield(source, Owner);
        }
        else if (source.GetEffectiveSubtypes().Contains(CardSubtype.Siege))
        {
            // CR 310.11a: its controller chooses a protector as it enters, so the entry is awaited.
            await Game.Services.Zones.PutNewObjectOntoBattlefieldAsync(source, Owner,
                new ResolutionContext(Owner, null, Game.Context(Owner), []), Zones.ZoneType.None,
                entersTapped: false, auraEntry: null, onEntered: _ => { });
            source.Zone.Should().Be(Zones.ZoneType.Battlefield, "the Siege entered with its protector chosen");
        }
        else Game.Place(Owner, source);
    }

    private static bool TransformsByAMode(CardData.CardEntity card) =>
        card.Faces.Count > 0 && card.Faces[0].OracleText?.Contains("\n• Transform ", StringComparison.Ordinal) == true;

    private async Task ReachFace(Permanent source, CardDefinition print, string requested)
    {
        var controller = source.Controller!;
        var front = print.Faces[0].Printed;
        if (front.Subtypes.Contains(CardSubtype.Siege))
        {
            // CR 310.11b: removing the last defense counter triggers exile and the optional transformed cast.
            var defense = source.Counters.Count(CounterType.Defense);
            defense.Should().BePositive("the physical Siege enters with defense counters");
            Game.Script(controller).QueueYesNo(true);
            CountersService.Remove(source, CounterType.Defense, defense);
            await Game.ResolveAsync();
        }
        else if (DayboundNightbound.HasDaybound(source))
        {
            // CR 702.145: the ordinary transform instruction cannot turn a daybound permanent.
            Primitives.Transforming.Transform(new ResolutionContext(controller, null, Game.Context(controller), []), source);
            source.Name.Should().Be(front.Name);
            Game.Game.DayNight.BecomeNight();
        }
        else if (TransformsByAMode(_occurrence!.Card))
        {
            // The instruction is one mode of a triggered ability, which no frame of the pilot builds: the instruction itself is
            // done (CR 701.27a). The line under proof is on the face it turns to.
            Primitives.Transforming.Transform(new ResolutionContext(controller, null, Game.Context(controller), []), source);
            // The card built by its name that has no second face to turn to has no old activation to compare with.
            if (_cardName is not null && source.GetEffectiveName() == front.Name) BoundActivationCount = 0;
        }
        else
        {
            var frames = source.PrintedDefinition?.Faces[0].Abilities ?? default;
            var activated = frames.OfType<PrintedTransformCreatureFaces.PrintedActivation>()
                .FirstOrDefault(f => f.Ability.Effect is EffectDef.TransformSelf or EffectDef.TokenAndFlip);
            var tap = frames.OfType<PrintedTransformCreatureFaces.TapTransform>().FirstOrDefault();
            var end = frames.OfType<PrintedTransformCreatureFaces.EndStepTransform>().FirstOrDefault();
            if (activated?.Ability.Effect is EffectDef.TokenAndFlip token)
            {
                // The resolving ability creates the last creature itself (CR 608.2c).
                var count = controller.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsEffectivelyCreature());
                for (var i = count; i < token.Threshold - 1; i++)
                    Zoo.Make(new Traits { Mine = ReferenceEquals(controller, You) });
            }
            if (tap is not null)
            {
                var helper = Zoo.Make(new Traits { Mine = ReferenceEquals(controller, You) });
                Game.Script(controller).QueueFromPile(helper);
            }
            if (activated is not null || tap is not null)
            {
                var ability = source.Abilities.OfType<ActivatedAbility>().Single(a => a.Label == (activated?.Line ?? tap!.Line));
                if (activated?.Ability.Costs.OfType<CostDef.Mana>().SingleOrDefault() is { } mana)
                    Game.AddMana(controller, mana.Cost);
                (await Game.ActivateAsync(controller, ability)).Should().BeTrue("the printed face-changing ability can be paid");
                var original = controller.Zones.Battlefield.GetCards().ToHashSet();
                await Game.ResolveAsync();
                foreach (var created in controller.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => !original.Contains(p)))
                    _others.Add((created, TraitsOf(created) with { Mine = ReferenceEquals(created.Controller, You) }));
                Game.Script(controller).DiscardQueuedAnswers();
                if (source.IsTapped) source.Untap();
            }
            else if (end is not null)
            {
                Fx.GainLife(controller, end.Life);
                Game.SetTurn(controller);
                await Game.BeginStepAsync(StepStateType.End);
                await Game.ResolveAsync();
                Game.SetTurn(Active);
            }
            else if (print.Layout == Layout.Transform)
            {
                // The game proves the back-face activation. Use the transform action
                // to arrange its face when the front has no supported transform frame.
                Transforming.Transform(new ResolutionContext(controller, null, Game.Context(controller), []), source);
            }
        }

        if (source.Zone != Zones.ZoneType.Battlefield || source.GetEffectiveName() != requested)
        {
            // A legacy build with no transform state and no back-face activation
            // has no comparison route for this line.
            if (_cardName is not null && print.Layout == Layout.Transform && source.MdfcState is null
                && !source.PrintedAbilitiesOnFace(1).OfType<ActivatedAbility>().Any())
                BoundActivationCount = 0;
            throw new InvalidOperationException($"The battlefield object remains {source.GetEffectiveName()} ({source.Zone}); the printed {print.Layout} instruction did not present {requested}.");
        }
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
