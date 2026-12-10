using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// The text a family is asked to read: a whole phrase in its slot. The card is given when the
/// phrase is a printed line, because some readers depend on the card's types (a keyword line
/// is a creature's; the same words on a Vehicle are not read).
/// </summary>
public readonly record struct Phrase(string Text, CardEntity? Card = null);
