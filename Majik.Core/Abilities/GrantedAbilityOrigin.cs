namespace Majik.Core.Abilities;

/// <summary>
/// Where a granted activated ability came from, for display: an ability an
/// object has because an effect gives it "all activated abilities of" another
/// card (Agatha's Soul Cauldron, CR 613.1f / 607.2a).
/// </summary>
/// <param name="Text">The ability's rules text as the bearer has it: the
/// printed line of <paramref name="FromCardName"/>, with that card's name
/// read as the bearer's (CR 201.5: a granted ability that names the card it
/// came from refers to the object that has it).</param>
/// <param name="FromCardName">The card whose ability this is (an exiled
/// creature card).</param>
/// <param name="FromCardId">That card's instance id.</param>
/// <param name="GrantedByName">The permanent whose effect grants it.</param>
/// <param name="GrantedById">That permanent's instance id.</param>
public sealed record GrantedAbilityOrigin(
    string Text,
    string FromCardName,
    Guid FromCardId,
    string GrantedByName,
    Guid GrantedById)
{
    // CR 602.5c. A refresh of the same grant keeps its identity. Two paragraphs
    // of one card, or two incarnations of the granting object, are distinct.
    internal string? UseKey { get; init; }
}
