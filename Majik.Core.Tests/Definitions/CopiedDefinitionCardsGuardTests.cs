using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// #3703, CR 707.2 — a copy has every ability of what it copies. For each permanent card that is a
/// definition, each frame of its face is on a token that is a copy of it (also with the effect's own
/// exceptions) and on a permanent that becomes a copy of it, bound to the copy. A kind of frame this
/// guard has no case for fails it, so a new frame cannot be added without saying how a copy shows it;
/// a frame whose materialization makes nothing on a copy fails it too.
/// </summary>
[Trait("Category", "Guard")]
public class CopiedDefinitionCardsGuardTests
{
    private static readonly CardType[] PermanentTypes =
        [CardType.Creature, CardType.Artifact, CardType.Enchantment, CardType.Land, CardType.Planeswalker];

    [Fact]
    public void EveryFrameOfEveryDefinitionCard_IsOnItsTokenCopy_AndOnAPermanentThatBecomesItsCopy()
    {
        var names = NamedCardFactory.GeneratedDefinitionNames
            .Where(n => PermanentTypes.Contains(NamedCardFactory.DefinitionOf(n)!.Faces[0].Printed.Types[0]))
            .ToList();
        names.Should().NotBeEmpty("a guard over no card proves nothing");
        var frameKinds = new HashSet<Type>();

        foreach (var name in names)
        {
            var definition = NamedCardFactory.DefinitionOf(name)!;
            var frames = definition.Faces[0].Abilities.OfType<FrameDef>().ToList();
            foreach (var frame in frames) frameKinds.Add(frame.GetType());

            // A token that's a copy.
            foreach (var except in new CopyExceptions?[] { null, new CopyExceptions(Name: "Renamed") })
            {
                var game = new TestGame();
                var source = (Permanent)game.Place(game.Alice, name);
                var before = game.Services.Replacements.Count;
                var token = TokenFactory.CreateCopies(source, game.Alice, 1, game.Services.Zones, except).Single();
                Observe($"{name}, token copy", frames, token, game.Services.Replacements.Count - before);
                token.Definition.Should().BeSameAs(definition, $"{name}: built as the card is built");
            }

            // A permanent that becomes a copy (and one that enters as one: the same call).
            {
                var game = new TestGame();
                var source = (Permanent)game.Place(game.Alice, name);
                var target = (Permanent)game.Place(game.Alice, "Grizzly Bears");
                var before = game.Services.Replacements.Count;
                CopyEffects.RegisterCopy(game.Services.Effects, target, source);
                game.Services.Effects.SyncAbilityGrants();
                Observe($"{name}, becomes a copy", frames, target, game.Services.Replacements.Count - before);
            }
        }

        frameKinds.Should().Contain(typeof(ActivatedAbilityDef)).And.Contain(typeof(AsEntersChoiceDef),
            "the guard reaches every kind of frame the pilot has");
    }

    private static void Observe(string what, IReadOnlyList<FrameDef> frames, Permanent copy, int replacementsMade)
    {
        var expectedReplacements = 0;
        foreach (var frame in frames)
        {
            switch (frame)
            {
                case ActivatedAbilityDef activated:
                    copy.Abilities.OfType<ActivatedAbility>()
                        .Count(a => ReferenceEquals(a.Definition, activated) && ReferenceEquals(a.Source, copy))
                        .Should().BeGreaterThanOrEqualTo(1, $"{what}: the activated ability is the copy's own");
                    break;
                case AsEntersChoiceDef:
                    expectedReplacements++;
                    break;
                default:
                    Assert.Fail($"{what}: {frame.GetType().Name} has no case in this guard: say how a copy shows it.");
                    break;
            }
        }

        replacementsMade.Should().Be(expectedReplacements, $"{what}: the replacements its frames make, and no other");
    }
}
