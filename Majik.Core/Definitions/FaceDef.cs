namespace Majik.Core.Definitions;

/// <summary>
/// One face of a card: its printed line 0, its abilities in printed order (one for each
/// printed ability) and, for an instant or a sorcery, its spell ability (CR 113.3a). A
/// link between abilities of the face is checked here: a reader (<see cref="LinkDef"/>) has
/// exactly one setter of its slot on the same face (CR 607.1, 607.2d, 614.12).
/// </summary>
public sealed record FaceDef : IDefinitionData
{
    public FaceDef(PrintedFace printed, Seq<Layers.AbilityDef> abilities, SpellDef? spell = null)
    {
        ArgumentNullException.ThrowIfNull(printed);
        Printed = printed;
        Abilities = abilities;
        Spell = spell;

        var setters = abilities.OfType<FrameDef>().Select(frame => frame.Sets).OfType<ChoiceSlot>().ToList();
        var readers = abilities.OfType<FrameDef>().SelectMany(frame => frame.Reads)
            .Concat(spell?.Effect.Links ?? []);
        foreach (var reader in readers)
        {
            var found = setters.Count(slot => slot == reader.ReadsSlot);
            if (found != 1)
                throw new ArgumentException(
                    $"{printed.Name}: a link reads the {reader.ReadsSlot} choice, which {found} abilities of the face set (CR 607.2d needs one).",
                    nameof(abilities));
        }
    }

    public PrintedFace Printed { get; }

    public Seq<Layers.AbilityDef> Abilities { get; }

    public SpellDef? Spell { get; }

    internal Seq<ParagraphAccount> ParagraphAccounts { get; init; }
}

// Match the ordinal and the original words before using a binding's account.
internal sealed record ParagraphAccount(FaceParagraph Line, Seq<string> Bindings, string? Unread);

internal readonly record struct FaceParagraph(int Number, string Text);
