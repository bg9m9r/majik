using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Search;

public sealed class SearchLibraryTemplate : ISpellTemplate
{
    /// <summary>#3538 — the search reveals the card if told to, puts it into its controller's hand and shuffles (SearchSpellFactory.SearchLibrarySpell).</summary>
    public IReadOnlyList<System.Text.RegularExpressions.Regex> ImpliedText { get; } = SpellTemplateCoverage.Implied(
        @"reveal\s+(?:it|that\s+card|them|those\s+cards),",
        @"put\s+(?:it|that\s+card)\s+into\s+your\s+hand,",
        @"(?:then\s+)?shuffle(?:\s+your\s+library)?\.");

    private static readonly Regex Pattern = new(
        @"search\s+your\s+library\s+for\s+a\s+(?<kind>basic\s+land|land|creature|artifact|enchantment|instant|sorcery|planeswalker)\s+card",
        RegexOptions.IgnoreCase);

    public int Priority => 10;
    public string Name => "SearchLibrary";
    public BotIntent Intent => BotIntent.Tutor;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["kind"] = m.Groups["kind"].Value }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        SearchSpellFactory.SearchLibrarySpell(ctx.Caster, @params["kind"]);
}
