using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AwaitedEntryAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "MJKB13";
    private const string BaselineFile = "awaited-entry-sites.tsv";
    private const string ZoneService = "Majik.Core.Services.ZoneService";
    private const string ZoneManager = "Majik.Core.Zones.ZoneManager";

    private static readonly DiagnosticDescriptor Rule = new(Id, "Synchronous battlefield entry",
        "Use the awaited battlefield-entry operation (CR 614.12) [{0}]",
        "ApiDesign", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var file = start.Options.AdditionalFiles.FirstOrDefault(f => Path.GetFileName(f.Path) == BaselineFile);
            var battlefield = start.Compilation.GetTypeByMetadataName("Majik.Core.Zones.ZoneType")?
                .GetMembers("Battlefield").OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue;
            if (file is null || battlefield is null) return;
            var report = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions
                .TryGetValue("build_property.EntryBaselineReport", out var flag) && flag == "true";
            var allowed = new HashSet<string>(StringComparer.Ordinal);
            if (!report && file.GetText(start.CancellationToken) is { } baseline)
                foreach (var line in baseline.Lines)
                    if (line.ToString().Split('\t') is { Length: 3 } fields
                        && fields[1].StartsWith("#55", StringComparison.Ordinal) && fields[2].Length != 0)
                        allowed.Add(fields[0]);
            start.RegisterOperationBlockAction(block => Scan(block, battlefield, allowed));
        });
    }

    private static void Scan(OperationBlockAnalysisContext block, object battlefield, HashSet<string> allowed)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var operation in block.OperationBlocks.SelectMany(root => root.DescendantsAndSelf()))
        {
            var (method, invocation) = operation switch
            {
                IInvocationOperation call => (call.TargetMethod, call),
                IMethodReferenceOperation reference => (reference.Method, null),
                _ => (null, null),
            };
            if (method is null || !CanEnter(method, invocation, battlefield)) continue;
            if (IsCommitSeam(block.OwningSymbol, method)) continue;
            var owner = block.OwningSymbol.GetDocumentationCommentId() ?? block.OwningSymbol.ToDisplayString();
            var text = string.Join(" ", operation.Syntax.DescendantTokens().Select(t => t.Text));
            var site = $"{owner}|{method.GetDocumentationCommentId()}|{text}";
            occurrences.TryGetValue(site, out var occurrence);
            occurrences[site] = ++occurrence;
            using var sha = SHA256.Create();
            var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(site))).Replace("-", "");
            var id = $"{hash}.{occurrence}";
            if (!allowed.Contains(id))
                block.ReportDiagnostic(Diagnostic.Create(Rule, operation.Syntax.GetLocation(), id));
        }
    }

    private static bool IsCommitSeam(ISymbol owner, IMethodSymbol called) =>
        (owner.ContainingType?.ToDisplayString(), owner.Name, called.Name) is
            // This caller rejects a battlefield source or destination before opening the group.
            (ZoneService, "MoveNonbattlefieldCards", "MoveCardsTo") or
            (ZoneService, "Commit", "MoveCard") or
            (ZoneService, "MoveBetweenZones", "MoveCard") or
            (ZoneManager, "MoveCard", "AddCard") or
            (ZoneManager, "MoveCard", "MoveCard");

    private static bool CanEnter(IMethodSymbol method, IInvocationOperation? call, object battlefield)
    {
        var type = method.ContainingType.ToDisplayString();
        var name = method.Name;
        if ((type is ZoneService or ZoneManager) && (name is "MoveCard" or "MoveCardTo"))
        {
            var destination = call?.Arguments.FirstOrDefault(arg => arg.Parameter?.Name == "toZone")?.Value;
            return Possible(destination, battlefield);
        }
        if (type == ZoneService && (name is "MoveCardsTo" or "PutOntoBattlefieldTapped"
            or "PutNewObjectOntoBattlefield" or "PutFaceDownOntoBattlefield" or "SwapAura"))
            return true;
        if (type == "Majik.Core.Primitives.Fx" && name == "ReturnFromGraveyardToBattlefield") return true;
        if (type == "Majik.Core.Tokens.TokenFactory" && name.StartsWith("Create", StringComparison.Ordinal)
            && !name.EndsWith("Async", StringComparison.Ordinal)) return true;
        if (type is ("Majik.Core.Zones.IZone" or "Majik.Core.Zones.Zone") && name is ("AddCard" or "InsertCardAt"))
            return ZoneMayBeBattlefield(call?.Instance, battlefield);
        return false;
    }

    private static bool ZoneMayBeBattlefield(IOperation? receiver, object battlefield) => receiver switch
    {
        IPropertyReferenceOperation { Property.ContainingType: { } type } property
            when type.ToDisplayString() == ZoneManager => property.Property.Name == "Battlefield",
        IInvocationOperation { TargetMethod.Name: "GetZone" } get
            when get.TargetMethod.ContainingType.ToDisplayString() == ZoneManager =>
                Possible(get.Arguments.FirstOrDefault()?.Value, battlefield),
        IConversionOperation conversion => ZoneMayBeBattlefield(conversion.Operand, battlefield),
        IObjectCreationOperation creation => Possible(creation.Arguments.FirstOrDefault()?.Value, battlefield),
        _ => true,
    };

    private static bool Possible(IOperation? value, object battlefield) =>
        value?.ConstantValue is not { HasValue: true } known || Equals(known.Value, battlefield);
}
