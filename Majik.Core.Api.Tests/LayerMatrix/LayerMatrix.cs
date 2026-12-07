using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Xunit.Sdk;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 — the CR 613 layer test matrix (structural review, umbrella
/// <c>docs/superpowers/specs/2026-12-07-engine-structural-review.md</c> section 2.3):
/// every row is a real game through <see cref="GameFacade"/>, cards in real
/// zones, effects made by casting and resolving. Each test states the rules'
/// answer. Where today's engine gives another answer the assertions are
/// wrapped in <see cref="ExpectedFailure.Because"/>, mapped to an issue: the
/// test passes while the engine is wrong and fails the day it becomes right,
/// so the list of expected failures only shrinks.
/// </summary>
internal static class ExpectedFailure
{
    /// <summary>
    /// Runs <paramref name="ruleAnswer"/>, the rules' answer. While it fails
    /// (issue <paramref name="issue"/> open) the test passes; once it passes,
    /// the test fails and asks for the marker to be removed.
    /// </summary>
    public static void Because(int issue, Action ruleAnswer)
    {
        try
        {
            ruleAnswer();
        }
        catch (XunitException)
        {
            // An assertion failed: still wrong today, as recorded in #issue. Only
            // assertion failures count; anything else (a null snapshot because a
            // setup step never ran, a bad cast) escapes and fails the test, so a
            // marker cannot pass vacuously.
            return;
        }
        throw new XunitException(
            $"Expected failure bg9m9r/majik#{issue} now passes: remove the ExpectedFailure marker from this test " +
            $"(the list only shrinks) and update #{issue}.");
    }
}

/// <summary>The issues the expected failures map to.</summary>
internal static class LayerIssues
{
    /// <summary>Deck-built Magus of the Moon / Leyline of the Guildpact wire no effect (not migrated to the build context).</summary>
    public const int MagusAndLeylineNotWired = 3654;
    /// <summary>Dress Down does nothing in a real game.</summary>
    public const int DressDownDoesNothing = 3773;
    /// <summary>Triggered abilities granted by a static ability never fire (Kataki).</summary>
    public const int GrantedTriggersNeverFire = 4034;
    /// <summary>Copies do not copy name or supertypes/subtypes (CR 707.2).</summary>
    public const int CopyNameAndTypes = 3960;
    /// <summary>"Creature" selectors use the C# class, so animated lands are missed.</summary>
    public const int CreatureByClass = 4317;
    // Filed by #4466.
    /// <summary>No CR 613.8a dependency order (Blood Moon + Urborg).</summary>
    public const int Dependency = 4479;
    /// <summary>Blood Moon misses Dryad Arbor.</summary>
    public const int DryadArborBloodMoon = 4480;
    /// <summary>"All creature types" from an effect is not seen by creature-type checks.</summary>
    public const int AllCreatureTypesFromAnEffect = 4481;
    /// <summary>Tezzeret's later set-base never reaches an animated manland (not offered as an artifact).</summary>
    public const int SetBaseTimestamp = 4482;
    /// <summary>Copy effects keep the copier's creature-ness and drop their exceptions.</summary>
    public const int CopyExceptions = 4483;
    /// <summary>"Loses all abilities" misses animated permanents (stripped set is the Creature class).</summary>
    public const int StrippedSetIsCreatureClassOnly = 4484;
    /// <summary>An uncrewed Vehicle is a creature in a real game.</summary>
    public const int UncrewedVehicleIsACreature = 4056;
}

internal static class Look
{
    /// <summary>The card as Alice's client sees it, in whatever zone it is.</summary>
    public static CardSnapshotDto At(LiveTable t, ICard c) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards.Concat(p.Hand.Cards).Concat(p.Graveyard.Cards).Concat(p.Exile.Cards))
            .Single(x => x.InstanceId == c.InstanceId);

    /// <summary>Like <see cref="LiveTable.InMain"/>, but only at a full priority
    /// prompt (one that accepts a cast), not at the mana-ability window inside a cast.</summary>
    public static Func<PromptDto, Majik.Core.Api.Commands.GameCommand?> InMain(LiveTable t, params Func<Majik.Core.Api.Commands.GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0
                || !Ready(t, p)) return null;
            return steps[next++]();
        };
    }

    /// <summary>A priority prompt outside a cast in progress (CR 601.2g's mana window has the stack's cast pending).</summary>
    public static bool Ready(LiveTable t, PromptDto p) =>
        p.ExpectedKinds.Contains(nameof(Majik.Core.Api.Commands.PassPriorityCommand)) && t.Facade.LiveStack.BeingCast.Count == 0;

    public static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    public static string[] Of(string name, int n) => Enumerable.Repeat(name, n).ToArray();
}
