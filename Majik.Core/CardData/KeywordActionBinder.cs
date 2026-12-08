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
/// creature, [effect]." (CR 603.2); #4928 added "{cost}: Bolster N."
/// (CR 701.39a), "{cost}, {T}, Sacrifice this land: Discover N. Activate
/// only as a sorcery." (CR 701.57a) and the triggers whose whole effect is a
/// keyword action and whose event the triggered binder has no shape of.
/// Each line must be exactly one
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

    [GeneratedRegex(@"^When this (?:creature|artifact|enchantment|land|permanent) enters, if you cast it, (?<effect>[^.]+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex EntersIfYouCastItLine();

    [GeneratedRegex(@"^Whenever another nontoken creature you control enters, (?<effect>[^.]+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex AnotherNontokenCreatureEntersLine();

    [GeneratedRegex(@"^Whenever an? (?<subtype>[A-Z][a-z]+) you control attacks, (?<effect>[^.]+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex ASubtypeYouControlAttacksLine();

    /// <summary>#4928 — a trigger whose whole effect is one keyword action
    /// ("bolster 1", "discover 5"), for the trigger events the triggered
    /// binder has no shape of.</summary>
    private static Majik.Core.Abilities.TriggeredAbility? KeywordActionTrigger(string line, Permanent permanent, Player controller)
    {
        Majik.Core.Abilities.ITriggerCondition? when = null;
        string? effectText = null;
        if (AnotherNontokenCreatureEntersLine().Match(line) is { Success: true } enters)
        {
            when = Majik.Core.Abilities.Triggers.OnAnotherNontokenCreatureYouControlEnters(permanent);
            effectText = enters.Groups["effect"].Value;
        }
        else if (EntersIfYouCastItLine().Match(line) is { Success: true } cast)
        {
            when = Majik.Core.Abilities.Triggers.OnEnterBattlefieldSelfIfCast(permanent);
            effectText = cast.Groups["effect"].Value;
        }
        else if (ASubtypeYouControlAttacksLine().Match(line) is { Success: true } attacks
            && Enum.TryParse<Majik.Core.Cards.Types.CardSubtype>(attacks.Groups["subtype"].Value, out var subtype)
            && Enum.IsDefined(subtype))
        {
            when = Majik.Core.Abilities.Triggers.OnACreatureYouControlAttacks(permanent, subtype);
            effectText = attacks.Groups["effect"].Value;
        }
        if (when is null || KeywordActionEffects.Read(effectText) is not { } effect) return null;
        return new Majik.Core.Abilities.TriggeredAbility(permanent, controller, when, effects: [effect]);
    }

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

            if (KeywordActionTrigger(line, permanent, controller) is { } trigger)
            {
                permanent.AddAbility(trigger);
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
                    permanent, controller, "When you do, " + exert.Groups["effect"].Value + ".", BotIntent.Buff, whenYouDo));
            }
        }
    }
}
