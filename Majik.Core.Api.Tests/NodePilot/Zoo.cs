using Majik.Core.Abilities;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>The permanents a pilot proof builds: each is a real card or token of the game with the traits it was asked for, placed as
/// if it had been there since an earlier turn. The traits are what the proof knows about it; the engine's answers are compared with
/// them (line-shape proof design 4.2, the filter row).</summary>
public sealed class Zoo(Scene scene, Func<bool, Player> seat, bool exchangeOwners)
{
    private static readonly ManaColor[] Colors = [ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green];

    private int _count;

    public IList<(Permanent Object, Traits Traits)> All { get; } = [];

    /// <summary>The player an object is under: "you" for <paramref name="mine"/>, else an opponent.</summary>
    public Player Seat(bool mine) => seat(mine);

    public Permanent Make(Traits traits)
    {
        var game = scene.Game;
        var controller = seat(traits.Mine);
        // A stolen object (controller is not the owner) tells "you control" from "you own" (CR 108.3, 109.5).
        var owner = exchangeOwners ? seat(!traits.Mine) : controller;
        var name = $"Probe {(char)('A' + _count % 26)}{_count++}";
        var supertypes = traits.Supertypes.ToArray();
        var subtypes = traits.Subtypes.ToArray();
        var cost = string.Concat(Colors.Where(traits.Colors.Contains).Select(c => $"{{{Symbol(c)}}}"));
        Permanent made;
        if (traits.Token)
        {
            made = TokenFactory.CreateOnBattlefield(
                new TokenFactory.TokenSpec(name, traits.Power, traits.Toughness, subtypes, traits.Keyword is null ? null : [Capitalise(traits.Keyword)],
                    [.. traits.Colors], ExtraTypes: [.. traits.Extra], Supertypes: supertypes),
                controller, game.Services.Zones);
            made.ClearSummoningSickness();
        }
        else
        {
            Permanent card = traits.Type switch
            {
                CardType.Creature => new Creature(name, cost, traits.Power, traits.Toughness, supertypes, subtypes),
                CardType.Artifact => new Artifact(name, cost, supertypes, subtypes),
                CardType.Enchantment => new Enchantment(name, cost, supertypes, subtypes),
                CardType.Land => new Land(name, supertypes, subtypes),
                CardType.Planeswalker => new Planeswalker(name, cost, 3, supertypes, subtypes),
                _ => throw new InvalidOperationException($"{traits.Type} is no permanent type the zoo builds."),
            };
            foreach (var extra in traits.Extra) ((Card)card).AddCardType(extra);
            if (traits.Keyword is { } keyword) card.AddAbility(new KeywordAbility(Capitalise(keyword), card, owner));
            card.SetOwner(owner);
            card.SetController(owner);
            game.Place(owner, card);
            if (!ReferenceEquals(owner, controller)) game.Services.Effects.Register(ControlEffects.Gain(card, controller));
            card.ClearSummoningSickness();
            made = card;
        }

        All.Add((made, traits));
        return made;
    }

    /// <summary>Attackers and blockers are declared after every object is placed: one attacking player at a time (CR 506.2).</summary>
    public void Fight()
    {
        var attackers = All.Where(o => o.Traits.Attacking).Select(o => o.Object).ToList();
        if (attackers.Count > 0)
        {
            var attacking = attackers[0].Controller!;
            if (attackers.Any(a => !ReferenceEquals(a.Controller, attacking)))
                throw new InvalidOperationException("Only one player attacks in a combat (CR 506.2).");
            var defending = seat(!ReferenceEquals(attacking, seat(true)));
            LiveAttack.Declare(attacking, defending, [.. attackers]);
        }

        var blockers = All.Where(o => o.Traits.Blocking).Select(o => o.Object).ToList();
        if (blockers.Count > 0)
        {
            var blockerSeat = blockers[0].Controller!;
            Permanent? attacked = attackers.Count > 0 ? attackers[0] : null;
            if (attacked is null)
            {
                // A blocker needs an attacker of the other side to block.
                var other = seat(!ReferenceEquals(blockerSeat, seat(true)));
                attacked = scene.Game.Place(other, new Creature($"Probe attacker {_count++}", "", 1, 1));
                LiveAttack.Declare(other, blockerSeat, attacked);
            }

            foreach (var blocker in blockers) LiveAttack.Block(blocker, attacked);
        }
    }

    private static string Capitalise(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    private static char Symbol(ManaColor color) => color switch
    {
        ManaColor.White => 'W',
        ManaColor.Blue => 'U',
        ManaColor.Black => 'B',
        ManaColor.Red => 'R',
        ManaColor.Green => 'G',
        _ => throw new InvalidOperationException(color.ToString()),
    };
}
