using FluentAssertions;
using Majik.Core.Events;
using Majik.TestSupport;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Costs;

[Trait("Category", "Guard")]
public sealed class TriggeredManaBindingGuardTests
{
    // CR 605.1b / 605.4a. Include the bodies of resolution delegates: a
    // temporary ability can be absent even from a scan of every printed face.
    [Fact]
    public void EveryOrdinaryListenerForAManaActivationHasANonManaEffect()
    {
        var tree = Ratchet.Working;
        var uses = new List<string>();
        foreach (var path in tree.Files("Majik.Core").Where(p => p.EndsWith(".cs", StringComparison.Ordinal)))
        {
            var code = tree.Read(path)!;
            if (!code.Contains(nameof(ManaAbilityActivatedEvent), StringComparison.Ordinal)) continue;
            var syntax = CSharpSyntaxTree.ParseText(code).GetRoot();
            foreach (var name in syntax.DescendantNodes().OfType<IdentifierNameSyntax>()
                         .Where(n => n.Identifier.ValueText == nameof(ManaAbilityActivatedEvent)))
            {
                var method = name.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                uses.Add($"{Path.GetFileName(path)}:{method?.Identifier.ValueText}");
            }
        }

        uses.Should().BeEquivalentTo(new[]
        {
            "ManaAbilityActivator.cs:ProduceBase",       // publishes the event
            "TriggeredManaAbility.cs:",                  // immediate registration
            "ManabarbsFactory.cs:Create",                // damage
            "ForbiddenOrchardFactory.cs:Create",         // targeted Spirit token
            "OracleTriggeredAbilityBinder.cs:Bind",      // the same targeted Spirit
        }, "a new mana-producing listener, including one installed on resolution, belongs in TriggeredManaAbility");
    }
}
