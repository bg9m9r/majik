using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Zones;

namespace Majik.TestSupport;

/// <summary>
/// #4584 — the layer engine's view of a live game beside what the legacy layer
/// system answers, for the tests of the legacy adapter and the timing of
/// <see cref="LayerEngine.Compute"/> on the gate's boards. The shadow mode of
/// structural step 6.5 (#4587) replaces it with an observer and a baseline.
/// </summary>
public static class LayerViewAgainstLegacy
{
    /// <summary>One characteristic of one battlefield permanent that the two answer differently.</summary>
    public sealed record Difference(string Characteristic, string Object, string View, string Legacy)
    {
        public override string ToString() => $"{Object}: {Characteristic} is {View} in the view, {Legacy} in the legacy system";
    }

    /// <summary>The view of <paramref name="game"/> as it is now, through the legacy adapter.</summary>
    public static CharacteristicsView ViewOf(Game game) => LegacyBoard.Capture(game).Compute();

    /// <summary>
    /// Name, mana cost, types, subtypes, supertypes, colours, keywords, power and
    /// toughness, and controller of every permanent on the battlefield, as
    /// <paramref name="view"/> has them and as <see cref="ContinuousEffectsService"/>
    /// answers. A permanent the view does not hold is a difference too.
    /// </summary>
    public static IReadOnlyList<Difference> Compare(Game game, CharacteristicsView view)
    {
        var layers = game.Services.Effects;
        var found = new List<Difference>();
        foreach (var player in game.Players)
        {
            foreach (var card in player.Zones.GetZone(ZoneType.Battlefield).CardsView)
            {
                if (card is not Permanent permanent) continue;
                if (!view.TryGet(permanent.Ref, out var now) || now is null)
                {
                    found.Add(new Difference("object", permanent.Name, "absent", "present"));
                    continue;
                }

                var legacy = layers.Compute(permanent);
                void Check(string characteristic, string inView, string inLegacy)
                {
                    if (!string.Equals(inView, inLegacy, StringComparison.Ordinal))
                        found.Add(new Difference(characteristic, permanent.Name, inView, inLegacy));
                }

                Check("name", now.Name, legacy.Name);
                Check("mana cost", now.ManaCost, legacy.ManaCost);
                Check("types", Sorted(now.Types), Sorted(legacy.Types));
                Check("subtypes", Sorted(now.Subtypes), Sorted(legacy.Subtypes));
                Check("supertypes", Sorted(now.Supertypes), Sorted(legacy.Supertypes));
                Check("colours", Sorted(now.Colors), Sorted(legacy.Colors));
                Check("keywords", Sorted(now.Keywords.Select(k => k.ToLowerInvariant())), Sorted(legacy.Keywords.Select(k => k.ToLowerInvariant())));
                // CR 208.3: only a creature has a power and toughness.
                var legacyNumbers = legacy is CreatureCharacteristics creature && legacy.Types.Contains(CardType.Creature)
                    ? $"{creature.Power}/{creature.Toughness}"
                    : "none";
                Check("power and toughness", now.Power is null && now.Toughness is null ? "none" : $"{now.Power}/{now.Toughness}", legacyNumbers);
                Check("controller", now.Controller.Id.ToString(), layers.EffectiveController(permanent).Id.ToString());
            }
        }
        return found;
    }

    private static string Sorted<T>(IEnumerable<T> values) =>
        string.Join(",", values.Select(v => v!.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}
