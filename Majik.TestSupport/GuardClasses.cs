using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Majik.TestSupport;

/// <summary>
/// Which test classes are guards, so that <c>tools/test-slot.sh --guards</c>
/// (<c>--filter Category=Guard</c>) runs all of them before a push (#5217).
/// <para>
/// A test class must carry <c>[Trait("Category", "Guard")]</c> when
/// </para>
/// <list type="number">
/// <item>its name ends as a guard's does (<see cref="GuardName"/>),</item>
/// <item>it keeps a list of exceptions in code, a static collection named as in
/// <see cref="ExceptionListName"/>, or</item>
/// <item>its compiled code, or a helper it calls in its own test project or in
/// this one, reads something that grows without the class being touched: every
/// type of an assembly, every field, property or method of a type, the files of
/// a directory, the repository (it looks for <c>Majik.sln</c>), the whole card
/// pool (<c>Search</c>, the embedded resource, a walk of
/// <c>ImplementedCardNames</c>), or a checked-in baseline
/// (<see cref="Ratchet"/>, <see cref="FolderSnapshot"/>,
/// <see cref="GeneratedTables"/>).</item>
/// </list>
/// <para>
/// A class the rule finds that is not a guard (a slow game gate, say) says so
/// itself with <c>[Trait("NotAGuard", "why")]</c>. There is no list here to
/// keep. What the rule cannot see (a hand-written list of cards in an ordinary
/// test) is marked by whoever writes it.
/// </para>
/// </summary>
public static class GuardClasses
{
    /// <summary>Class names that make a test class a guard whatever it reads.</summary>
    public static readonly Regex GuardName = new(
        "(Guard|Tripwire|Inventory|Ratchet|Ceiling|Baseline|Drift|Audit|Classification|Scan|Parity|AllowList)(Unit|Policy|Shape)?Tests?$");

    /// <summary>The names a hand-kept list of exceptions goes by.</summary>
    public static readonly Regex ExceptionListName = new(
        @"^(Broken|Known\w*|Allowed\w*|AllowList|NotYet\w*|Listed|Exempt|Unproved\w*)$");

    /// <summary>
    /// Helpers the walk does not enter: they sweep the engine to run or compare
    /// a game, so every test that plays one would count.
    /// </summary>
    private static readonly HashSet<string> GamePlumbing = new(StringComparer.Ordinal)
    {
        "TestGame", "LayerShadow", "LayerShadowBaseline", "StateFingerprint", "ProvingGames",
        "RealGameProbe", "RegistryStores", "NoChangeDetector",
    };

    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static
        | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The test classes of <paramref name="tests"/> the rule finds that carry
    /// neither trait, each with what was found.
    /// </summary>
    public static IReadOnlyList<string> Unmarked(Assembly tests) =>
        tests.GetTypes()
            .Where(IsTestClass)
            .Where(type => !IsMarked(type) && !HasTrait(type, "NotAGuard", null))
            .Select(type => (type, why: Why(type)))
            .Where(found => found.why is not null)
            .Select(found => $"{found.type.FullName}: {found.why}")
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Empty when every guard class is marked; else what to do.</summary>
    public static string Problems(Assembly tests)
    {
        var unmarked = Unmarked(tests);
        return unmarked.Count == 0
            ? ""
            : $"""
               {unmarked.Count} guard class(es) would be left out of tools/test-slot.sh --guards.
               Mark each [Trait("Category", "Guard")], or [Trait("NotAGuard", "why")] if it is not one
               (the rule is in Majik.TestSupport/GuardClasses.cs):
               {string.Join(Environment.NewLine, unmarked)}
               """;
    }

    /// <summary>Whether the class carries the trait the filter selects.</summary>
    public static bool IsMarked(Type type) => HasTrait(type, "Category", "Guard");

    /// <summary>Why the rule takes the class for a guard; null when it does not.</summary>
    public static string? Why(Type type)
    {
        if (GuardName.IsMatch(type.Name)) return "its name";
        if (ExceptionList(type) is { } list) return $"keeps the exception list {list}";

        var seen = new HashSet<MethodBase>();
        var open = new Queue<MethodBase>();
        void Add(MethodBase method)
        {
            if (seen.Add(method)) open.Enqueue(method);
        }

        for (var t = type; t is not null && t.Assembly == type.Assembly; t = t.BaseType)
            foreach (var method in MethodsOf(t)) Add(method);

        while (open.TryDequeue(out var method))
        {
            if (method.GetCustomAttribute<StateMachineAttribute>() is { } machine)
                foreach (var step in MethodsOf(machine.StateMachineType)) Add(step);

            var code = CompiledCode.Instructions(method).ToList();
            for (var i = 0; i < code.Count; i++)
            {
                var (op, token) = code[i];
                if (op == OpCodes.Ldstr)
                {
                    if (method.Module.ResolveString(token) == "Majik.sln")
                        return $"{Name(method)} looks for the repository";
                }
                else if (op.OperandType == OperandType.InlineMethod)
                {
                    var target = Resolve(method, token);
                    if (target?.DeclaringType is not { } owner) continue;
                    if (Sweep(target, owner, method, code, i) is { } sweep)
                        return $"{Name(method)} {sweep}";
                    if (Follows(owner, type)) Add(Definition(target));
                }
                else if (op == OpCodes.Ldsfld && Resolve(method.Module, token)?.DeclaringType is { } holder
                    && Follows(holder, type) && holder.TypeInitializer is { } initializer)
                {
                    Add(initializer);
                }
            }
        }

        return null;
    }

    private static string? ExceptionList(Type type)
    {
        for (var t = type; t is not null && t.Assembly == type.Assembly; t = t.BaseType)
        {
            var members = t.GetFields(Declared).Where(f => f.IsStatic).Select(f => (f.Name, Type: f.FieldType))
                .Concat(t.GetProperties(Declared)
                    .Where(p => p.GetMethod is { IsStatic: true })
                    .Select(p => (p.Name, Type: p.PropertyType)));
            foreach (var member in members)
            {
                if (member.Type != typeof(string) && member.Type.IsAssignableTo(typeof(System.Collections.IEnumerable))
                    && ExceptionListName.IsMatch(member.Name))
                    return member.Name;
            }
        }
        return null;
    }

    private static string? Sweep(
        MethodBase target, Type owner, MethodBase caller, List<(OpCode Op, int Token)> code, int at)
    {
        var name = target.Name;
        if (name is "GetTypes" or "GetExportedTypes" && (owner == typeof(Assembly) || owner == typeof(Module)))
            return "reads every type of an assembly";
        if (name is "GetFields" or "GetProperties" or "GetMethods" && (owner == typeof(Type) || owner == typeof(TypeInfo)))
            return $"calls Type.{name}";
        if (name is "GetFiles" or "EnumerateFiles" && (owner == typeof(Directory) || owner == typeof(DirectoryInfo)))
            return "lists the files of a directory";
        if (name == "GetManifestResourceStream")
            return "reads an embedded resource";
        if (name == "Search" && owner.Name is "ICardRepository" or "EmbeddedCardRepository")
            return "searches the card pool";
        if (owner.Name is nameof(Ratchet) or nameof(FolderSnapshot) or nameof(GeneratedTables))
            return $"reads a checked-in baseline ({owner.Name})";
        if (name is "get_All" or "get_FactoryBackedNames" && owner.Name == "ImplementedCardNames"
            && !AsksForOneName(caller, code, at))
            return "walks every implemented card";
        return null;
    }

    // ImplementedCardNames.All.Contains("X") and All.Should().Contain("X") are
    // questions about one card, not a walk of the pool.
    private static bool AsksForOneName(MethodBase caller, List<(OpCode Op, int Token)> code, int at)
    {
        if (at + 1 >= code.Count) return false;
        var (op, token) = code[at + 1];
        return op == OpCodes.Ldstr
            || (op.OperandType == OperandType.InlineMethod && Resolve(caller, token)?.Name == "Should");
    }

    private static bool Follows(Type owner, Type from) =>
        (owner.Assembly == from.Assembly || owner.Assembly == typeof(GuardClasses).Assembly)
        && owner != typeof(GuardClasses)
        && !GamePlumbing.Contains(Outermost(owner).Name);

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    private static string Name(MethodBase method) => $"{Outermost(method.DeclaringType!).Name}.{method.Name}";

    private static MethodBase Definition(MethodBase method) =>
        method is MethodInfo { IsGenericMethod: true } generic ? generic.GetGenericMethodDefinition() : method;

    private static IEnumerable<MethodBase> MethodsOf(Type type) =>
        type.GetMethods(Declared).Cast<MethodBase>()
            .Concat(type.GetConstructors(Declared))
            .Concat(type.GetNestedTypes(Declared).SelectMany(MethodsOf));

    private static MethodBase? Resolve(MethodBase caller, int token) =>
        caller.Module.ResolveMethod(
            token,
            caller.DeclaringType?.GetGenericArguments(),
            caller is MethodInfo { IsGenericMethod: true } m ? m.GetGenericArguments() : null);

    private static FieldInfo? Resolve(Module module, int token)
    {
        // A field of a generic type needs arguments the walk does not have.
        try { return module.ResolveField(token); }
        catch (ArgumentException) { return null; }
    }

    private static bool IsTestClass(Type type) =>
        type is { IsClass: true, IsAbstract: false }
        && type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
            .Any(m => m.CustomAttributes.Any(a => IsFact(a.AttributeType)));

    private static bool IsFact(Type? attribute) =>
        attribute is not null && (attribute.FullName == "Xunit.FactAttribute" || IsFact(attribute.BaseType));

    private static bool HasTrait(Type type, string name, string? value)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            foreach (var attribute in t.CustomAttributes)
            {
                if (attribute.AttributeType.FullName != "Xunit.TraitAttribute") continue;
                if ((string?)attribute.ConstructorArguments[0].Value == name
                    && (value is null || (string?)attribute.ConstructorArguments[1].Value == value))
                    return true;
            }
        }
        return false;
    }
}
