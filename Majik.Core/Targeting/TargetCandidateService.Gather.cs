using System;
using System.Collections.Generic;
using System.Linq;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>
    /// Enumerate the complete legal candidate pool for the category that
    /// <paramref name="description"/> maps to, against the live state in
    /// <paramref name="ctx"/>. Returns an empty pool for
    /// <see cref="TargetCategory.None"/> (the card's own gatherer wins).
    /// Untargetable objects (hexproof / shroud / protection the caster can't
    /// pierce) are filtered out via <see cref="TargetLegality"/> so the UI
    /// never offers an illegal target; players are always targetable EXCEPT
    /// where their own static abilities (player-shroud / opponent-hexproof)
    /// say otherwise, also enforced via <see cref="TargetLegality"/>.
    /// </summary>
    public static IReadOnlyList<object> GatherCandidates(
        string? description, GameContext ctx, Player caster)
        => GatherCandidates(description, ctx, caster, announcedX: null);

    /// <inheritdoc cref="GatherCandidates(string?, GameContext, Player)"/>
    /// <param name="announcedX">#4403 — the X of the spell whose target this
    /// is (CR 601.2b), for a "mana value X" rider; null reads the X of the
    /// spell <paramref name="caster"/> is casting now. The resolution recheck
    /// (<see cref="StillMeetsTextReadRequest"/>) passes the resolving spell's.</param>
    public static IReadOnlyList<object> GatherCandidates(
        string? description, GameContext ctx, Player caster, int? announcedX)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(caster);

        var cat = Classify(description);
        if (cat == TargetCategory.None) return Array.Empty<object>();
        // #4908 — a list of permanents: what any one alternative offers. Each
        // alternative applies its own words, controller and riders.
        if (cat == TargetCategory.PermanentTypes)
            return PermanentAlternatives(description)!
                .SelectMany(a => GatherCandidates(a, ctx, caster, announcedX))
                .Distinct(ReferenceEqualityComparer.Instance)
                .ToList();

        IEnumerable<Permanent> AllPermanents() =>
            ctx.AllPlayers
                .SelectMany(p => p.Zones.Battlefield.GetCards())
                .OfType<Permanent>();
        // CR 205.1b / 613.1d — by current type, not by the class the engine
        // built the object as: an animated land is a creature, a transformed
        // permanent with a loyalty body is a planeswalker (#4348).
        IEnumerable<Permanent> Creatures() =>
            AllPermanents().Where(p => p.IsEffectivelyCreature());
        IEnumerable<Permanent> Walkers() =>
            AllPermanents().Where(p => p.IsEffectivePlaneswalker());
        IEnumerable<Player> Players() => ctx.AllPlayers;
        IEnumerable<Majik.Core.Spells.ISpell> Spells() =>
            ctx.Stack.GetAll().OfType<Majik.Core.Spells.ISpell>();

        IEnumerable<object> raw = cat switch
        {
            TargetCategory.AnyTarget =>
                Creatures().Cast<object>().Concat(Walkers()).Concat(Players()),
            TargetCategory.Creature => Creatures(),
            TargetCategory.Planeswalker => Walkers(),
            TargetCategory.Player => Players(),
            TargetCategory.Opponent => Players().Where(p => !ReferenceEquals(p, caster)),
            TargetCategory.CreatureOrPlayer => Creatures().Cast<object>().Concat(Players()),
            TargetCategory.CreatureOrPlaneswalker => Creatures().Cast<object>().Concat(Walkers()),
            TargetCategory.PlayerOrPlaneswalker => Walkers().Cast<object>().Concat(Players()),
            TargetCategory.Permanent => AllPermanents(),
            // CR 613.1d — by the types the permanent has now (#4908): a
            // creature that became an artifact is a "target artifact".
            TargetCategory.NonlandPermanent => AllPermanents().Where(p => !HasCardType(p, CardType.Land)),
            TargetCategory.Artifact => AllPermanents().Where(p => HasCardType(p, CardType.Artifact)),
            TargetCategory.Enchantment => AllPermanents().Where(p => HasCardType(p, CardType.Enchantment)),
            TargetCategory.Land => AllPermanents().Where(p => HasCardType(p, CardType.Land)),
            TargetCategory.ArtifactOrEnchantment => AllPermanents()
                .Where(p => HasCardType(p, CardType.Artifact) || HasCardType(p, CardType.Enchantment)),
            TargetCategory.Spell => SpellTypes(description) is { } types
                ? Spells().Where(s => types.Any(t => s.Card is Card sc && CurrentTypes.HasType(sc, t)))
                : NonSpellType(description) is { } not
                    ? Spells().Where(s => !(s.Card is Card nc && CurrentTypes.HasType(nc, not)))
                    : Spells(),
            TargetCategory.SpellOrPermanent => Spells().Cast<object>()
                .Concat(GatherCandidates(PermanentHalfOfSpellOrPermanent(description), ctx, caster, announcedX)),
            TargetCategory.NoncreatureSpell => Spells().Where(s => !SpellIsCreature(s)),
            TargetCategory.CreatureSpell => Spells().Where(SpellIsCreature),
            TargetCategory.StackObject => ctx.Stack.TargetableEntries().Where(o => IsStackKind(o, description)),
            TargetCategory.GraveyardCard => GraveyardCards(description, ctx, caster),
            _ => Array.Empty<object>(),
        };

        // CR 115.5 / 702 — exclude objects the caster cannot legally target
        // right now (hexproof / shroud / protection on permanents and players).
        // Stack spells + graveyard cards carry no battlefield untargetability
        // keywords, so they pass straight through.
        // CR 109.5 / 115.1 — a controller qualifier in the description
        // ("target creature you control", "... an opponent controls",
        // "... you don't control") restricts the permanents in the pool. The
        // category alone ignored it and offered every controller's.
        var controlledBy = ControllerQualifier(d0: description);
        var x = announcedX ?? AnnouncedX(ctx, caster);
        var rider = SpellRider(description, x);

        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var result = new List<object>();
        foreach (var o in raw)
        {
            if (!seen.Add(o)) continue;
            if (controlledBy != 0 && o is Permanent perm
                && (controlledBy > 0) != ReferenceEquals(perm.Controller, caster)) continue;
            // The same qualifier on a spell or ability ("target activated or
            // triggered ability you don't control").
            if (o is Majik.Core.Stack.IStackObject so
                && !ControllerAllows(so.Controller, (description ?? string.Empty).ToLowerInvariant(), caster)) continue;
            if (rider != null && o is Majik.Core.Spells.ISpell riderSpell && !rider(riderSpell)) continue;
            // CR 105.2 / 202.3 / 205 — the target's own colour, type and
            // mana value words ("nonblack creature", "creature card with
            // mana value 3 or less").
            if (!MeetsCharacteristicRiders(o, description, x)) continue;
            // Battlefield untargetability only: a card in a graveyard has no
            // hexproof or shroud to check (CR 115.5, 702.11, 702.18).
            if (IsTargetableBy(o, caster, null)) result.Add(o);
        }
        return result;
    }

    /// <summary>
    /// CR 115.1 / 601.2c — whether <paramref name="o"/> can be a legal choice
    /// for a request described as <paramref name="description"/>, chosen by
    /// <paramref name="chooser"/>. Checks what a description states reliably:
    /// <list type="bullet">
    ///   <item>the kind of object: a spell only for a description naming a
    ///   spell, an activated or triggered ability only for one naming that
    ///   kind, a player only for one naming a player, an opponent or "any
    ///   target", a permanent or card only for one naming something other than
    ///   spells, abilities and players;</item>
    ///   <item>a spell's mana value and colorless riders (CR 202.3), and a
    ///   controller rider on a spell or ability;</item>
    ///   <item>targetability by the chooser of a permanent on the battlefield
    ///   or a player (hexproof, shroud, protection: CR 702.11, 702.18,
    ///   702.16).</item>
    /// </list>
    /// Type riders on permanents and spells ("creature spell", "black or red
    /// permanent") are left to the request's own candidate pool and the
    /// resolution recheck (CR 608.2b): a spell's own rules can widen them
    /// (a promised gift, CR 701.59). True for a description naming no
    /// category.
    /// </summary>
    public static bool IsLegalChoice(object o, string? description, Majik.Core.Players.Player chooser)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(chooser);
        if (Classify(description) == TargetCategory.None) return true;
        var d = (description ?? string.Empty).ToLowerInvariant();

        switch (Majik.Core.Stack.StackEntry.Unwrap(o))
        {
            case Majik.Core.Spells.ISpell spell:
                if (!d.Contains("spell")) return false;
                if (SpellRider(description) is { } rider && !rider(spell)) return false;
                return ControllerAllows(spell.Controller, d, chooser);
            case Majik.Core.Abilities.IActivatedAbility activated:
                return StackKinds(d) is { Activated: true } && ControllerAllows(activated.Controller, d, chooser);
            case Majik.Core.Abilities.ITriggeredAbility triggered:
                return StackKinds(d) is { Triggered: true } && ControllerAllows(triggered.Controller, d, chooser);
            case Majik.Core.Players.Player player:
                if (!(d.Contains("player") || d.Contains("opponent") || NamesAnyTarget(d))) return false;
                if (d.Contains("opponent") && !d.Contains("player") && !NamesAnyTarget(d)
                    && !d.Contains("opponent controls") && !d.Contains("opponents control")
                    && ReferenceEquals(player, chooser)) return false;
                return IsTargetableBy(player, chooser, null);
            default:
                if (!NamesPermanentOrCard(d) && SubtypeRider(description) is null) return false;
                return IsTargetableBy(o, chooser, null);
        }
    }

    private static bool ControllerAllows(Majik.Core.Players.Player controller, string d, Majik.Core.Players.Player chooser)
    {
        var q = StackControllerQualifier(d);
        return q == 0 || (q > 0) == ReferenceEquals(controller, chooser);
    }

    private static readonly System.Text.RegularExpressions.Regex StackController = new(
        @"(?:spell|ability)\s+(you don't control|you do not control|an opponent controls|your opponents control|you control)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A controller rider attached to the spell or ability itself
    /// ("ability you don't control", "spell an opponent controls"): +1 for
    /// the chooser's, −1 for another player's, 0 for none. A rider elsewhere
    /// in the description ("mana value ≤ the number of Faeries you control")
    /// is not the target's.</summary>
    private static int StackControllerQualifier(string d)
    {
        var m = StackController.Match(d);
        if (!m.Success) return 0;
        return m.Groups[1].Value == "you control" ? +1 : -1;
    }

    private static readonly string[] PermanentOrCardNouns =
    {
        "permanent", "creature", "artifact", "enchantment", "land", "planeswalker",
        "battle", "any target", "card", "vehicle", "equipment", "aura", "token",
    };

    /// <summary>Whether a description names a permanent or a card, once its
    /// "&lt;type&gt; spell" phrases are set aside ("target creature spell"
    /// names only a spell; "target spell or creature" names a creature).</summary>
    private static bool NamesPermanentOrCard(string d)
    {
        var rest = System.Text.RegularExpressions.Regex.Replace(d, @"\b(non)?(\w+ )?spells?\b", " ");
        return PermanentOrCardNouns.Any(rest.Contains) || NamesAnyTarget(rest);
    }

    /// <summary>CR 109.5 / 115.1 — the controller words of the target's own
    /// noun phrase ("target creature you control", "... an opponent
    /// controls"): +1 for the caster's permanents only, -1 for other
    /// players' only, 0 for none. "Lands you control" in a later clause
    /// ("with mana value less than or equal to the number of lands you
    /// control") qualifies the lands, not the target.</summary>
    private static int ControllerQualifier(string? d0)
    {
        var d = TargetNounPhrase(d0);
        if (d.Contains("you don't control") || d.Contains("you do not control")
            || d.Contains("an opponent controls") || d.Contains("opponents control")) return -1;
        if (d.Contains("you control")) return +1;
        return 0;
    }

    private static bool SpellIsCreature(Majik.Core.Spells.ISpell s) =>
        s.Card is { } card && CurrentTypes.HasType(card, CardType.Creature);

    // CR 115.5 / 702 — reuse the engine's keyword-gated legality check. A
    // permissive spec accepting every type/player lets TargetLegality.IsLegal
    // apply ONLY its untargetability gate (hexproof / shroud / protection),
    // not a type filter (the category already selected the type). Permanents
    // off the battlefield and non-card / non-player objects (stack spells)
    // are always targetable here.
    private static readonly TargetTypeFilter PermissiveSpec =
        new TargetTypeFilter(string.Empty)
            .AnyTarget()
            .Artifacts()
            .Enchantments()
            .Lands();

    /// <summary>
    /// CR 115.5 / 702.11 / 702.16 / 702.18 — can a spell or ability
    /// controlled by <paramref name="controller"/>, from
    /// <paramref name="source"/>, target <paramref name="o"/> right now?
    /// Applies only untargetability (hexproof, hexproof from a colour,
    /// shroud, protection from any quality of the source: a card, a spell,
    /// or an activated or triggered ability or its source) to permanents on the
    /// battlefield and players. Anything else (a card in a graveyard, a spell)
    /// is always targetable here; whether it is still where its target
    /// request needs it is the request's and CR 400.7's business.
    /// </summary>
    public static bool IsTargetableBy(object o, Player controller, object? source)
    {
        if (o is not (Permanent { Zone: Majik.Core.Zones.ZoneType.Battlefield } or Player)) return true;
        if (!TargetLegality.IsLegal(PermissiveSpec, o, controller)) return false;
        // CR 702.16b — protection: the one predicate (#3892), every quality,
        // read from the spell's card or the ability's source object.
        // With no source known, only "protection from everything" can apply.
        if (Majik.Core.Rules.Protection.IsProtectedFrom(o, source ?? Majik.Core.Rules.Protection.UnknownSource)) return false;
        if (source is null) return true;
        // CR 702.11e — hexproof from a colour of the source.
        if (Majik.Core.Rules.ProtectionQuality.Characteristics.Card(source) is { } sourceCard)
            foreach (var color in Majik.Core.Cards.CardColors.GetColors(sourceCard))
                if (!TargetLegality.IsLegal(PermissiveSpec, o, controller, color.ToString())) return false;
        return true;
    }

}
