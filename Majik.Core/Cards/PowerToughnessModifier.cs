namespace Majik.Core.Cards;

/// <summary>
/// CR 613.4c — the object's own static ability that modifies its power and
/// toughness ("This creature gets +1/+0 for each other artifact you control",
/// "gets -X/-X, where X is your life total"). It is not characteristic-defining
/// (CR 604.3a): it functions only on the battlefield (CR 113.6) and applies in
/// layer 7c, so an effect that sets power and toughness (7b) keeps it and a
/// switch (7d) swaps the modified values. An effect that removes all abilities
/// (layer 6) removes it, and it is a copiable value (CR 707.2).
///
/// <para>Declare it where the card is built (<c>Create(Player)</c>) with
/// <see cref="Creature.DefinePowerToughnessModifier"/>, or on a token with
/// <c>TokenFactory.TokenSpec.OwnModifier</c>. The values read the game through
/// <see cref="CharacteristicContext"/> and capture nothing, so a copy or a
/// search-sandbox clone evaluates them for itself.</para>
/// </summary>
/// <param name="Power">What is added to power; negative to subtract.</param>
/// <param name="Toughness">What is added to toughness; negative to subtract.</param>
public sealed record PowerToughnessModifier(
    Func<CharacteristicContext, int> Power,
    Func<CharacteristicContext, int> Toughness)
{
    /// <summary>"Gets +N/+N", the same number for both.</summary>
    public static PowerToughnessModifier Each(Func<CharacteristicContext, int> value) => new(value, value);
}
