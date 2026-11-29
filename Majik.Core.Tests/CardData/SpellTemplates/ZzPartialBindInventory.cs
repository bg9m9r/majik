using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData.SpellTemplates;

public class ZzPartialBindInventory
{
    [Fact]
    public void Inventory()
    {
        var path = Environment.GetEnvironmentVariable("MAJIK_INVENTORY");
        if (string.IsNullOrEmpty(path)) return;
        var repo = new EmbeddedCardRepository();
        var factory = new ScryfallCardFactory(repo);
        var caster = new Player("Alice", 20);
        var rows = new List<string> { "name\timplemented\tsource\ttemplate\tunaccounted\ttext\tpartialOnly" };
        foreach (var e in repo.Search(null, false, int.MaxValue))
        {
            var types = TypeLineParser.Parse(e.TypeLine).Types;
            if (!types.Contains(CardType.Instant) && !types.Contains(CardType.Sorcery)) continue;
            string source;
            try { source = factory.LookupSpellDefinitionWithSource(e.Name, caster, _ => null!, card: factory.Create(e.Name, caster)).Source.ToString(); }
            catch (Exception ex) { source = "Throws:" + ex.GetType().Name; }
            var ctx = new SpellBindContext(e, caster, _ => null!, null, null);
            string tname = "", rest = "";
            foreach (var t in OracleSpellBinder.Registry.OrderedTemplates)
            {
                object? d;
                try { d = t.TryBind(ctx); } catch { d = null; }
                if (d is null) continue;
                tname = t.Name;
                rest = SpellTemplateCoverage.Unaccounted(t, ctx);
                break;
            }
            var partialOnly = OracleSpellBinder.Registry.TryBind(ctx, true) is not null && OracleSpellBinder.Registry.TryBind(ctx, false) is null;
            rows.Add($"{e.Name}\t{e.IsImplemented}\t{source}\t{tname}\t{rest}\t{ctx.Text}\t{partialOnly}");
        }
        File.WriteAllLines(path, rows);
    }
}
