using System.Collections;
using System.Reflection;
using Majik.Bot.Decks;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Measures text a factory wires only in a <c>Create</c> overload no game calls
/// (class of #3654). Every <c>Create(Player, …)</c> overload of a named factory
/// is called with a real game's services, the card is put onto the battlefield,
/// and what that build gave the card and the game is compared with what the
/// deck route gives them. What the overload adds and the deck route does not is
/// text a deck-built card lacks.
/// </summary>
internal static class UncalledOverloadScan
{
    internal sealed record Loss(string Factory, string Card, IReadOnlyList<string> Missing);
    internal sealed record ServiceRow(string Key, string Service, string Route, string Decks, string Deficits);

    private static readonly MethodInfo SelectBuild = typeof(DeckCardBuilder)
        .GetMethod("SelectBuild", BindingFlags.Static | BindingFlags.NonPublic)!;

    internal static IReadOnlyList<ServiceRow> ServiceInventory()
    {
        var repo = EmbeddedCardRepository.Shared;
        var options = new GameOptions();
        var factories = Factories().SelectMany(factory => factory.GetCustomAttributes<CardNameAttribute>()
            .Select(attribute => (factory, attribute))).ToLookup(pair => pair.attribute.Name, StringComparer.Ordinal);
        var deckNames = BotDeckCatalog.AllArchetypes.SelectMany(deck => BotDeckCatalog.Get(deck)
                .Concat(BotDeckCatalog.GetSideboard(deck)).Select(name => (Name: repo.GetByName(name)!.Name, Deck: deck)))
            .ToLookup(entry => entry.Name, entry => entry.Deck, StringComparer.Ordinal);

        var selected = repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Select(card => SelectedBuild(repo.GetByName(card.Name)!, repo, options.LandsBuiltFromText))
            .Where(build => build.Route is "Factory" or "FrontFactory")
            .GroupBy(build => build.Key, StringComparer.Ordinal);

        var inventory = new List<ServiceRow>();
        foreach (var builds in selected.OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var key = builds.Key;
            foreach (var (factory, attribute) in factories[key])
            {
                var overloads = Overloads(factory).ToList();
                var suppliesEffects = overloads.Any(method => method.IsPublic && method.GetParameters() is [_, var effects]
                    && effects.ParameterType == typeof(ContinuousEffectsService));
                var services = ServiceKeys(key, factory, suppliesEffects).ToList();
                if (services.Count == 0) continue;

                var dispatch = suppliesEffects ? "effects" : "owner/name/args";
                var routes = Join(builds.Select(build => $"{build.Route}:{dispatch}"));
                var decks = Join(builds.SelectMany(build => deckNames[build.PrintedName]));
                var deckName = builds.Select(build => build.PrintedName).Order(StringComparer.Ordinal).First();
                var deficits = Join(Measure(attribute, overloads, deckName, includeAllServices: true));
                inventory.AddRange(services.Select(service => new ServiceRow(key, service.Service, routes, decks, deficits)));
            }
        }
        return inventory.OrderBy(row => row.Key, StringComparer.Ordinal).ThenBy(row => row.Service, StringComparer.Ordinal).ToList();
    }

    private static string Join(IEnumerable<string> values) =>
        string.Join(" | ", values.Distinct().Order(StringComparer.Ordinal)) is { Length: > 0 } joined ? joined : "-";

    private static (string Key, string Route, string PrintedName) SelectedBuild(
        CardEntity entity, ICardRepository repo, IReadOnlySet<string> landsFromText)
    {
        // Use the live selector so front faces and lands follow deck routing.
        var shell = DeckCardShellBuilder.Build(entity);
        var selection = SelectBuild.Invoke(null, [shell, entity, repo, true, true, landsFromText])!;
        var type = selection.GetType();
        return ((string)type.GetProperty("Name")!.GetValue(selection)!,
            type.GetProperty("Route")!.GetValue(selection)!.ToString()!, entity.Name);
    }

    // The signature also exposes dependencies captured by a later-running ability,
    // even when supplying a service does not change the card's registration counts.
    internal static IEnumerable<(string Key, string Service)> ServiceKeys(string key, Type factory, bool suppliesEffects) =>
        Overloads(factory).SelectMany(method => method.GetParameters().Skip(1))
            .Select(parameter => parameter.ParameterType)
            .Where(type => !suppliesEffects || type != typeof(ContinuousEffectsService))
            .Select(ServiceType)
            .Where(ServiceTypes.Contains)
            .Distinct()
            .Select(service => (key, service == typeof(Func<IReadOnlyList<Player>>) ? nameof(GameServices.Players) : service.Name));

    private static Type ServiceType(Type parameter)
    {
        // An accessor can defer the service lookup until an ability runs.
        if (parameter.IsGenericType && parameter.GetGenericTypeDefinition() == typeof(Func<>)
            && !ServiceTypes.Contains(parameter))
            parameter = parameter.GetGenericArguments()[0];
        return typeof(IEventBus).IsAssignableFrom(parameter) ? typeof(IEventBus) : parameter;
    }

    private static readonly PropertyInfo[] GameServiceProperties = typeof(GameServices).GetProperties();

    private static readonly HashSet<Type> ServiceTypes =
    [
        .. GameServiceProperties.Select(property => property.PropertyType),
        typeof(TurnManager), typeof(GameRandom), typeof(GameServices),
    ];

    internal static IEnumerable<Type> Factories() =>
        typeof(NamedCardFactory).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes<CardNameAttribute>().Any())
            .OrderBy(t => t.Name, StringComparer.Ordinal);

    /// <summary>Every <c>Create</c> overload that starts with the owner.</summary>
    private static IEnumerable<MethodInfo> Overloads(Type factory) =>
        factory.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == "Create" && !m.IsGenericMethodDefinition && typeof(ICard).IsAssignableFrom(m.ReturnType)
                        && m.GetParameters() is { Length: > 0 } ps && ps[0].ParameterType == typeof(Player));

    internal static List<Loss> Run()
    {
        var losses = new List<Loss>();
        foreach (var factory in Factories())
        {
            var overloads = Overloads(factory).ToList();
            if (overloads.Count == 0) continue;
            foreach (var attribute in factory.GetCustomAttributes<CardNameAttribute>().OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                var missing = Missing(attribute, overloads);
                if (missing.Count > 0) losses.Add(new Loss(factory.Name, attribute.Name, missing));
            }
        }
        return losses;
    }

    private static List<string> Missing(CardNameAttribute attribute, List<MethodInfo> overloads)
    {
        var name = attribute.Name;
        if (EmbeddedCardRepository.Shared.GetByName(name) is not { } entity) return [];
        // A land is built from its text unless a definition builds it (#3981);
        // LandRouteClassTests proves every printed line of such a land.
        if (BuiltFromText(name, entity)) return [];
        return Measure(attribute, overloads, name);
    }

    private static List<string> Measure(CardNameAttribute attribute, List<MethodInfo> overloads, string deckName,
        bool includeAllServices = false)
    {
        var deck = Weigh(game => game.Game.CreateCard(game.Alice, deckName));
        var missing = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var overload in overloads)
        {
            Weight full;
            try
            {
                full = Weigh(game => (ICard)overload.Invoke(null, Arguments(overload, game, attribute, includeAllServices))!);
            }
            catch (TargetInvocationException)
            {
                // An overload that refuses what a game can give it (a test seam
                // with a required value) builds nothing to compare.
                continue;
            }
            foreach (var (key, count) in full.Carries)
            {
                // WhileOnBattlefield does from the card's own zone what a
                // factory's enters/leaves listener does from the move event.
                if (deck.WiresFromItsZone && key == "handler:CardMovedEvent") continue;
                var short_ = count - deck.Carries.GetValueOrDefault(key);
                if (short_ > 0 && short_ > missing.GetValueOrDefault(key)) missing[key] = short_;
            }
        }
        return missing.Select(kv => kv.Value == 1 ? kv.Key : $"{kv.Key}x{kv.Value}").ToList();
    }

    private static bool BuiltFromText(string name, CardEntity entity) =>
        TypeLineParser.Parse(entity.TypeLine.Split(" // ")[0]).Types.Contains(CardType.Land)
        && !LandsBuiltByDefinition.Names.Contains(name)
        && !NamedCardFactory.ContextEntryPointNames.Contains(name);

    private static object?[] Arguments(MethodInfo overload, TestGame game, CardNameAttribute attribute,
        bool includeAllServices)
    {
        var services = game.Services;
        // The older loss table controls cast eligibility. Keep its existing probe
        // inputs while the service inventory records deficits with the full context.
        object?[] offered = includeAllServices
            ? [.. GameServiceProperties.Select(property => property.GetValue(services)), services, GameRandomRegistry.Get(game.Alice)]
            :
        [
            services.Effects, services.Replacements, services.Triggers, services.EventBus, services.Zones,
            services.Stack, services.Players, services.LandDrops, services,
        ];
        var args = new List<object?> { game.Alice };
        foreach (var p in overload.GetParameters().Skip(1))
        {
            var type = p.ParameterType;
            if ((!includeAllServices || ServiceTypes.Contains(ServiceType(type)))
                && offered.FirstOrDefault(type.IsInstanceOfType) is { } service) args.Add(service);
            else if (includeAllServices && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Func<>)
                && GameServiceProperties.FirstOrDefault(property => property.PropertyType == type.GetGenericArguments()[0]) is { } getter)
                args.Add(getter.GetMethod!.CreateDelegate(type, services));
            else if (p.ParameterType == typeof(string)) args.Add(attribute.Name);
            else if (p.ParameterType == typeof(string[])) args.Add(new[] { attribute.Name }.Concat(attribute.Args).ToArray());
            else if (p.HasDefaultValue) args.Add(p.DefaultValue);
            else args.Add(p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null);
        }
        return args.ToArray();
    }

    /// <summary>Build a card in a fresh game, bring it onto the battlefield (into
    /// hand when it is not a permanent) and list what the card and the game now
    /// carry.</summary>
    private static Weight Weigh(Func<TestGame, ICard> build)
    {
        using var game = new TestGame();
        var card = build(game);
        if (card is Permanent) game.Enter(game.Alice, card);
        else game.Place(game.Alice, card, ZoneType.Hand);

        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string key, int count = 1)
        {
            if (count > 0) found[key] = found.GetValueOrDefault(key) + count;
        }

        var services = game.Services;
        foreach (var ability in card.Abilities)
        {
            Add("ability:" + ability switch
            {
                KeywordAbility keyword => "keyword " + keyword.Keyword.ToLowerInvariant(),
                _ => ability.GetType().Name,
            });
        }
        foreach (var e in services.Replacements.All) Add("replacement:" + e.GetType().Name);
        foreach (var e in Field<IEnumerable>(services.Effects, "_effects")) Add("effect:" + e.GetType().Name);
        foreach (var trigger in Field<IEnumerable>(services.Triggers, "_abilities").Cast<ITriggeredAbility>())
        {
            // A trigger the game holds that is not printed on the card (a
            // delayed trigger, one a factory made for itself).
            if (!card.Abilities.Contains(trigger as IAbility)) Add("trigger:off-card");
        }
        var bus = (EventBus)services.EventBus;
        foreach (var field in new[] { "_syncHandlers", "_asyncHandlers" })
        {
            foreach (DictionaryEntry entry in (IDictionary)Field<object>(bus, field))
            {
                Add("handler:" + ((Type)entry.Key).Name, ((ICollection)entry.Value!).Count);
            }
        }
        Add("attack-restriction", services.AttackRestrictions.Active.Count);
        Add("casting-restriction", CastingRestrictions.RegistrationCount);
        Add("activation-restriction", ActivatedAbilityRestrictions.RestrictionCount);
        Add("trigger-suppression", services.Triggers.SourceSuppressionCount);
        return new Weight(found, card is Card { BattlefieldRegistrationCount: > 0 });
    }

    /// <param name="Carries">What the card and the game carry, by kind.</param>
    /// <param name="WiresFromItsZone">The card makes registrations from its own
    /// zone (<c>CardBuildContext.WhileOnBattlefield</c>).</param>
    private sealed record Weight(Dictionary<string, int> Carries, bool WiresFromItsZone);

    private static T Field<T>(object owner, string name) =>
        (T)(owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"{owner.GetType().Name}.{name} is gone: update the scan"))
            .GetValue(owner)!;
}
