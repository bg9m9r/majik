using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;

namespace Majik.Bot.Search;

/// <summary>
/// Replaces a game's HIDDEN zones (opponent hand + both libraries) with a plausible
/// arrangement sampled deterministically from <c>worldSeed</c>, decklist-aware. Pure
/// function of (unknown multiset, worldSeed): same seed -> same world. The searched
/// seat's own HAND is KNOWN -> untouched; its library ORDER is hidden -> reshuffled.
/// Operates on the players passed in (intended: the CLONED players inside a sandbox),
/// never live game state.
///
/// <para><b>Card-build path.</b> Each sampled opponent card is built into a live,
/// castable instance via <see cref="ScryfallCardFactory"/> — the same canonical
/// shell+bind path the prod match loader uses. <c>DeckCardBuilder.BuildFromShell</c> takes
/// a shell built from a <see cref="CardEntity"/> and runs the binder chain on it;
/// <see cref="ScryfallCardFactory.Create(string, Player)"/> does both steps in one
/// call (build the typed shell from <c>GetByName</c>, set the owner, then run the
/// SAME binder chain — keyword / mana / saga / triggered / ETB-replacement binders).
/// It is NOT the test-only <see cref="NamedCardFactory"/>: that one bypasses the prod
/// binder chain. We use the single-argument factory overload (no live
/// <see cref="Majik.Core.Effects.ContinuousEffectsService"/> / TriggerManager /
/// ZoneService threaded in), because a standalone resampler has no live per-game
/// services. That is the documented tradeoff: sampled cards carry their printed
/// characteristics + statically-bound abilities (the only thing the search needs to
/// reason about an unknown card it might draw), but continuous/replacement effects
/// from sampled cards are not wired to a live service until the card is actually drawn
/// and played inside the sandbox. The factory can be constructed with those services
/// later (see <see cref="ScryfallCardFactory"/> ctor) if a plumbing task wants
/// fully-live sampled cards; pass a pre-built factory via <see cref="Resample"/>'s
/// optional <c>factory</c> parameter.</para>
///
/// <para><b>2-player assumption.</b> Exactly one non-self seat is treated as the
/// opponent. With &gt;2 players the FIRST non-self seat is taken as the opponent and
/// the rest are left untouched — revisit when multiplayer search lands.</para>
/// </summary>
internal static class DeterminizationSampler
{
    // Lazily-constructed shared factory for the default (no-injection) path,
    // built over the bot-wide shared repo (SharedCardData.Repo — ONE
    // EmbeddedCardRepository instance for the whole bot). Safe to share under
    // concurrent Resample (parallel MCTS rollouts): Create is read-only over
    // the immutable repo and builds a fresh Card instance per call.
    private static readonly Lazy<ScryfallCardFactory> DefaultFactory =
        new(() => new ScryfallCardFactory(SharedCardData.Repo));

    /// <summary>
    /// Resample the hidden zones in place. See the type-level docs for semantics.
    /// </summary>
    /// <param name="players">The players to operate on — intended to be the CLONED
    /// players inside a search sandbox, never live game state.</param>
    /// <param name="searchedSeatId">The <see cref="Player.Id"/> of the searched seat
    /// (its hand is known; only its library order is reshuffled).</param>
    /// <param name="opponentDecklist">The opponent's full decklist as name strings
    /// (name -&gt; count). The unknown multiset is this list minus the opponent's
    /// VISIBLE cards (battlefield + graveyard + exile) by name.</param>
    /// <param name="worldSeed">The deterministic world seed. Identical
    /// (players-state, worldSeed) -&gt; identical result.</param>
    /// <param name="observedPublic">Optional observation-augmentation hint: names the
    /// opponent has ALREADY revealed publicly this game (e.g. cast / put on the stack /
    /// shown). Each such name has its assumed decklist count raised toward a playset
    /// BEFORE the visible-subtraction runs, biasing the sampled HIDDEN pool toward MORE
    /// copies of the revealed card (a committed card → the opponent likely holds more).
    /// A revealed name NOT in the decklist is seeded so the bot still anticipates it.
    /// Null / empty leaves the sampler byte-identical to the pre-augmentation path.</param>
    /// <param name="factory">Optional card-build factory. Defaults to a shared
    /// <see cref="ScryfallCardFactory"/> over the embedded repo. Inject a factory
    /// wired with live services if you need fully-live sampled cards.</param>
    /// <param name="buildCard">Optional per-card build delegate
    /// <c>(name, owner) -&gt; ICard</c>. When supplied it constructs EVERY sampled
    /// opponent card, replacing the shell-factory path entirely — the injection
    /// point for the prod deck-card build (<c>DeckCardBuilder.Build</c>). Null
    /// keeps the <paramref name="factory"/> shell path byte-identical.</param>
    public static void Resample(
        IReadOnlyList<Player> players,
        Guid searchedSeatId,
        IReadOnlyList<string> opponentDecklist,
        int worldSeed,
        IReadOnlyList<string>? observedPublic = null,
        ScryfallCardFactory? factory = null,
        Func<string, Player, ICard>? buildCard = null)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(opponentDecklist);

        var self = players.FirstOrDefault(p => p.Id == searchedSeatId)
            ?? throw new ArgumentException(
                $"No player with Id {searchedSeatId} in the supplied players.",
                nameof(searchedSeatId));
        var opponents = players.Where(p => p.Id != searchedSeatId).ToList();
        if (opponents.Count == 0) return; // solo seat — nothing hidden to resample.

        var build = factory ?? DefaultFactory.Value;

        // One seeded RNG drives BOTH the opponent shuffle and the self-library
        // reshuffle, so the whole operation is a pure function of worldSeed.
        var rng = new GameRandom(worldSeed);

        // The search plays two seats (#4784), so this is the one opponent.
        foreach (var opp in opponents)
        {
            ResampleOpponentHidden(opp, opponentDecklist, observedPublic, build, buildCard, rng);
        }
        ReshuffleSelfLibrary(self, rng);
    }

    /// <summary>
    /// Rebuild the opponent's hidden zones (hand + library) from the decklist minus
    /// the opponent's visible cards, dealing the recorded hand size off the top of a
    /// seeded shuffle and the rest into the library.
    /// </summary>
    private static void ResampleOpponentHidden(
        Player opp,
        IReadOnlyList<string> opponentDecklist,
        IReadOnlyList<string>? observedPublic,
        ScryfallCardFactory factory,
        Func<string, Player, ICard>? buildCard,
        GameRandom rng)
    {
        // Unknown multiset = decklist counts MINUS the opponent's VISIBLE cards by
        // name (battlefield + graveyard + exile). Revealed-but-in-hidden-zone cards
        // are out of scope (the engine does not surface a per-card "revealed" flag
        // here), so we count only the public zones. Counts clamp at >= 0.
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in opponentDecklist)
            counts[name] = counts.GetValueOrDefault(name) + 1;

        // Observation-augmentation: raise the assumed count of each publicly-revealed
        // name toward a playset BEFORE the visible-subtraction. A card the opponent has
        // committed to is one they likely hold more of; boosting the deck count (then
        // letting the subtraction below remove the visible copies) nets out to MORE of
        // that card in the sampled HIDDEN pool. Runs before the ordinal-sort + seeded
        // shuffle, so determinism per worldSeed is preserved.
        const int Boost = 1; // playset cap of 4.
        if (observedPublic is { Count: > 0 })
        {
            var obs = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in observedPublic)
                obs[n] = obs.GetValueOrDefault(n) + 1;
            foreach (var (name, oc) in obs)
                counts[name] = Math.Min(
                    4,
                    Math.Max(counts.GetValueOrDefault(name), oc + Boost));
        }

        foreach (var visible in VisibleCardNames(opp))
        {
            if (counts.TryGetValue(visible, out var c) && c > 0)
                counts[visible] = c - 1;
        }

        // Expand to a flat name list, then shuffle with the seeded rng. Order the
        // names deterministically (ordinal) BEFORE expanding so the seeded shuffle is
        // the SOLE source of order — never Dictionary bucket-enumeration order. Same
        // (state, worldSeed) -> same result, with no latent BCL-order dependency.
        var pool = new List<string>();
        foreach (var (name, count) in counts.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            for (var i = 0; i < count; i++)
                pool.Add(name);
        rng.Shuffle(pool);

        // Record how many cards the opponent is holding, then clear the hidden zones.
        var handSize = opp.Zones.Hand.GetCards().Count();
        opp.Zones.Hand.Clear();
        opp.Zones.GetZone(ZoneType.Library).Clear();

        // Deal the first handSize names to hand (clamped to what we have), the rest
        // to the library. If the unknown multiset is smaller than handSize (decklist
        // under-supplied vs. what the opponent supposedly holds), we deal what we can.
        var dealtToHand = Math.Min(handSize, pool.Count);
        for (var i = 0; i < pool.Count; i++)
        {
            var live = buildCard?.Invoke(pool[i], opp) ?? factory.Create(pool[i], opp);
            var zone = i < dealtToHand ? ZoneType.Hand : ZoneType.Library;
            opp.Zones.GetZone(zone).AddCard(live);
        }
    }

    /// <summary>
    /// Reshuffle the searched seat's library in place using the same seeded rng.
    /// The hand is untouched; only library ORDER is hidden. Reads the cards, shuffles
    /// the name-bearing instances, clears, and re-adds — preserving the exact card
    /// instances (so identity is kept), just re-ordered.
    /// </summary>
    private static void ReshuffleSelfLibrary(Player self, GameRandom rng)
    {
        var lib = self.Zones.GetZone(ZoneType.Library);
        var cards = lib.GetCards().ToList();
        if (cards.Count < 2) return;
        rng.Shuffle(cards);
        lib.Clear();
        foreach (var c in cards)
            lib.AddCard(c);
    }

    /// <summary>
    /// The opponent's publicly-visible card names: battlefield + graveyard + exile.
    /// These are subtracted from the decklist to form the unknown multiset so a
    /// known on-board permanent is never double-counted into a hidden zone.
    /// </summary>
    private static IEnumerable<string> VisibleCardNames(Player opp)
        // CR 108.3 — owned by them, on whichever side of the battlefield.
        => (opp.Game?.Players ?? [opp])
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .Where(c => ReferenceEquals(c.Owner, opp))
            .Concat(opp.Zones.Graveyard.GetCards())
            .Concat(opp.Zones.GetZone(ZoneType.Exile).GetCards())
            .Select(DecklistName);

    /// <summary>The name a decklist has <paramref name="card"/> under: a
    /// transforming card is named after the face that is up (CR 712.8d-e).</summary>
    internal static string DecklistName(ICard card) =>
        card is Card { MdfcState.BackFaceCharacteristics: not null } transforming ? transforming.PrintedName : card.Name;
}
