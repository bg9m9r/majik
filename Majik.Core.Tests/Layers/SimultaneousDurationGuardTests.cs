using Majik.Codemod;
using Majik.TestSupport;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Majik.Core.Tests.Layers;

[Trait("Category", "Guard")]
public sealed class SimultaneousDurationGuardTests
{
    [Fact]
    public void GroupWritesShareADurationCheckpoint()
    {
        var core = Path.Combine(Ratchet.RepoRoot(), "Majik.Core");
        var failures = new List<string>();
        foreach (var path in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            var file = Path.GetRelativePath(core, path).Replace('\\', '/');
            if (file.StartsWith("obj/") || file.StartsWith("bin/")) continue;
            var source = File.ReadAllText(path);
            if (!GroupWrites.MayWrite(source)) continue;
            var root = CSharpSyntaxTree.ParseText(source).GetRoot();
            foreach (var write in GroupWrites.OutsideCheckpoint(root, file).Concat(GroupWrites.SplitDamageOutsideCheckpoint(root)))
                failures.Add($"{file}:{write.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData("Fx.DealDamageAny(a, 4); Fx.DealDamage(b, 2);", true)]
    [InlineData("if (x) Fx.DealDamageAny(a, 4); if (y) Fx.DealDamageAny(b, 2);", true)]
    [InlineData("using var group = DamageFunnel.Simultaneously(); Fx.DealDamageAny(a, 4); Fx.DealDamage(b, 2);", false)]
    [InlineData("Fx.DealDamageAny(a, 4); Later(() => Fx.DealDamage(b, 2));", false)]
    public void SeparateDamageAmountsNeedOneGroup(string body, bool uncovered)
    {
        var tree = CSharpSyntaxTree.ParseText("class C { void F() { " + body + " } }");
        Assert.Equal(uncovered, GroupWrites.SplitDamageOutsideCheckpoint(tree.GetRoot()).Any());
    }

    [Theory]
    [InlineData("foreach (var c in cards) CountersService.Add(c, kind);", true)]
    [InlineData("using (ZoneService.SimultaneouslyIn(player)) foreach (var c in cards) Fx.Untap(c);", false)]
    [InlineData("while (members.MoveNext()) members.Current.AddCounters(kind, 1);", true)]
    [InlineData("using (Fx.ChangeTogether(player)) foreach (var c in cards) CountersService.Add(c, kind);", false)]
    [InlineData("foreach (var c in cards) { using var change = Fx.ChangeTogether(player); Fx.Untap(c); }", true)]
    [InlineData("using (Fx.ChangeTogether(player)) { } foreach (var c in cards) Fx.Untap(c);", true)]
    public void OnlyAnEnclosingScopeCoversTheWrite(string body, bool uncovered)
    {
        var tree = CSharpSyntaxTree.ParseText("class C { void F() { " + body + " } }");
        Assert.Equal(uncovered, GroupWrites.OutsideCheckpoint(tree.GetRoot()).Any());
    }
}
