using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4225 — "At the beginning of your &lt;step&gt;" (CR 503.1a, 505.1, 513.1)
/// is the turn of the permanent's current controller (CR 108.4, 110.2), and
/// the "you" in what it does is the ability's controller, the player who
/// controlled the source when it triggered (CR 603.3a).
/// <see cref="Majik.Core.Abilities.Triggers.OnStepBegin"/> reads the source's
/// controller as the step begins; the ability's controller is stamped per
/// firing (<see cref="Majik.Core.Abilities.TriggeredAbility.ControllerWhenTriggered"/>)
/// and reaches the effects as <c>rc.Controller</c>.
///
/// <para>The guard: every triggered ability built in Majik.Core with an
/// <c>OnStepBegin(player, …)</c> condition has effects that do not use that
/// build-time player. A stolen permanent's upkeep trigger must not draw or
/// cost life for its owner. Read the controller from the resolution context
/// (<c>rc.Controller</c>) and a card's owner from the card
/// (<c>card.Owner</c>).</para>
/// </summary>
public sealed class StepTriggerYouGuardTests(ITestOutputHelper output)
{
    /// <summary>Files whose step trigger still uses the build-time player in
    /// its effects, with their item. Shrink-only.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal);

    [Fact]
    public void EveryStepTriggerEffect_ReadsTheControllerFromTheResolution()
    {
        var sites = Sites().ToList();
        output.WriteLine($"{sites.Count} step triggers");
        foreach (var s in sites) output.WriteLine($"{s.File}: {s.Player}{(s.UsesIt ? "  USES IT" : "")}");

        sites.Count.Should().BeGreaterThan(40, "the inventory finds the step triggers");
        var offenders = sites.Where(s => s.UsesIt).Select(s => s.File).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        offenders.Except(Known.Keys).Should().BeEmpty(
            "a \"your <step>\" trigger's effects read \"you\" from the resolution (rc.Controller, CR 603.3a), not the player it was built for");
        Known.Keys.Except(offenders).Should().BeEmpty("the list only shrinks");
    }

    /// <summary>The guard's reader finds a captured player in an effect.</summary>
    [Fact]
    public void TheReader_FindsAnEffectThatUsesTheBuiltForPlayer()
    {
        const string bad = """
            var upkeepEffect = Effect.WithContext("x", rc => { owner.LoseLife(1); });
            var trigger = new TriggeredAbility(
                source: card,
                controller: owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { upkeepEffect });
            """;
        const string good = """
            var upkeepEffect = Effect.WithContext("x", rc => { rc.Controller.LoseLife(1); card.Owner!.GainLife(0); });
            var trigger = new TriggeredAbility(
                source: card,
                controller: owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { upkeepEffect });
            """;
        SitesIn("bad.cs", bad).Single().UsesIt.Should().BeTrue();
        SitesIn("good.cs", good).Single().UsesIt.Should().BeFalse();
    }

    private sealed record Site(string File, string Player, bool UsesIt);

    private static IEnumerable<Site> Sites()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        foreach (var f in Directory.GetFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            if (!text.Contains("OnStepBegin(", StringComparison.Ordinal)) continue;
            foreach (var s in SitesIn(Path.GetFileName(f), text)) yield return s;
        }
    }

    private static readonly Regex StepCondition = new(@"OnStepBegin\(\s*(\w+)\s*,", RegexOptions.CultureInvariant);
    private static readonly Regex Effects = new(@"\beffects\s*:", RegexOptions.CultureInvariant);
    private static readonly Regex Identifier = new(@"\b[A-Za-z_]\w*\b", RegexOptions.CultureInvariant);

    private static IEnumerable<Site> SitesIn(string file, string text)
    {
        var code = Code(text);
        foreach (Match m in StepCondition.Matches(code))
        {
            var player = m.Groups[1].Value;
            if (player == "Player") continue; // the declaration itself
            var call = EnclosingCall(code, m.Index, "new TriggeredAbility(")
                ?? EnclosingCall(code, m.Index, "new DelayedTriggeredAbility(");
            if (call is null) continue;
            // A trigger that works only off the battlefield (Squee, Arclight
            // Phoenix in a graveyard) has no permanent: its "you" is the
            // card's owner, the player it was built for (CR 108.3, 603.3a).
            if (Regex.Match(call, @"activeZones\s*:\s*new\[\]\s*\{([^}]*)\}") is { Success: true } zones
                && !zones.Groups[1].Value.Contains("Battlefield", StringComparison.Ordinal)) continue;
            var effects = Effects.Match(call);
            if (!effects.Success) continue;
            var expr = ArgumentAt(call, effects.Index + effects.Length);
            var used = Uses(expr, player);
            foreach (Match id in Identifier.Matches(expr))
                if (Declaration(code, id.Value) is { } decl && Uses(decl, player)) used = true;
            yield return new Site(file, player, used);
        }
    }

    private static bool Uses(string text, string player) =>
        Regex.IsMatch(text, @"(?<![\w.])" + Regex.Escape(player) + @"\b");

    /// <summary>The source without comment lines.</summary>
    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    /// <summary>The text of the innermost <paramref name="opener"/> call that
    /// contains <paramref name="at"/>, through its closing parenthesis.</summary>
    private static string? EnclosingCall(string code, int at, string opener)
    {
        var start = code.LastIndexOf(opener, at, StringComparison.Ordinal);
        while (start >= 0)
        {
            var open = start + opener.Length - 1;
            var close = Matching(code, open);
            if (close > at) return code.Substring(start, close - start + 1);
            start = start == 0 ? -1 : code.LastIndexOf(opener, start - 1, StringComparison.Ordinal);
        }
        return null;
    }

    /// <summary>The argument starting at <paramref name="from"/>, up to the
    /// next comma or closing parenthesis at its own depth.</summary>
    private static string ArgumentAt(string call, int from)
    {
        var depth = 0;
        for (var i = from; i < call.Length; i++)
        {
            var c = call[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']')
            {
                if (depth == 0) return call[from..i];
                depth--;
            }
            else if (c == ',' && depth == 0) return call[from..i];
        }
        return call[from..];
    }

    /// <summary>The statement declaring local <paramref name="name"/>
    /// (<c>var name = …;</c>), or null.</summary>
    private static string? Declaration(string code, string name)
    {
        var m = Regex.Match(code, @"\b(?:var|IEffect|Effect)\s+" + Regex.Escape(name) + @"\s*=");
        if (!m.Success) return null;
        var depth = 0;
        for (var i = m.Index + m.Length; i < code.Length; i++)
        {
            var c = code[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') depth--;
            else if (c == ';' && depth == 0) return code[m.Index..i];
        }
        return null;
    }

    private static int Matching(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '(') depth++;
            else if (code[i] == ')' && --depth == 0) return i;
        }
        return code.Length;
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
