using System.Reflection;
using System.Reflection.Emit;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4415 — the class guard: every factory that registers into
/// <see cref="CastingRestrictions"/> does so on the build path a game uses.
/// The class is read from the compiled engine (a factory that calls an
/// <c>Add…</c> / <c>Set…</c> member, itself or through a lifecycle class), so a
/// new card joins it without being listed. A permanent is cast in a real game
/// and must hold a restriction while it is on the battlefield; that it lifts it
/// again is <c>CardBuildContextGuardTests</c>' job, which every context-built
/// factory is in. The only other ways in are the two lists below. #4441: a
/// simulated copy of the game (the bot's search) holds the same restrictions,
/// and lifts and makes them as the copy's permanent leaves and returns
/// (<c>CardBuildContext.RestrictCastingWhileOnBattlefield</c>).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CastingRestrictionWiringGuardTests
{
    /// <summary>The restriction is put on by a spell or ability as it
    /// resolves. Each has a real-game test, or is refused as not playable.</summary>
    private static readonly string[] AsItResolves =
    [
        "Hope of Ghirapur",       // NamedSpellBlockInAGameTests
        "Irencrag Feat",          // refused
        "Mistrise Village",       // "your next spell can't be countered": restricts no cast
        "Orim's Chant",           // CastingRestrictionsInAGameTests
        "Ranger-Captain of Eos",  // CastingRestrictionsInAGameTests
        "Reflector Mage",         // NamedSpellBlockInAGameTests
        "Render Silent",          // CastingRestrictionsInAGameTests
        "Veil of Summer",         // refused
    ];

    /// <summary>Known not to register in a game, with the open item. Only shrinks.</summary>
    private static readonly Dictionary<string, int> NotYetWired = new()
    {
        ["Archon of Emeria"] = 4108,
    };

    private static readonly IReadOnlyList<string> Class = RegisteringCards();

    public static TheoryData<string> Permanents()
    {
        var data = new TheoryData<string>();
        foreach (var name in Class.Except(AsItResolves).Except(NotYetWired.Keys)) data.Add(name);
        return data;
    }

    [Fact]
    public void TheScan_FindsTheClass_AndTheListsAreNotStale()
    {
        Class.Should().Contain(["Teferi, Time Raveler", "Meddling Mage", "Void Winnower", "Grafdigger's Cage"],
            "a direct call and a call through a lifecycle class are both found");
        AsItResolves.Except(Class).Should().BeEmpty("a card that no longer registers leaves the list");
        NotYetWired.Keys.Except(Class).Should().BeEmpty("a card that no longer registers leaves the list");
        foreach (var refused in new[] { "Irencrag Feat", "Veil of Summer" })
            CardImplementation.IsPlayable(refused, out _).Should().BeFalse($"{refused} has no real-game proof");
    }

    [Theory]
    [MemberData(nameof(Permanents))]
    public async Task APermanentThatRegistersARestriction_HoldsOneWhileOnTheBattlefield(string name)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name], Battlefield:
            [
                "Plains", "Plains", "Plains", "Forest", "Forest", "Mountain", "Mountain", "Island", "Island",
                "Swamp", "Swamp", "Wastes", "Wastes", "Wastes",
            ]),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, name);
        int? before = null, after = null;
        (int Held, int Left, int Returned)? inCopy = null;
        int? liveAfterCopy = null;

        await t.RunAsync(_ =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (card.Zone == ZoneType.Hand && before is null)
            {
                before = CastingRestrictions.RegistrationCount;
                return LiveTable.Cast(card);
            }
            if (card.Zone == ZoneType.Battlefield && after is null)
            {
                after = CastingRestrictions.RegistrationCount;
                inCopy = InACopy(t, card);
                liveAfterCopy = CastingRestrictions.RegistrationCount;
            }
            return null;
        });

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Battlefield, $"{name} was cast; a card of this class that is not a permanent goes in {nameof(AsItResolves)}");
        before.Should().Be(0);
        after.Should().BeGreaterThan(0, $"{name} registers its casting restriction on the build path a game uses");
        inCopy!.Value.Held.Should().Be(after!.Value, "a copy of the game holds them");
        inCopy.Value.Left.Should().Be(0, $"{name} registers with RestrictCastingWhileOnBattlefield, so a copy lifts them as it leaves");
        // Meddling Mage chooses its name as it enters (CR 614.12) and loses it as it leaves: this bare move chooses none.
        if (name != "Meddling Mage") inCopy.Value.Returned.Should().Be(after.Value, "and makes them as it returns");
        liveAfterCopy.Should().Be(after, "the copy's moves are the copy's");
    }

    /// <summary>The restrictions held in a copy of the game: as copied, after
    /// the copy of <paramref name="card"/> dies, and after it returns.</summary>
    private static (int Held, int Left, int Returned) InACopy(LiveTable t, Majik.Core.Cards.ICard card)
    {
        var sandbox = Majik.Core.Simulation.SandboxGame.From([t.Alice, t.Bob], new Majik.Core.Random.GameRandom(1),
            _ => Simulation.SimulatedGamesKeepCastingRestrictionsTests.AsksOnce.Make(null));
        var copy = sandbox.State.CardMap[card.InstanceId];
        var zones = sandbox.Services.Services.Zones;
        using var scope = CastingRestrictions.PushScope(sandbox.State.Players[0].SimCastingRestrictions!);
        var held = CastingRestrictions.RegistrationCount;
        zones.MoveCardTo(copy, ZoneType.Graveyard);
        var left = CastingRestrictions.RegistrationCount;
        zones.MoveCardTo(copy, ZoneType.Battlefield);
        return (held, left, CastingRestrictions.RegistrationCount);
    }

    /// <summary>The names of every factory that registers a restriction.</summary>
    private static IReadOnlyList<string> RegisteringCards()
    {
        var registrars = typeof(CastingRestrictions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.StartsWith("Add", StringComparison.Ordinal) || m.Name.StartsWith("SetMax", StringComparison.Ordinal))
            .Select(m => m.MetadataToken)
            .ToHashSet();

        // What each top-level type (closures included) calls.
        var calls = typeof(CastingRestrictions).Assembly.GetTypes()
            .Where(t => Outermost(t) != typeof(CastingRestrictions))
            .GroupBy(Outermost)
            .ToDictionary(g => g.Key, g => g.SelectMany(Calls).ToList());

        var direct = calls.Where(c => c.Value.Any(m => m.DeclaringType == typeof(CastingRestrictions) && registrars.Contains(m.MetadataToken)))
            .Select(c => c.Key).ToHashSet();
        var lifecycles = direct.Where(t => !IsFactory(t)).ToHashSet();
        var factories = calls.Keys.Where(IsFactory)
            .Where(t => direct.Contains(t) || calls[t].Any(m => m.DeclaringType is { } d && lifecycles.Contains(Outermost(d))))
            .ToList();

        var unreached = lifecycles.Where(l => !factories.Any(f => calls[f].Any(m => m.DeclaringType is { } d && Outermost(d) == l)));
        unreached.Should().BeEmpty("a restriction registered from anywhere else needs its own guard");

        return factories.SelectMany(t => t.GetCustomAttributes<CardNameAttribute>())
            .Select(a => a.Name).Order(StringComparer.Ordinal).ToList();

        static bool IsFactory(Type t) => t.GetCustomAttributes<CardNameAttribute>().Any();
        static Type Outermost(Type t) => t.DeclaringType is { } d ? Outermost(d) : t;
    }

    private static IEnumerable<MethodBase> Calls(Type type)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il is null) continue;
            // Instruction by instruction: a byte that only looks like a call
            // (inside another operand, a method token included) is not one.
            for (var i = 0; i < il.Length;)
            {
                var code = il[i] == 0xFE && i + 1 < il.Length ? Il.TwoByte[il[i + 1]] : Il.OneByte[il[i]];
                if (code is not { } op) break; // not an instruction: stop reading this body
                var operand = i + op.Size;
                i = operand + OperandSize(op, il, operand);
                if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Newobj) continue;
                MethodBase? target = null;
                try
                {
                    target = method.Module.ResolveMethod(BitConverter.ToInt32(il, operand),
                        type.IsGenericType ? type.GetGenericArguments() : null,
                        method.IsGenericMethod ? method.GetGenericArguments() : null);
                }
                catch (ArgumentException) { }
                catch (BadImageFormatException) { }
                if (target is not null) yield return target;
            }
        }
    }

    /// <summary>The instruction tables, in a class of their own so they exist
    /// before the scan a static field of the test class starts.</summary>
    private static class Il
    {
        public static readonly OpCode?[] OneByte = CodeTable(twoByte: false);
        public static readonly OpCode?[] TwoByte = CodeTable(twoByte: true);
    }

    private static OpCode?[] CodeTable(bool twoByte)
    {
        var table = new OpCode?[256];
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op || (op.Size == 2) != twoByte) continue;
            table[(byte)op.Value] = op;
        }
        return table;
    }

    private static int OperandSize(OpCode op, byte[] il, int operand) => op.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, operand),
        _ => 4,
    };
}
