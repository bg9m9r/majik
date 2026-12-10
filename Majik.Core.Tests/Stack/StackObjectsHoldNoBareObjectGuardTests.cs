using System.Reflection;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Stack;
using Majik.Core.Targeting;
using Xunit;

namespace Majik.Core.Tests.StackObjects;

/// <summary>
/// #4579 (structural step 5.6) — CR 400.7, 608.2b: what a spell or ability on
/// the stack keeps of another object is that object (a <see cref="HeldTarget"/>,
/// an <see cref="ObjectRef"/>), never a bare card. A bare card is still there
/// after it has left and come back as a new object, and whoever reads it has to
/// remember to check; the class of defect this step closes.
/// <para>Every field of a stack object class that can carry a game object is
/// listed here with what it is. A new one fails this test until it is either a
/// <see cref="HeldTarget"/> / <see cref="ObjectRef"/> or listed with the reason
/// it names no object that can become another.</para>
/// </summary>
[Trait("Category", "Guard")]
public class StackObjectsHoldNoBareObjectGuardTests
{
    /// <summary>Fields that can carry an object and are not a target store.
    /// The list only shrinks.</summary>
    private static readonly Dictionary<string, string> Classified = new(StringComparer.Ordinal)
    {
        // The source: the card the spell is, or the object an ability is of. It
        // is read beside SourceObject, which names the object (CR 113.7a, 608.2h).
        ["Spell.Card"] = "the spell's card; SourceObject names the object",
        ["ActivatedAbility.Source"] = "the ability's source; SourceObject names the object",
        ["TriggeredAbility.Source"] = "the ability's source; SourceObject names the object",
        ["EquipActivatedAbility._equipmentSource"] = "the ability's source again, typed as a permanent",
        ["ProspectiveSpell.Card"] = "a spell being costed for the mana prompt: never on the stack",
        // The registered ability a firing was made from: an ability, not a game object.
        ["TriggeredAbility._firingOf"] = "the registered ability this firing is of",
        // The legacy declared-target wrappers (ITarget): shown, and remapped
        // for a copy of the game; resolution never reads them.
        ["Spell._targets"] = "legacy ITarget wrappers; resolution reads ChosenTargets",
        ["ActivatedAbility._targets"] = "legacy ITarget wrappers; resolution reads ChosenTargets",
        ["TriggeredAbility._targets"] = "legacy ITarget wrappers; resolution reads ChosenTargets",
        // What the effects were last built for: the resolved targets
        // (HeldTarget.Current) of one resolution, compared by reference only.
        ["Spell._effectsBuiltFor"] = "resolved targets of this resolution, compared only",
        // A stack entry as a target names the stack object itself.
        ["StackEntry.Object"] = "the stack object an entry is of",
        // Known defects, each with its open issue. Both cards keep "any target"
        // in a property only a test sets, so in a game the trigger chooses
        // nothing and does nothing; the cards are refused (no done record).
        // The fix declares the target as a TargetRequest, which makes it a
        // HeldTarget, and removes the property and its row here.
        ["BorosReckonerTrigger.RedirectTarget"] = "Majik-Gaming/majik#4072: target set by tests only",
        ["ScreamingNemesisTrigger.RedirectTarget"] = "Majik-Gaming/majik#4072: target set by tests only",
    };

    private static bool CanCarryAnObject(Type type)
    {
        if (typeof(Delegate).IsAssignableFrom(type)) return false;
        if (type == typeof(HeldTarget) || type == typeof(HeldTargets) || type == typeof(HeldTargetList)) return false;
        if (type == typeof(object) || typeof(ICard).IsAssignableFrom(type) || typeof(ITarget).IsAssignableFrom(type)
            || typeof(IStackObject).IsAssignableFrom(type))
            return true;
        if (type.IsArray) return CanCarryAnObject(type.GetElementType()!);
        return type.IsGenericType && type.GetGenericArguments().Any(CanCarryAnObject);
    }

    private static string NameOf(FieldInfo field)
    {
        var name = field.Name;
        // An auto-property's backing field reads as the property.
        if (name.StartsWith('<')) name = name[1..name.IndexOf('>')];
        return $"{field.DeclaringType!.Name}.{name}";
    }

    private static IEnumerable<FieldInfo> CarrierFields() =>
        typeof(IStackObject).Assembly.GetTypes()
            .Where(t => t.IsClass && typeof(IStackObject).IsAssignableFrom(t))
            .SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(f => CanCarryAnObject(f.FieldType));

    [Fact]
    public void EveryFieldOfAStackObjectThatCanCarryAnObject_IsClassified()
    {
        var unclassified = CarrierFields().Select(NameOf).Distinct().Where(n => !Classified.ContainsKey(n)).OrderBy(n => n).ToList();

        unclassified.Should().BeEmpty(
            "a spell or ability on the stack holds another object as a HeldTarget or an ObjectRef (CR 400.7, 608.2b); "
            + "a field that names no object that can become another is listed in Classified with the reason");
    }

    [Fact]
    public void NoClassifiedFieldIsStale()
    {
        var present = CarrierFields().Select(NameOf).ToHashSet(StringComparer.Ordinal);

        Classified.Keys.Where(k => !present.Contains(k)).Should().BeEmpty("a row for a field that is gone is removed");
    }

    [Fact]
    public void TheTargetsOfEveryStackObject_AreHeldTargets()
    {
        // The three target stores, by type: no parallel record of zone changes
        // beside a list of cards.
        Field(typeof(Majik.Core.Spells.Spell), "_chosen").FieldType.Should().Be(typeof(HeldTargetList));
        Field(typeof(Majik.Core.Abilities.ActivatedAbility), "_held").FieldType.Should().Be(typeof(HeldTargets));
        Field(typeof(Majik.Core.Abilities.TriggeredAbility), "_held").FieldType.Should().Be(typeof(HeldTargets));
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"{type.Name}.{name} is gone: name the field that holds its targets here.");
}
