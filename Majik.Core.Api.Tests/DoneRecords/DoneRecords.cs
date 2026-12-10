using System.Reflection;
using System.Runtime.CompilerServices;
using Majik.Core.CardData;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.DoneRecords;

/// <summary>
/// #4886 — the done record of every card with a definition, and of every other
/// card a test claims a line of (#4937), as the tests and the card data give
/// it: each printed line (<see cref="DeckValidation.DeckValidation.Lines"/>)
/// with the real-game tests that claim it (<see cref="DeckValidation.ValidatesAttribute"/>,
/// and line 0 from <see cref="DeckValidation.CharacteristicsInAGameTests"/>).
/// The files under <c>Majik.Core/CardData/Records/</c> are this, written out;
/// <see cref="CardRecordGuardTests"/> keeps them equal.
/// </summary>
public static class DoneRecords
{
    /// <summary>The variable that makes the guard write the files.</summary>
    public const string UpdateVariable = "MAJIK_UPDATE_CARD_RECORDS";

    /// <summary>The folder of the record files in the source tree.</summary>
    public static string Folder([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "Majik.Core", "CardData", "Records"));

    /// <summary>The record of each card that has one, by card name: every card
    /// with a definition, and every other card a test claims a line of (#4937).</summary>
    public static IReadOnlyDictionary<string, CardRecord> Expected()
    {
        var proofs = DeckValidation.DeckValidation.Proofs();
        var claimed = proofs.Select(g => EmbeddedCardRepository.Shared.GetByName(g.Key.Card)).OfType<CardEntity>();
        return Expected(proofs, CardRecords.CardsWithADefinition().Concat(claimed).DistinctBy(row => row.Name, StringComparer.Ordinal));
    }

    /// <summary>The records these claims and these printed cards give.</summary>
    public static IReadOnlyDictionary<string, CardRecord> Expected(
        ILookup<(string Card, int Line), string> proofs, IEnumerable<CardEntity> cards) =>
        cards.ToDictionary(row => row.Name, row => Of(row, proofs), StringComparer.Ordinal);

    /// <summary>One card's record from its printed lines and the claims on them.</summary>
    public static CardRecord Of(CardEntity row, ILookup<(string Card, int Line), string> proofs) =>
        new(row.Name, CardRecords.TextHash(row), DeckValidation.DeckValidation.Lines(row)
            .Select(l => new CardRecordLine(l.Line,
                proofs[(row.Name, l.Line)].Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList(), l.Text))
            .ToList());

    /// <summary>
    /// What differs between the records expected and the files of
    /// <paramref name="folder"/>: a card with no file, a file that is not the
    /// record (a test that is gone, a line that changed, a hash that no
    /// longer matches), a file of no card. Empty when they agree.
    /// </summary>
    public static IReadOnlyList<string> Differences(IReadOnlyDictionary<string, CardRecord> expected, string folder)
    {
        var problems = new List<string>();
        var files = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.tsv").Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string?>(StringComparer.Ordinal);
        foreach (var (card, record) in expected.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var file = CardRecords.FileName(card);
            if (!files.Remove(file))
            {
                problems.Add($"{card}: no record ({file})");
                continue;
            }
            var actual = File.ReadAllText(Path.Combine(folder, file)).ReplaceLineEndings("\n");
            var wanted = CardRecords.Format(record);
            if (actual == wanted) continue;
            var gone = actual.Split('\n').Except(wanted.Split('\n')).FirstOrDefault();
            var added = wanted.Split('\n').Except(actual.Split('\n')).FirstOrDefault();
            problems.Add($"{card}: {file} is not its record. File: '{gone}'. Now: '{added}'");
        }
        problems.AddRange(files.OrderBy(f => f, StringComparer.Ordinal).Select(f => $"{f}: a record of no card with a definition or a claimed line"));
        return problems;
    }

    /// <summary>Writes the files of <paramref name="expected"/> and removes every other.</summary>
    public static void Write(IReadOnlyDictionary<string, CardRecord> expected, string folder)
    {
        Directory.CreateDirectory(folder);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (card, record) in expected)
        {
            var file = CardRecords.FileName(card);
            keep.Add(file);
            var path = Path.Combine(folder, file);
            var text = CardRecords.Format(record);
            if (!File.Exists(path) || File.ReadAllText(path).ReplaceLineEndings("\n") != text) File.WriteAllText(path, text);
        }
        foreach (var path in Directory.GetFiles(folder, "*.tsv"))
        {
            if (!keep.Contains(Path.GetFileName(path))) File.Delete(path);
        }
    }

    /// <summary>
    /// Whether the test a record names plays a real game: it is a test of
    /// this assembly, and its class reaches the game facade or the shared
    /// game harness (a real game built by <c>GameBuilder</c>) through the
    /// code it calls. A test that only inspects a definition does not.
    /// </summary>
    public static bool IsARealGameTest(string proof, out string why)
    {
        var dot = proof.IndexOf('.', StringComparison.Ordinal);
        var type = dot < 0 ? null : TestClasses.Value.GetValueOrDefault(proof[..dot]);
        var method = type?.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == proof[(dot + 1)..]);
        if (type is null || method is null)
        {
            why = "no such test";
            return false;
        }
        if (!method.GetCustomAttributes().Any(a => a is Xunit.FactAttribute))
        {
            why = "not a test";
            return false;
        }
        // A test that does not run, or that passes while the engine is wrong
        // (ExpectedFailure), proves nothing. A RefusedCard marker is no such
        // test: it runs the test as written once no other rule refuses the card.
        if (method.GetCustomAttributes().OfType<Xunit.FactAttribute>().Any(a => !string.IsNullOrEmpty(a.Skip)))
        {
            why = "the test is skipped";
            return false;
        }
        if (TypesUsedBy(method).Any(NotAProof.Contains))
        {
            why = "the test is marked as an expected failure";
            return false;
        }
        if (!ReachesAGame(type))
        {
            why = "its class never builds a game through GameFacade or TestGame";
            return false;
        }
        why = "";
        return true;
    }

    private static readonly Lazy<Dictionary<string, Type>> TestClasses = new(() =>
        typeof(DoneRecords).Assembly.GetTypes().Where(t => !t.IsNested)
            .GroupBy(t => t.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal));

    private static readonly HashSet<Type> GameEntryPoints = [typeof(GameFacade), typeof(TestGame)];

    private static readonly HashSet<Type> NotAProof = [typeof(ExpectedFailure)];

    private static readonly Dictionary<Type, bool> Reaches = new();

    // The class itself, or a helper of this assembly it uses that is not a
    // test class (a table, a harness), builds the game.
    private static bool ReachesAGame(Type start)
    {
        lock (Reaches)
        {
            if (Reaches.TryGetValue(start, out var known)) return known;
            var used = TypesUsedBy(start).ToHashSet();
            var found = used.Overlaps(GameEntryPoints)
                || used.Where(t => t.Assembly == typeof(DoneRecords).Assembly).Select(Outermost).Distinct()
                    .Where(helper => helper != start && !IsATestClass(helper))
                    .Any(helper => TypesUsedBy(helper).Any(GameEntryPoints.Contains));
            return Reaches[start] = found;
        }
    }

    private static bool IsATestClass(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Any(m => m.GetCustomAttributes().Any(a => a is Xunit.FactAttribute));

    private static Type Outermost(Type type)
    {
        while (type.DeclaringType is { } outer) type = outer;
        return type.IsGenericType ? type.GetGenericTypeDefinition() : type;
    }

    // The declaring types of every member a class's code calls or constructs,
    // its nested types (lambdas, async state machines) included.
    private static IEnumerable<Type> TypesUsedBy(Type type)
    {
        var types = new List<Type> { type };
        for (var i = 0; i < types.Count; i++) types.AddRange(types[i].GetNestedTypes(All));
        return types.SelectMany(t => t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)).SelectMany(m => TypesUsedBy(m, t)));
    }

    // The same for one test method: its own body and, for an async test, the
    // state machine the compiler made of it.
    private static IEnumerable<Type> TypesUsedBy(MethodInfo test)
    {
        var own = TypesUsedBy(test, test.DeclaringType!);
        return test.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType is { } machine
            ? own.Concat(TypesUsedBy(machine))
            : own;
    }

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static IEnumerable<Type> TypesUsedBy(MethodBase member, Type t)
    {
        byte[]? il;
        try { il = member.GetMethodBody()?.GetILAsByteArray(); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { yield break; }
        if (il is null) yield break;
        for (var at = 0; at + 4 < il.Length; at++)
        {
            // call, callvirt, newobj: each is followed by a method token.
            if (il[at] is not (0x28 or 0x6F or 0x73)) continue;
            Type? used = null;
            try
            {
                used = member.Module.ResolveMethod(BitConverter.ToInt32(il, at + 1),
                    t.IsGenericType ? t.GetGenericArguments() : null,
                    member is MethodInfo { IsGenericMethod: true } ? member.GetGenericArguments() : null)?.DeclaringType;
            }
            catch (Exception e) when (e is ArgumentException or BadImageFormatException or MissingMemberException or TypeLoadException or NotSupportedException)
            {
                // Not a method token at this offset.
            }
            if (used is not null) yield return used.IsGenericType ? used.GetGenericTypeDefinition() : used;
        }
    }
}
