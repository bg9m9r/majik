using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Majik.Core.Services;

namespace Majik.Core.CardData;

/// <summary>CR 712.8f and 712.9. Both faces of a legacy permanent register on the physical card.</summary>
internal static class LegacyPermanentFaces
{
    private static readonly Regex OptionalLife = new(
        @"you may pay (\d+) life\. If you don't, it enters tapped", RegexOptions.IgnoreCase);

    private static bool HasLandBack(Card card) =>
        card is Permanent { PrintedDefinition: { Layout: Layout.ModalDfc, Faces.Count: 2 } print,
            MdfcState.CastableBackFace.IsLand: true }
        && !print.Faces[0].Printed.Types.Any(t => t is CardType.Instant or CardType.Sorcery);

    // Standalone named factories use the same physical print and face bindings as deck construction.
    internal static void BindTransformingFront(Permanent card, string backName, ZoneService? zones, TriggerManager? triggers)
    {
        var name = $"{card.PrintedName} // {backName}";
        card.PrintedDefinition = EmbeddedCardRepository.Shared.GetByName(name)?.Print
            ?? throw new InvalidOperationException($"Missing transforming print {name}.");
        var replacements = card.Owner?.Replacements;
        Bind(card, replacements, replacements?.Count ?? 0, zones, triggers);
    }

    internal static void Bind(ICard built, ReplacementBus? replacements, int firstReplacement,
        ZoneService? zones = null, TriggerManager? triggers = null)
    {
        if (built is not Permanent { Owner: { } owner, PrintedDefinition: { Faces.Count: 2 } print } card)
            return;
        var front = print.Faces[0].Printed;
        var back = print.Faces[1].Printed;
        var lands = print.Layout == Layout.ModalDfc && front.Types.Contains(CardType.Land) && back.Types.Contains(CardType.Land);
        var bindBack = print.Layout == Layout.Transform ? NamedCardFactory.BehaviourOfFace(back.Name) : null;
        if (!lands && !HasLandBack(card) && bindBack is null) return;

        if (card.MdfcState is null)
        {
            card.MdfcState = new MdfcState(front.Name, back.Name);
            if (card.PrintedName == back.Name) card.MdfcState.TurnBackFaceUpToEnter();
        }

        var up = card.UpFaceOrdinal;
        var other = 1 - up;
        if (card.HasAbilitiesOnFace(other)) return;
        ScopeBuiltFace(card, up, replacements, firstReplacement);

        var face = print.Faces[other].Printed;
        if (face.Types.Contains(CardType.Land))
        {
            foreach (var mana in OracleManaBinder.ParseTapManaCosts(face.OracleText))
                card.AddFaceAbility(other, new ManaAbility(card, owner, mana));

            IReplacementEffect<ZoneMoveIntent>? entry = null;
            if (OptionalLife.Match(face.OracleText ?? "") is { Success: true } pay)
                entry = new PayLifeOrEntersTappedReplacement(card, int.Parse(pay.Groups[1].Value));
            else if (EntersTappedBinder.HasUnconditionalEntersTapped(face.OracleText))
                entry = new EntersTappedReplacement(card);
            if (entry is not null) replacements?.Register(new FaceReplacement<ZoneMoveIntent>(card, other, entry));
        }
        else if (other == 1 && bindBack is not null)
        {
            var start = card.AbilitiesOfEveryFace.Count;
            var replacementsBeforeBack = replacements?.Count ?? 0;
            bindBack(card, owner, zones ?? owner.Game?.Services.Zones, triggers ?? owner.Game?.Services.Triggers);
            ScopeBuiltFace(card, other, replacements, replacementsBeforeBack, start);
        }
    }

    private static void ScopeBuiltFace(Permanent card, int ordinal, ReplacementBus? replacements, int firstReplacement, int firstAbility = 0)
    {
        foreach (var ability in card.AbilitiesOfEveryFace.Skip(firstAbility))
            card.MarkAbilityFace(ordinal, ability);
        foreach (var registration in card.BattlefieldRegistrationsMade)
            registration.FaceOrdinal ??= ordinal;
        replacements?.BindToPrintedFace(firstReplacement, card, ordinal);
    }

    // CR 712.9. The land built by the back-face factory stands for the card on the battlefield.
    // Bind the original's front behaviour to that land in one graph, including any state
    // shared between an ability, an entry choice and a battlefield registration.
    internal static void BindLandPlay(Permanent front, Permanent land, Player player,
        ReplacementBus? replacements, int firstReplacement)
    {
        if (!HasLandBack(front)) return;
        land.PrintedDefinition = front.PrintedDefinition;
        land.MdfcState ??= new MdfcState(front.MdfcState!.FrontFaceName, front.MdfcState.BackFaceName);
        land.MdfcState.TurnBackFaceUpToEnter();
        ScopeBuiltFace(land, 1, replacements, firstReplacement);
        var binding = SimRebinder.ForCopiedAbility(front, land, front.Owner!, player);
        foreach (var ability in CopyEffects.BindPrinted(front, land, player, binding, front.PrintedAbilitiesOnFace(0)))
            land.AddFaceAbility(0, ability);
        foreach (var registration in front.BattlefieldRegistrationsMade.Where(entry => entry.FaceOrdinal == 0))
            land.InstallBattlefieldRegistration((Cards.BattlefieldRegistrations.Entry)binding.Rebind(registration)!);
        if (replacements is null) return;
        foreach (var entry in replacements.All.OfType<IFaceReplacement>()
            .Where(entry => entry.FaceOrdinal == 0 && ReferenceEquals(entry.Source, front)))
            replacements.RegisterAny(binding.Rebind(entry)!);
    }
}
