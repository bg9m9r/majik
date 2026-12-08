using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.CardData.SpellTemplates.Templates.Bespoke;
using Majik.Core.Effects;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.SpellTemplates.Templates.Bespoke;

public class ConvokeTemplateTests
{
    private readonly TestGame _game = new();
    // Real Scryfall reminder text — Convoke spells lead with this exact
    // parenthetical block; the OracleTextNormalizer strips it before the
    // post-strip effect templates see ctx.Text.
    private const string Reminder =
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)";

    private static CardEntity Entity(string name, string body, string manaCost = "{2}{W}") =>
        new()
        {
            Name = name,
            OracleText = Reminder + "\n" + body,
            ManaCost = manaCost,
            TypeLine = "Instant",
        };

    [Fact]
    public void RegistryBinds_PauseForReflection_Fog()
    {
        var def = OracleSpellBinder.Bind(
            Entity("Pause for Reflection",
                   "Prevent all combat damage that would be dealt this turn."),
            _game.Alice, o => o,
            effects: _game.Services.Effects,
            stack: _game.Services.Stack,
            replacements: _game.Services.Replacements,
            triggers: _game.Services.Triggers,
            eventBus: _game.Services.EventBus,
            zones: _game.Services.Zones,
            allowPartial: false);
        def.Should().NotBeNull("Pause for Reflection's Fog body binds in full under the convoke line, with a game's services");
    }

    [Fact]
    public void RegistryBinds_GatherCourage_PumpCreature()
    {
        var def = OracleSpellBinder.Bind(
            Entity("Gather Courage", "Target creature gets +2/+2 until end of turn.", "{G}"),
            _game.Alice, o => o,
            effects: _game.Services.Effects,
            stack: null);
        def.Should().NotBeNull("Gather Courage's pump body should bind through the registry");
        def!.TargetRequests.Should().NotBeEmpty();
    }

    [Fact]
    public void ASpellNoTemplateBindsUnderTheConvokeLine_HasNoDefinition()
    {
        // #4887 — no template reads Cut Short's text. The wrapper used to
        // give it a definition with no effect, so the spell was cast, paid
        // for and did nothing; a spell with no rules has no definition and
        // is not cast (CR 608.2).
        var def = OracleSpellBinder.Bind(
            Entity("Cut Short", "Destroy target planeswalker that was activated this turn or tapped creature."),
            _game.Alice, o => o,
            effects: _game.Services.Effects,
            stack: null);
        def.Should().BeNull();
    }

    /// <summary>
    /// #4887 — the wrapper accounts for what the template under the convoke
    /// line accounts for: Nissa's Expedition's search template asks for one
    /// land where the card says "up to two" (#4839), so the spell is not
    /// bound in full and is refused like the same text without convoke.
    /// </summary>
    [Fact]
    public void TheWrapper_AccountsForWhatItsInnerTemplateAccountsFor()
    {
        var convoke = OracleSpellBinder.Registry.OrderedTemplates.OfType<ConvokeTemplate>().Single();
        SpellBindContext Ctx(string name, string body) => new(Entity(name, body), _game.Alice, o => o,
            _game.Services.Effects, _game.Services.Stack, _game.Services.Replacements,
            _game.Services.Triggers, _game.Services.EventBus, _game.Services.Zones);

        var expedition = Ctx("Nissa's Expedition",
            "Search your library for up to two basic land cards, put them onto the battlefield tapped, then shuffle.");
        SpellTemplateCoverage.Unaccounted(convoke, expedition).Should().Contain("up to");
        OracleSpellBinder.Registry.TryBind(expedition, allowPartial: false).Should().BeNull();

        var courage = Ctx("Gather Courage", "Target creature gets +2/+2 until end of turn.");
        SpellTemplateCoverage.Unaccounted(convoke, courage).Should().BeEmpty();
        OracleSpellBinder.Registry.TryBind(courage, allowPartial: false).Should().NotBeNull();
    }

    [Fact]
    public void Template_RequiresRegistry_BeforeBinding()
    {
        // Bare ConvokeTemplate without SetRegistry must refuse — CanBind
        // returns false, so TryBind returns null. Prevents NRE at runtime
        // when a misconfigured pipeline tries to use the template.
        var bare = new ConvokeTemplate();
        var ctx = new SpellBindContext(
            new CardEntity { Name = "X", OracleText = Reminder + " Target creature gets +1/+1 until end of turn." },
            _game.Alice, o => o, _game.Services.Effects, null);
        bare.CanBind(ctx).Should().BeFalse();
        bare.TryBind(ctx).Should().BeNull();
    }

    [Fact]
    public void Template_DoesNotMatch_WithoutConvokePrefix()
    {
        // A card with the same body but no Convoke prefix on raw text must
        // not bind through this template — it gates on ctx.RawText, not
        // ctx.Text (which is already stripped).
        var ctx = new SpellBindContext(
            new CardEntity { Name = "Vanilla Fog", OracleText = "Prevent all combat damage that would be dealt this turn." },
            _game.Alice, o => o, _game.Services.Effects, null);
        // The template is registered, so we instantiate ours via the
        // registry instance (with its SetRegistry already called by the
        // static constructor of OracleSpellBinder.Registry).
        var template = OracleSpellBinder.Registry.OrderedTemplates
            .OfType<ConvokeTemplate>().FirstOrDefault();
        template.Should().NotBeNull();
        template!.TryBind(ctx).Should().BeNull();
    }

    [Theory]
    // Real Scryfall oracle text — these Convoke cards must all return
    // a definition from the live binder: ConvokeTemplate binds the body
    // through the template that reads it.
    [InlineData("Gather Courage",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nTarget creature gets +2/+2 until end of turn.")]
    [InlineData("Aerial Boost",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nTarget creature gets +2/+2 and gains flying until end of turn.")]
    [InlineData("Crowd's Favor",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nTarget creature gets +1/+0 and gains first strike until end of turn.")]
    [InlineData("Devouring Light",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nExile target attacking or blocking creature.")]
    [InlineData("Ephemeral Shields",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nTarget creature gains indestructible until end of turn.")]
    [InlineData("Meditation Puzzle",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nYou gain 8 life.")]
    [InlineData("Collective Nightmare",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nTarget creature gets -3/-3 until end of turn.")]
    [InlineData("Feral Incarnation",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nCreate three 3/3 green Beast creature tokens.")]
    [InlineData("Hour of Reckoning",
        "Convoke (Your creatures can help cast this spell. Each creature you tap while casting this spell pays for {1} or one mana of that creature's color.)\nDestroy all nontoken creatures.")]
    public void RealConvokeOracles_BindThroughRegistry(string name, string oracle)
    {
        var entity = new CardEntity
        {
            Name = name,
            OracleText = oracle,
            ManaCost = "{2}{W}",
            TypeLine = "Instant",
        };
        var def = OracleSpellBinder.Bind(
            entity, _game.Alice, o => o,
            effects: _game.Services.Effects,
            stack: null);
        def.Should().NotBeNull($"{name} should bind through the live registry");
    }
}
