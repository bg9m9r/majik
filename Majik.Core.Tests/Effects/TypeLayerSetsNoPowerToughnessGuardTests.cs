using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Effects;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4131 review B2 / CR 613.4b — an effect that makes a permanent a creature
/// with a set power and toughness sets them in layer 7b, not in the layer that
/// grants the creature type. A layer-4 effect that writes P/T on the creature
/// row loses it when the row is a non-creature row that the service upgrades
/// (Blinkmoth Nexus became a 0/0 and died to CR 704.5f). This scans the IL of
/// every concrete <see cref="ContinuousEffect"/> in Majik.Core whose layer is
/// <see cref="Layer.Type"/> for a write of power or toughness.
/// </summary>
[Trait("Category", "Guard")]
public class TypeLayerSetsNoPowerToughnessGuardTests
{
    private static readonly MethodInfo[] Setters =
    [
        typeof(CreatureCharacteristics).GetProperty(nameof(CreatureCharacteristics.Power))!.SetMethod!,
        typeof(CreatureCharacteristics).GetProperty(nameof(CreatureCharacteristics.Toughness))!.SetMethod!,
    ];

    public static IEnumerable<Type> TypeLayerEffects() =>
        typeof(ContinuousEffect).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ContinuousEffect).IsAssignableFrom(t))
            .Where(t =>
            {
                try { return ((ContinuousEffect)RuntimeHelpers.GetUninitializedObject(t)).Layer == Layer.Type; }
                catch { return false; }
            });

    [Fact]
    public void TheScan_FindsTheTypeLayerEffects() => TypeLayerEffects().Count().Should().BeGreaterThan(10,
        "the factories' own classes are left (#4591); the engine's are data, which can set no P/T (#4589)");

    [Fact]
    public void NoTypeLayerEffect_SetsPowerOrToughness()
    {
        var offenders = TypeLayerEffects()
            .Where(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Any(m => WritesPowerOrToughness(m)))
            .Select(t => t.FullName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        offenders.Should().BeEmpty("a set P/T belongs to layer 7b (CR 613.4b): register a set-base companion");
    }

    /// <summary>The IL scan proves itself: a type written to set P/T in its
    /// own Apply is caught.</summary>
    [Fact]
    public void TheScan_CatchesAWrite() =>
        typeof(Mutant).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Any(WritesPowerOrToughness).Should().BeTrue();

    private sealed class Mutant
    {
        public void Apply(CreatureCharacteristics c) => c.Power = 1;
    }

    private static bool WritesPowerOrToughness(MethodInfo m)
    {
        // Instruction by instruction (#4856): never byte by byte.
        foreach (var (code, token) in Majik.TestSupport.CompiledCode.Instructions(m))
        {
            if (code != OpCodes.Call && code != OpCodes.Callvirt) continue;
            try
            {
                var target = m.Module.ResolveMethod(token, m.DeclaringType?.GetGenericArguments(), m.GetGenericArguments());
                if (Setters.Any(s => s.MetadataToken == target?.MetadataToken && s.Module == target.Module)) return true;
            }
            catch (ArgumentException) { }
            catch (BadImageFormatException) { }
        }
        return false;
    }
}
