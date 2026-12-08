using Majik.Core.Cards;
using Majik.Core.Payments;

namespace Majik.Core.Game.Casting;

/// <summary>
/// What a stage's dry run reads: the game as the caster sees it
/// (<c>Game.Self</c> is the caster), the mana they could make, and the face
/// the card would be cast as (null: the card as it reads).
/// </summary>
internal sealed record CastDryContext(GameContext Game, ManaAvailability Mana, SpellFace? Face);
