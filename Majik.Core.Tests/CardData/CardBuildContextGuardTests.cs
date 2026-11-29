using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3654 stage 1 — the double-registration guard. A factory that declares
/// <c>Create(CardBuildContext)</c> is authoritative for its card: building it
/// through the deck path (factory plus the additive binder overlay) must
/// register exactly what the factory alone registers on every service, and
/// must not end up with a keyword or ability twice. A binder that registers
/// a second enters-tapped replacement, trigger, continuous effect or event
/// handler on top of the factory's own fails here.
/// </summary>
public sealed class CardBuildContextGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    public static TheoryData<string> ContextNames()
    {
        var data = new TheoryData<string>();
        foreach (var n in NamedCardFactory.ContextEntryPointNames) data.Add(n);
        return data;
    }

    [Fact]
    public void SomeFactoriesDeclareTheContextEntryPoint()
        => NamedCardFactory.ContextEntryPointNames.Should().NotBeEmpty();

    [Theory]
    [MemberData(nameof(ContextNames))]
    public void DeckBuild_RegistersExactlyWhatTheFactoryRegisters(string name)
    {
        Repo.GetByName(name).Should().NotBeNull($"{name} must be in the card data");

        var (direct, directServices) = Built(name, deckPath: false);
        var (deck, deckServices) = Built(name, deckPath: true);

        Counts(deckServices).Should().BeEquivalentTo(Counts(directServices),
            $"building {name} through the deck path must register exactly what its factory registers");

        Keywords(deck).Should().OnlyHaveUniqueItems($"{name} must not get a keyword twice");
        Keywords(direct).Except(Keywords(deck)).Should().BeEmpty($"{name} must keep its factory's keywords");

        var directMana = Abilities(direct).OfType<IManaAbility>().Count();
        var deckMana = Abilities(deck).OfType<IManaAbility>().Count();
        if (directMana > 0) deckMana.Should().Be(directMana, $"{name}'s factory gives its mana abilities; the binders must not add more");

        Abilities(deck).Count(a => a is not IManaAbility and not KeywordAbility)
            .Should().Be(Abilities(direct).Count(a => a is not IManaAbility and not KeywordAbility),
                $"{name}'s factory gives its abilities; the binders must not add more");
    }

    private static (ICard Card, GameServices Services) Built(string name, bool deckPath)
    {
        var owner = new Player("Alice");
        var services = GameServices.Scratch(() => new[] { owner });
        var card = deckPath
            ? DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
                services.Triggers, services.Zones, services.EventBus,
                routeThroughNamedFactories: true, services: services)
            : NamedCardFactory.TryCreate(name, new CardBuildContext(owner, Repo.GetByName(name), services))!;
        card.Should().NotBeNull();
        return (card, services);
    }

    private static object Counts(GameServices s) => new
    {
        Replacements = s.Replacements.Count,
        Triggers = s.Triggers.RegisteredCount,
        Effects = s.Effects.EffectCount,
        Handlers = ((EventBus)s.EventBus).HandlerCount,
    };

    private static IReadOnlyList<string> Keywords(ICard card)
        => card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword.ToLowerInvariant()).ToList();

    private static IReadOnlyList<object> Abilities(ICard card) => card.Abilities.Cast<object>().ToList();
}
