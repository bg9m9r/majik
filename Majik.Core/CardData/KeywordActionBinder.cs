using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;

namespace Majik.Core.CardData;

/// <summary>
/// #4927 — the text route of the keyword actions a permanent prints as an
/// ability of its own: "{cost}: Adapt N." (CR 701.46a), "{cost}: Populate."
/// (CR 701.36) and "You may exert this creature as it attacks." with or
/// without a linked "When you do" (CR 701.43d), and "Whenever you exert a
/// creature, [effect]." (CR 603.2). Each line must be exactly one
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

    [GeneratedRegex(@"^Whenever you exert a creature, (?<effect>.+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex YouExertLine();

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

            // CR 603.2 — "Whenever you exert a creature, [effect]."
            var youExert = YouExertLine().Match(line);
            if (youExert.Success)
            {
                if (ExertLinkedEffects.Read(youExert.Groups["effect"].Value) is { } effects)
                {
                    permanent.AddAbility(new Majik.Core.Abilities.TriggeredAbility(
                        permanent, controller, Majik.Core.Abilities.Triggers.OnYouExertACreature(permanent),
                        effects: effects,
                        targetRequests: ExertLinkedEffects.TargetsOf(youExert.Groups["effect"].Value),
                        // CR 603.5 — "you may": asked as the ability resolves.
                        optionalPrompt: OptionalTriggerBinder.IsOptional(line) ? OptionalTriggerBinder.PromptFor(card.Name, line) : null));
                }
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
                    permanent, controller, "When you do, " + exert.Groups["effect"].Value + ".", BotIntent.Buff, whenYouDo,
                    ExertLinkedEffects.WhenYouDoTargetsOf(exert.Groups["effect"].Value)));
            }
        }
    }
}
