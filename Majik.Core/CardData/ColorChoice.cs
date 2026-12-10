using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData;

/// <summary>
/// CR 614.12 — the "as this enters, choose a color" of one card (Sunken Citadel,
/// Temple of the Dragon Queen, Coldsteel Heart, Utopia Sprawl, …). The choice is
/// the permanent object's (<see cref="Majik.Core.Cards.ChoiceSlots"/>): the card's
/// mana ability or trigger reads it here when it needs it, and the
/// <see cref="Majik.Core.Effects.ChooseColorReplacement"/> writes the player's
/// pick as the permanent enters. A card that leaves and comes back is a new
/// object (CR 400.7) with no choice.
///
/// <para>
/// While nothing is chosen (no player was asked), <see cref="Chosen"/> is the
/// default the card was declared with: exactly one color is producible.
/// </para>
/// </summary>
public sealed class ColorChoice
{
    private readonly Card _card;

    private readonly ManaColor _defaultColor;

    private ColorChoice(Card card, ManaColor defaultColor) => (_card, _defaultColor) = (card, defaultColor);

    /// <summary>Declare that <paramref name="card"/> chooses a color as it
    /// enters, <paramref name="defaultColor"/> until one is chosen.</summary>
    public static ColorChoice Declare(ICard card, ManaColor defaultColor = ManaColor.White)
    {
        ArgumentNullException.ThrowIfNull(card);
        var declaring = (Card)card;
        declaring.DefaultChosenColor = Validate(defaultColor);
        return new ColorChoice(declaring, defaultColor);
    }

    /// <summary>The choice of <paramref name="card"/>, or null for a card that
    /// chooses no color.</summary>
    public static ColorChoice? Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card is Card { DefaultChosenColor: { } fallback } declared ? new ColorChoice(declared, fallback) : null;
    }

    /// <summary>The five colours a "choose a color" decision may pick — only
    /// WUBRG; colourless is not a colour (CR 105.1 / 105.2c).</summary>
    public static readonly ManaColor[] ChoosableColors =
    {
        ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green,
    };

    /// <summary>The color chosen as the object entered (CR 614.12), else the
    /// card's default. Always one of W/U/B/R/G.</summary>
    public ManaColor Chosen => _card.ChoicesMade?.Color ?? _defaultColor;

    /// <summary>Write the chosen color (CR 614.12). Throws for a non-WUBRG
    /// colour — colourless / generic are not legal "choose a color" picks.</summary>
    public void Choose(ManaColor color) => _card.ChoicesToWrite.Color = Validate(color);

    /// <summary>The single-pip <see cref="ManaCost"/> of the chosen colour —
    /// what a "{T}: Add one mana of the chosen color" ability produces.</summary>
    public ManaCost SinglePip() => CostForColor(Chosen, doubled: false);

    /// <summary>The double-pip <see cref="ManaCost"/> of the chosen colour —
    /// what Sunken Citadel's "{T}: Add two mana of the chosen color" produces.</summary>
    public ManaCost DoublePip() => CostForColor(Chosen, doubled: true);

    private static ManaColor Validate(ManaColor color) => color switch
    {
        ManaColor.White or ManaColor.Blue or ManaColor.Black
            or ManaColor.Red or ManaColor.Green => color,
        _ => throw new ArgumentOutOfRangeException(
            nameof(color), color,
            "A chosen color must be one of W/U/B/R/G (CR 105.1)."),
    };

    private static ManaCost CostForColor(ManaColor color, bool doubled)
    {
        var pip = color switch
        {
            ManaColor.White => "W",
            ManaColor.Blue => "U",
            ManaColor.Black => "B",
            ManaColor.Red => "R",
            ManaColor.Green => "G",
            _ => throw new ArgumentOutOfRangeException(nameof(color), color, null),
        };
        return ManaCost.Parse(doubled ? pip + pip : pip);
    }
}
