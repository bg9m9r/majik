using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Majik.Core.Analyzers;

/// <summary>
/// The ban lists a project is given (see the <c>BannedApi*.props</c> files)
/// decide which of the custom rules run in it: the engine's rules where
/// <see cref="Engine"/> is, the hand-set card zone where <see cref="Tests"/> is.
/// </summary>
public static class GuardLists
{
    public const string Engine = "BannedSymbols.txt";
    public const string Tests = "CountedBans.Tests.txt";

    /// <summary>The one-player pick (MJKB08) alone, for a project without the
    /// engine's other rules: the bot (#4784).</summary>
    public const string PlayerPick = "PlayerPickGuard.txt";

    internal static bool Has(AnalyzerOptions options, string list) =>
        options.AdditionalFiles.Any(f => Path.GetFileName(f.Path) == list);
}
