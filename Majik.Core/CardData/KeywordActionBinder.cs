using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;

namespace Majik.Core.CardData;

/// <summary>
/// #4927 — the text route of the keyword actions a permanent prints as an
/// ability of its own: "{cost}: Adapt N." (CR 701.46a), "{cost}: Populate."
/// (CR 701.36) and "You may exert this creature as it attacks." with or
/// without a linked "When you do" (CR 701.43d). Each line must be exactly one
/// of these; the ability it builds runs the family's one entry point
/// (<see cref="AdaptAction"/>, <see cref="PopulateAction"/>,
/// <see cref="ExertAction"/>). A card with a factory builds its own.
/// </summary>
internal static partial class KeywordActionBinder
{
    [GeneratedRegex(@"\s*\([^()]*\)\s*$")]
    private static partial Regex TrailingReminder();

    [GeneratedRegex(@"^You may exert this creature as it attacks\.(?: When you do, (?<effect>[^.]+)\.)?$", RegexOptions.CultureInvariant)]
    private static partial Regex ExertLine();

    public static void Bind(ICard card, CardEntity entity, Player controller)
    {
        if (card is not Permanent permanent || string.IsNullOrWhiteSpace(entity.OracleText)) return;
        foreach (var raw in entity.OracleText.Split('\n'))
        {
            var line = TrailingReminder().Replace(raw.Trim(), string.Empty).Trim();
            if (line.Length == 0) continue;

            if (OracleActivatedAbilityBinder.TryBuildKeywordActionAbility(line, permanent, controller) is { } ability)
            {
                permanent.AddAbility(ability);
                continue;
            }

            var exert = ExertLine().Match(line);
            if (!exert.Success) continue;
            if (!exert.Groups["effect"].Success)
            {
                permanent.AddAbility(new ExertAsItAttacksAbility(permanent, controller, line));
                continue;
            }
            if (ExertLinkedEffects.Read(exert.Groups["effect"].Value) is { } whenYouDo)
            {
                permanent.AddAbility(new ExertAsItAttacksAbility(
                    permanent, controller, "When you do, " + exert.Groups["effect"].Value + ".", BotIntent.Buff, whenYouDo));
            }
        }
    }
}
