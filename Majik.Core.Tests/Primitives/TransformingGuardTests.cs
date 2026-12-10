using System.Reflection;
using System.Reflection.Emit;
using FluentAssertions;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Primitives;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

[Trait("Category", "Guard")]
public sealed class TransformingGuardTests
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static |
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    [Fact]
    public void OnlyTheSharedOperationTurnsAPermanent()
    {
        var offenders = typeof(MdfcState).Assembly.GetTypes()
            .Where(type => type != typeof(MdfcState) && type != typeof(Transforming))
            .SelectMany(type => type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            .Where(BypassesTransition)
            .Select(method => $"{method.DeclaringType}.{method.Name}");
        offenders.Should().BeEmpty("all battlefield transforms and converts belong to Transforming");
    }

    [Theory]
    [InlineData(nameof(Direct))]
    [InlineData(nameof(Callback))]
    public void TheGuardFindsBothRawCalls(string method) =>
        BypassesTransition(GetType().GetMethod(method, Declared)!).Should().BeTrue();

    private static void Direct(MdfcState state)
    {
        var alias = state;
        alias.Transform();
    }

    private static Action Callback(MdfcState state) => state.Turn;

    private static bool BypassesTransition(MethodBase method)
    {
        foreach (var (op, token) in CompiledCode.Instructions(method))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Ldftn && op != OpCodes.Ldvirtftn) continue;
            var target = method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(),
                method is MethodInfo info ? info.GetGenericArguments() : null);
            if (target?.DeclaringType == typeof(MdfcState) && target.Name is "Transform" or "Turn" or "set_OnTransformed")
                return true;
        }
        return false;
    }
}
