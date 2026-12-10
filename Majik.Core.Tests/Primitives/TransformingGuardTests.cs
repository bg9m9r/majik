using System.Reflection;
using System.Reflection.Emit;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Rules;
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

    [Fact]
    public void FramesUseTheFaceContextToRegisterBehaviour()
    {
        var offenders = typeof(FrameDef).Assembly.GetTypes()
            .Where(IsFrameOrNestedInFrame)
            .SelectMany(type => type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            .Where(method => Calls(method).Any(IsUnscopedRegistration))
            .Select(method => $"{method.DeclaringType}.{method.Name}");

        offenders.Should().BeEmpty("a printed frame registers through its face context");
        typeof(FrameBuildContext).GetConstructors(Declared).Should().OnlyContain(ctor =>
            ctor.GetParameters().Any(p => p.Name == "faceOrdinal" && p.ParameterType == typeof(int) && !p.IsOptional));
    }

    private static bool IsFrameOrNestedInFrame(Type? type) => type is not null &&
        (typeof(FrameDef).IsAssignableFrom(type) || IsFrameOrNestedInFrame(type.DeclaringType));

    private static bool IsUnscopedRegistration(MethodBase target) =>
        target.DeclaringType == typeof(Card) && target.Name.StartsWith("Add", StringComparison.Ordinal)
        || target.DeclaringType == typeof(ICard) && target.Name == nameof(ICard.AddAbility)
        || target.DeclaringType == typeof(CardBuildContext) && !target.IsSpecialName
        || target.DeclaringType == typeof(ReplacementBus) && target.Name.StartsWith("Register", StringComparison.Ordinal)
        || target.DeclaringType == typeof(ContinuousEffectsService) && target.Name == nameof(ContinuousEffectsService.Register)
        || target.DeclaringType == typeof(ZonePlayPermissions) && target.Name is "Add" or "WhileOnBattlefield";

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

    private static bool BypassesTransition(MethodBase method) =>
        Calls(method).Any(target => target.DeclaringType == typeof(MdfcState)
            && target.Name is "Transform" or "Turn" or "set_OnTransformed");

    private static IEnumerable<MethodBase> Calls(MethodBase method)
    {
        foreach (var (op, token) in CompiledCode.Instructions(method))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Ldftn && op != OpCodes.Ldvirtftn) continue;
            var target = method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(),
                method is MethodInfo info ? info.GetGenericArguments() : null);
            if (target is not null) yield return target;
        }
    }
}
