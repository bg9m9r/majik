namespace Majik.Core.Game;

/// <summary>Where the game can take up host input (CR 104.3a, 800.4a).</summary>
public enum DepartureBoundary { PreStart, Decision, Action, Stack, StateCheck, Entry, Mana, Trigger, Settlement }

/// <summary>Distinguishes an offer from the wait it opens, including a correction.</summary>
public enum DeparturePhase { Drain, BeforeOffer, Attempt, Correction }

/// <summary>Game-local ordinal starting at one, including empty checkpoints.
/// Decision attempts are numbered from one within each question.</summary>
public readonly record struct DeparturePoint(long Ordinal, DepartureBoundary Boundary,
    int Attempt = 0, DeparturePhase Phase = DeparturePhase.Drain);

/// <summary>One host input at actual intake. Seat indexes the original seat list
/// (including departed players). Order is zero-based within the drain.</summary>
public readonly record struct DepartureInput(int Seat, LeaveReason Reason, DeparturePoint Point, int Order);
