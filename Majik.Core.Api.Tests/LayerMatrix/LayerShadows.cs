using System.Reflection;
using Majik.Core.Game;
using Majik.TestSupport;
using Xunit.Sdk;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4587 — the shadow mode in the layer matrix: inside a <see cref="Run"/>, every
/// game <c>LiveTable</c> builds on this flow has a <see cref="LayerShadow"/> in its
/// <see cref="GameOptions.Observers"/>.
/// </summary>
internal static class LayerShadows
{
    private static readonly AsyncLocal<Run?> Current = new();

    internal sealed class Run
    {
        private readonly List<LayerShadow> _shadows = new();

        public Func<Majik.Core.Layers.ObjectCharacteristics, Majik.Core.Layers.ObjectCharacteristics>? Plant { get; init; }

        public IReadOnlyList<LayerShadow> Shadows => _shadows;

        public LayerShadow Add()
        {
            var shadow = new LayerShadow { Plant = Plant };
            _shadows.Add(shadow);
            return shadow;
        }

        /// <summary>Compares each game once more as it was left, and gives every difference found.</summary>
        public IReadOnlyDictionary<(string EffectClass, string Characteristic), LayerShadow.Difference> Finish()
        {
            var found = new Dictionary<(string, string), LayerShadow.Difference>();
            foreach (var shadow in _shadows)
            {
                shadow.Check();
                foreach (var (key, difference) in shadow.Found) found.TryAdd(key, difference);
            }
            return found;
        }
    }

    /// <summary>Shadows the games built on this flow from now until <see cref="End"/>.</summary>
    public static Run Begin(Func<Majik.Core.Layers.ObjectCharacteristics, Majik.Core.Layers.ObjectCharacteristics>? plant = null) =>
        Current.Value = new Run { Plant = plant };

    public static void End() => Current.Value = null;

    public static IReadOnlyList<IGameObserver> ForNewGame() => Current.Value is { } run ? [run.Add()] : [];

    /// <summary>The matrix's verdict on a run: a difference the baseline does not list fails.</summary>
    public static void Verify(Run run)
    {
        var unlisted = LayerShadowBaseline.Unlisted(run.Finish());
        if (unlisted.Count == 0) return;
        throw new XunitException(
            $"The layer engine and the legacy layer system differ (#4587); {LayerShadowBaseline.Table} only falls:"
            + Environment.NewLine + string.Join(Environment.NewLine, unlisted));
    }
}

/// <summary>#4587 — every game of the class's tests is shadowed, and an unlisted difference fails the test.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class LayerShadowedAttribute : BeforeAfterTestAttribute
{
    private static readonly AsyncLocal<LayerShadows.Run?> Test = new();

    public override void Before(MethodInfo methodUnderTest) => Test.Value = LayerShadows.Begin();

    public override void After(MethodInfo methodUnderTest)
    {
        var run = Test.Value;
        Test.Value = null;
        LayerShadows.End();
        if (run is not null) LayerShadows.Verify(run);
    }
}
