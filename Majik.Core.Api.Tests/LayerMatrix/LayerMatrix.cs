using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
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
    /// <summary>A factory whose effects overload takes more parameters than the dispatcher calls wires no effect
    /// (Magus of the Moon, Leyline of the Guildpact, Harbinger of the Seas, Dryad of the Ilysian Grove, Garruk's Uprising).</summary>
    public const int LongerOverloadNotDispatched = 3654;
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
    // Filed or reused by #4583.
    /// <summary>Guide of Souls implements other text: no flying counter in the engine.</summary>
    public const int GuideOfSoulsOtherText = 3954;
    /// <summary>A copy of a context-built card lacks its factory registrations (Shifting Woodland as Blood Moon).</summary>
    public const int CopyLacksRegistrations = 3703;
    /// <summary>A lord's granted keywords apply in layer 7c, after any layer 6 removal.</summary>
    public const int LordKeywordsInLayer7c = 4645;
    /// <summary>Live timestamps: effects stamped when the card is built; no APNAP or active-player order for simultaneous entries.</summary>
    public const int LiveTimestamps = 4646;
    /// <summary>Colossus Hammer gives +10/+0, not the printed +10/+10.</summary>
    public const int ColossusHammerToughness = 4647;
    /// <summary>Malevolent Whispers grants no haste.</summary>
    public const int WhispersNoHaste = 4648;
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

/// <summary>Board scripts the matrix's cells share.</summary>
internal static class BoardMoves
{
    /// <summary>Bob holds Merfolk Trickster (flash; "it loses all abilities until end of
    /// turn"), the working "loses all abilities" effect of a resolved ability.</summary>
    public static readonly Seat BobWithTrickster = new(Hand: ["Merfolk Trickster"], Battlefield: ["Grizzly Bears", "Island", "Island"]);

    /// <summary>Bob flashes in Merfolk Trickster targeting <paramref name="target"/> once
    /// <paramref name="ready"/> holds, in <paramref name="step"/> of Alice's turn (her main
    /// phases by default), with an empty stack unless <paramref name="stackMayBeBusy"/>.</summary>
    public static Func<PromptDto, Majik.Core.Api.Commands.GameCommand?> BobTricksters(
        LiveTable t, Func<ICard> target, Func<bool> ready,
        Majik.Core.StateMachine.StepStateType? step = null, bool stackMayBeBusy = false)
    {
        var sent = false;
        return p =>
        {
            if (sent || !t.AliceTurn || (step is { } s ? t.Facade.CurrentPhase != s : !t.IsMain)
                || (!stackMayBeBusy && t.StackCount > 0) || !Look.Ready(t, p) || !ready()) return null;
            sent = true;
            t.TargetOrder.Enqueue(target().InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Merfolk Trickster"));
        };
    }

    // A card built for a deck can register its effect while the game is created,
    // before any game clock exists, and is then stamped from the process-wide clock
    // (#4646). Whether that stamp is above or below one made during the game would
    // depend on what the process ran before. A cell that orders such an effect
    // against an in-game one pins the clocks to the order that is wrong for it, so
    // the answer it reads is the engine's, the same on every run.

    private const long ClockLead = 1_000_000;

    /// <summary>Call before <see cref="LiveTable.Create"/>: every stamp taken while the
    /// deck is built is above every stamp the game will take.</summary>
    public static void DeckBuiltStampsAreLarger()
    {
        for (var i = 0L; i < ClockLead; i++) Majik.Core.Game.LogicalClockScope.Current.NextOrder();
    }

    /// <summary>Call after <see cref="LiveTable.Create"/>: every stamp the game takes from
    /// now is above every stamp taken while the deck was built.</summary>
    public static void GameStampsAreLarger(LiveTable t)
    {
        var built = Majik.Core.Game.LogicalClockScope.Current.NextOrder();
        var game = StartingPosition.ClockFor(t.Facade);
        while (game.NextOrder() <= built) { }
    }

    public static IEnumerable<string> KeywordsOf(CardSnapshotDto d) => (d.Keywords ?? []).Concat(d.UnprovenKeywords ?? []);

    /// <summary>Arrange the library mid-game so the next card looked at is <paramref name="name"/>.</summary>
    public static void PutOnTopOfLibrary(LiveTable t, Majik.Core.Players.Player p, string name)
    {
        var card = t.In(p, ZoneType.Library, name);
        var library = (Zone)p.Zones.Library;
        library.RemoveCard(card);
        library.InsertCardAt(0, card);
    }

    /// <summary>The face-down permanent on <paramref name="p"/>'s battlefield, or null.</summary>
    public static Permanent? FaceDown(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<ManifestedCreature>().SingleOrDefault();

    /// <summary>Whether the prompt offers every one of <paramref name="ids"/> as something to choose among.</summary>
    public static bool Offers(PromptDto p, IReadOnlySet<Guid> ids)
    {
        var offered = (p.Candidates ?? []).Select(c => c.InstanceId)
            .Concat((p.ChoiceOptions ?? []).Select(o => o.Id))
            .ToHashSet();
        return ids.All(offered.Contains);
    }
}
