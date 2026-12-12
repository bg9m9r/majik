using System.Reflection;
using Majik.Core.Abilities;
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
            .Select(method => (Method: method, Bypass: RegistrationBypass(method)))
            .Where(pair => pair.Bypass is not null)
            .Select(pair => $"{pair.Method.DeclaringType}.{pair.Method.Name} -> {pair.Bypass}");

        offenders.Should().BeEmpty("a printed frame registers through its face context");
        typeof(FrameBuildContext).GetConstructors(Declared).Should().OnlyContain(ctor =>
            ctor.GetParameters().Any(p => p.Name == "faceOrdinal" && p.ParameterType == typeof(int) && !p.IsOptional));
    }

    [Theory]
    [InlineData(nameof(DirectAbility))]
    [InlineData(nameof(EntryThroughHelper))]
    [InlineData(nameof(EntryThroughTwoHelpers))]
    [InlineData(nameof(CapturedAbility))]
    [InlineData(nameof(AbilityMethodReference))]
    [InlineData(nameof(DirectTrigger))]
    public void GuardFollowsUnscopedRegistrations(string mutation) =>
        RegistrationBypass(GetType().GetMethod(mutation, Declared)!).Should().NotBeNull();

    private static void DirectAbility(FrameBuildContext context, IAbility ability) =>
        context.Card.AddAbility(ability);

    private static void EntryThroughTwoHelpers(FrameBuildContext context, IReplacementEffect<ZoneMoveIntent> effect) =>
        EntryThroughHelper(context, effect);

    private static void EntryThroughHelper(FrameBuildContext context, IReplacementEffect<ZoneMoveIntent> effect) =>
        RegisterEntry(context.Build.Services.Replacements, effect);

    private static Action CapturedAbility(FrameBuildContext context, IAbility ability) =>
        () => context.Card.AddAbility(ability);

    private static Action<IAbility> AbilityMethodReference(FrameBuildContext context) =>
        context.Card.AddAbility;

    private static void DirectTrigger(FrameBuildContext context, ITriggeredAbility ability) =>
        context.Build.Services.Triggers.RegisterTriggeredAbility(ability);

    private static void RegisterEntry(ReplacementBus bus, IReplacementEffect<ZoneMoveIntent> effect) =>
        bus.Register(effect);

    private static MethodBase? RegistrationBypass(MethodBase root)
    {
        var pending = new Stack<MethodBase>();
        var visited = new HashSet<(Module, int)>();
        pending.Push(root);
        while (pending.TryPop(out var method))
        {
            if (!visited.Add((method.Module, method.MetadataToken))) continue;
            foreach (var target in Calls(method, constructors: true))
            {
                if (IsUnscopedRegistration(target)) return target;
                if (target.DeclaringType == typeof(FrameBuildContext)
                    && target.Name is nameof(FrameBuildContext.Add) or nameof(FrameBuildContext.Replace)
                        or nameof(FrameBuildContext.WhileOnBattlefield) or nameof(FrameBuildContext.AddPrintedActivation)) continue;
                // A characteristic mutation reconciles abilities from effects already
                // registered with the service. The frame supplies no new registration here.
                if (target.DeclaringType == typeof(ContinuousEffectsService)
                    && target.Name == nameof(ContinuousEffectsService.SyncAbilityGrants)) continue;
                if (target.DeclaringType == typeof(ContinuousEffectsService)
                    && target.Name == nameof(ContinuousEffectsService.SyncSelfAbilityGrants)) continue;
                if (target.DeclaringType == typeof(Majik.Core.Combat.CombatAbilities)
                    && target.Name == nameof(Majik.Core.Combat.CombatAbilities.HasFlying)) continue;
                // A duration compares power within the observer path, which
                // prevents synchronization of already-registered grants.
                if (target.DeclaringType == typeof(ContinuousEffectsService)
                    && target.Name == nameof(ContinuousEffectsService.PowerAtMost)) continue;
                if (target.Module == typeof(FrameDef).Module || target.Module == root.Module)
                    pending.Push(target);
            }
        }
        return null;
    }

    private static bool IsFrameOrNestedInFrame(Type? type) => type is not null &&
        (typeof(FrameDef).IsAssignableFrom(type) || IsFrameOrNestedInFrame(type.DeclaringType));

    private static bool IsUnscopedRegistration(MethodBase target) =>
        target.DeclaringType == typeof(Card) && target.Name.StartsWith("Add", StringComparison.Ordinal)
        || target.DeclaringType == typeof(ICard) && target.Name == nameof(ICard.AddAbility)
        || target.DeclaringType == typeof(CardBuildContext) && !target.IsSpecialName
        || target.DeclaringType == typeof(TriggerManager) && target.Name == nameof(TriggerManager.RegisterTriggeredAbility)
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

    private static IEnumerable<MethodBase> Calls(MethodBase method, bool constructors = false)
    {
        foreach (var (op, token) in CompiledCode.Instructions(method))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Ldftn && op != OpCodes.Ldvirtftn
                && !(constructors && op == OpCodes.Newobj)) continue;
            var target = method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(),
                method is MethodInfo info ? info.GetGenericArguments() : null);
            if (target is not null) yield return target;
        }
    }
}
