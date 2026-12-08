using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>Whose graveyard a <see cref="GraveyardExileClause"/> watches.</summary>
public enum GraveyardScope { Any, Yours, Opponents }

/// <summary>
/// One printed "If a(n) [object] would be put into [a / your / an opponent's]
/// graveyard [from anywhere], exile it instead." line (CR 614.1a, 614.6):
/// Rest in Peace, Leyline of the Void, Dryad Militant, Necrodominance,
/// Sanctifier en-Vec, Festival of Embers, Samurai of the Pale Curtain. Built
/// from the card's text by <see cref="Parse"/>, so every card with the wording
/// gets the same replacement.
/// </summary>
public sealed record GraveyardExileClause(string Object, GraveyardScope Scope, Func<ZoneMoveIntent, bool> Matches)
{
    private static readonly Regex Line = new(
        @"^If (?:a|an) (?<what>.+?) would be put into (?<whose>a|your|an opponent's) graveyard(?: from anywhere)?, exile it instead\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Colors = new(
        @"^(?<colors>(?:white|blue|black|red|green)(?: or (?:white|blue|black|red|green))*) (?<rest>.+)$",
        RegexOptions.CultureInvariant);

    /// <summary>The clause on one of <paramref name="oracle"/>'s lines, or null
    /// when no line has the wording or its object is one this does not model.</summary>
    public static GraveyardExileClause? Parse(string? oracle)
    {
        if (string.IsNullOrEmpty(oracle)) return null;
        foreach (var raw in oracle.Replace("\r", "").Split('\n'))
        {
            var m = Line.Match(raw.Trim());
            if (!m.Success) continue;
            var scope = m.Groups["whose"].Value switch
            {
                "your" => GraveyardScope.Yours,
                "an opponent's" => GraveyardScope.Opponents,
                _ => GraveyardScope.Any,
            };
            var what = m.Groups["what"].Value;
            return ObjectFilter(what) is { } filter ? new GraveyardExileClause(what, scope, filter) : null;
        }
        return null;
    }

    private static bool IsToken(ICard card) => card is Permanent { IsToken: true };

    private static Func<ZoneMoveIntent, bool>? ObjectFilter(string what)
    {
        switch (what)
        {
            case "card or token": return _ => true;                                   // CR 111.1, 108.2
            case "card": return i => !IsToken(i.Card);                                 // a token is not a card (CR 108.2b)
            case "permanent": return i => i.FromZone == ZoneType.Battlefield;           // CR 110.1
            case "instant or sorcery card":
                return i => !IsToken(i.Card) && (CurrentTypes.HasType(i.Card, CardType.Instant) || CurrentTypes.HasType(i.Card, CardType.Sorcery));
        }
        // "black or red permanent, spell, or card not on the battlefield"
        // (Sanctifier en-Vec): any object of one of the colours.
        var c = Colors.Match(what);
        if (c.Success && c.Groups["rest"].Value == "permanent, spell, or card not on the battlefield")
        {
            var colors = c.Groups["colors"].Value.Split(" or ").Select(ColorOf).ToHashSet();
            return i => CardColors.GetColors(i.Card).Any(colors.Contains);
        }
        return null;
    }

    private static ManaColor ColorOf(string word) => word switch
    {
        "white" => ManaColor.White,
        "blue" => ManaColor.Blue,
        "black" => ManaColor.Black,
        "red" => ManaColor.Red,
        _ => ManaColor.Green,
    };
}

/// <summary>
/// CR 614.1a / 614.6 — the replacement a <see cref="GraveyardExileClause"/>
/// creates while its source is on the battlefield: an object that would be put
/// into a graveyard the clause watches is exiled instead. A creature exiled
/// this way never dies, so "dies" abilities do not trigger (CR 700.4).
/// The graveyard an object would go to is its owner's (CR 404.2).
/// </summary>
public sealed class GraveyardExileReplacement(Permanent source, GraveyardExileClause clause) : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    Majik.Core.Cards.ICard? IReplacementSource.Source => Source;

    public Permanent Source { get; } = source;
    public GraveyardExileClause Clause { get; } = clause;

    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        if (Source.Zone != ZoneType.Battlefield || intent.ToZone != ZoneType.Graveyard) return false;
        if (!Clause.Matches(intent)) return false;
        var controller = Source.Controller ?? Source.Owner;
        var owner = intent.Card.Owner;
        return Clause.Scope switch
        {
            GraveyardScope.Yours => owner is not null && ReferenceEquals(owner, controller),
            GraveyardScope.Opponents => owner is not null && !ReferenceEquals(owner, controller),
            _ => true,
        };
    }

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { ToZone = ZoneType.Exile };
}
