# Card data

The card pool, the loader, how a card gets its behaviour, legality, and keyword parsing. The rules an agent must follow are in `CLAUDE.md`; this file is the detail. Edit this file, not `CLAUDE.md`, when a change alters what it says.

The engine reads its pool (every card that at least one supported format lets into a deck, legal or restricted: Commander, Modern, Vintage, Standard, Pioneer, Pauper, Legacy; a card all of them ban or lack, such as Conspiracy, ante and dexterity cards, is left out by `CardPoolRule`; #5428, #4677, #4700, #4882) from a gzipped JSON resource embedded in `Majik.Core`:

- **Resource:** `Majik.Core/CardData/Embedded/modern-cards.json.gz` (its row count is `cards` in `Majik.Core/CardData/Catalog/summary.tsv`; the file keeps its old name). The format is `Majik.Core/CardData/CardSeed.cs`, shared by the loader and the exporter: the printed fields, plus `oracleId`, `firstSet`, `firstReleased`, `latestSet`, `layout`, `keywords`, `legalities`, `joinedPool` (the date of the refresh that added the row) and, for multi-faced cards, `faces`. The added fields describe the card for tools, clients and the deck check; no rule of play reads them (`CardEntity.ScryfallKeywords` is not `CardEntity.Keywords`), except the rule for new cards below.
- **Loader:** `Majik.Core/CardData/EmbeddedCardRepository.cs` — the only `ICardRepository` implementation. Reads the gzipped JSON into an in-memory `Dictionary<string, CardEntity>` once at startup. No database, no HTTP hop.
- **`IsImplemented` flag:** **computed at load time** from the `[CardName]` factory registry (`Majik.Core/CardData/ImplementedCardNames.cs`). The seed does not store it. No runtime mutation surface.
- **New cards are not playable without a definition** (`Majik.Core/CardData/NewCards.cs`, #4633): a card first released after 2026-06-23, or added by a later refresh, is refused by `CardImplementation.IsPlayable` until it has one, however much of its text the binders pick up. Nothing is listed by hand.

Because `IsImplemented` is computed from code, **a card PR that only adds a `[CardName]` factory does NOT need to regenerate `modern-cards.json.gz`** — the flag flips on automatically. This deliberately ends the binary-seed merge-conflict treadmill (every regen used to conflict with every other open card PR). Only regenerate the seed on a **Scryfall data refresh** (new cards / errata).

To refresh from a Scryfall bulk export (`default_cards`; download it outside the repository):

```bash
dotnet run --project Majik.Console -- export-modern-cards <path-to-bulk-file> \
  --diff Majik.Core/CardData/Embedded/modern-cards.json.gz --report <path-outside-the-repo>/seed-diff
```

`Majik.Console/Commands/ExportModernCardsCommand.cs` reads JSON Lines or a JSON array (gzipped or not), keeps the cards `CardPoolRule` keeps (the one place the rule is written), dedupes by name (highest `released_at` wins), writes the gzipped JSON, round-trips it through `EmbeddedCardRepository` as a sanity check, and with `--diff` writes the Markdown and TSV report (matched by Oracle id) for the refresh PR. A card banned in one supported format and legal or restricted in another stays. `export-modern-cards --filter-seed <seed>` applies the rule to a seed's own stored legalities, with no download (#5428). A sticker sheet is dropped, because it is not a card (CR 123.2). Commit the regenerated `.json.gz` (only needed on a data refresh, not per card PR).

For text-built permanents with multiple printed activations and no authoritative factory, `OracleActivatedAbilityBinder.BindPrinted` reads each unconditional pump or keyword activation separately (CR 113.2c, 602.1). A line accepted by the activated-frame grammar builds the same cost, targets and effect as a definition. The printed line labels the choice, including when two choices share a mana cost. The self-pump reader also handles restrictions and calculated values outside the grammar. Zone and keyword binders supply abilities such as channel, saddle and unearth alongside these choices.

## Legality is per format

Each row carries Scryfall's `legalities` per format (`CardEntity.Legalities`; read it through `LegalityIn(GameFormat)`). A game has a format (`GameOptions.Format`, `GameFacade.Format`; Modern by default). Legality is deck construction: `Majik.Core.Rules.DeckValidator` checks it and `Majik.Core.Api.DeckCheck`, which a client runs before building a game, adds the cards the engine cannot play. `GameFacade.Create` checks no deck and no rule of play refuses a card for its legality.

How a deck of a format is built is data too: `GameFormat.DeckRules()` (`DeckRules`: size, copy limit, whether the deck has a commander), which `DeckValidator` reads. Commander (`GameFormat.Commander`, CR 903.3 to 903.5, 702.124) is one such set: a deck list marks its commander or partner pair (`DeckListEntry.IsCommander`), and the check holds every card to their colour identity. Colour identity is card data, `CardEntity.Identity`, read once from the seed's `colorIdentity`; `ColorIdentityByRuleTests` recomputes it by rule over the pool. Banned cards are the seed's `commander` legality (Mana Crypt is refused, Sol Ring is not), and the pool holds the cards only Commander has (#4882); an Attraction card is no card of a deck (CR 717.2), and a sticker sheet is not a card, so the exporter leaves it out (CR 123.2). Do not add a second deck check for a format: add its `DeckRules`.

## Adding card behaviour

- **Definition (data, L5 #4623):** a card the definition records can say is a `public static CardDefinition Definition { get; }` on a `partial` `[CardName]` class in `Majik.Core/CardData/Defined/<CardName>.cs` (namespace `Majik.Core.CardData.Defined`; the 20 pilot cards, four of them in their old factory class, are the examples), written with `CardDefinition.Creature(...)`/`Instant(...)` and the node records of `Majik.Core/Definitions/`. It is built by `DefinitionBuild.Build` and nothing else: the binders, templates, JSON loader and cast-time lookup refuse it, and a class with a `Definition` and a hand-written `Create` or `Define()` fails the build (MJK006). The generator makes `Create(Player)` and the registry entry. A card whose lines need a node, a frame or a layout that does not exist yet is not defined by hand-built code: the first slice that needs it adds it with its game.
- **Named factory:** create a class under `Majik.Core/CardData/Factories/` with `[CardName("Card Name")]`. `Majik.Core.SourceGen.NamedCardFactoryGenerator` wires it into the dispatch table at build time — no manual registration.
- **Spell template:** for plain-vanilla spells the binders under `Majik.Core/CardData/SpellTemplates/` may already cover the oracle text via regex; check there first before writing a named factory.

Pacifism and Rancor install their attached effects through `CardBuildContext.ContinuousEffectWhileOnBattlefield` (CR 611.3a). Pacifism's combat rules and Rancor's boost follow the current attachment. Rancor's departure trigger and Utopia Sprawl's mana trigger are bound by zone. Sprawl also binds its as-enters color choice to the game's replacement bus (CR 614.12).

## Keyword parsing (data side, not gameplay)

`Majik.Core/CardData/Parsing/`:
- `KeywordRegistry` — catalog of known keywords (Official / Parameterized / Custom / CardName).
- `KeywordParser` — lightweight tokenizer used by the binders to recognize keyword lines on Scryfall oracle text.

Per-card behaviour lives in the named factories under `Majik.Core/CardData/Factories/` (dispatched via `[CardName]` attributes + `Majik.Core.SourceGen`) and the spell templates under `Majik.Core/CardData/SpellTemplates/`.

### Printed faces on a built card

A deck card, sideboard card or card built by name carries its physical print in `Card.PrintedDefinition`. The definition key is the pool Oracle ID. Index `Faces` in seed order. Reversible printings resolve to the ordinary row with that Oracle ID, including the three Dragon/Omen printings. A simulated copy of the game shares the record.

Flip printings (CR 710) build both halves through the face materializer. The battlefield object's flipped status selects its alternate name, types, text and stats. Its top half supplies its mana cost and colors. Copies carry both halves and select using the receiving permanent's own status. The missing-face ledger lists each unsupported printed paragraph.

`DefinitionBuild` handles the normal, transform, flip, modal double-faced, meld, Saga, Class and Case layouts; `DefinitionLayoutGuardTests` lists the pool's layouts it has no handler for, and that list only shrinks. A modal card is built as its front with both faces' abilities on their own face. The build adds no way to cast or play the back: the casting and land paths own that (#5485), and an instant or sorcery front is not an object that can enter the battlefield yet. A meld card is one printed face tied to its pair in `CardDefinition.Meld` (read from the card data, `MeldPairs`); the build refuses a meld card without its pair. The melded result is a card of its own, never a face of either front (CR 712.4). No meld action exists yet.

`Card.Definition` identifies a card whose behavior was built by L5. A factory or binder can carry the same printed fields while its existing implementation and proof gates govern play. Both routes use the same typed shell constructor. Physical printing comparisons and runtime characteristic comparisons run over the cards returned by the player deck build.

For a creature-to-creature transform print with the supported turn instructions, the deck build and definition build use the same face materializer. The reader supplies each ordinal's frames to the face materializer used by the normal build, copies and tokens. The missing-face ledger checks each transform paragraph against the pool row in face order. The face index records the source paragraph when a printed frame installs an ability. The guard compares the installed keyword, fixed mana outputs or typed activation with the printed instruction. An opaque registration needs a current real-game line proof. Unread text appears under its face and line, including the missing words in a partially registered keyword list. The playability gate still requires proof for every line.

The seed exporter preserves `color_indicator` separately from face colors, and reads printed defense on each face. The data refresh for #5481 matched the existing rows to the December 10, 2026 Scryfall Oracle Cards release by Oracle ID and face ordinal, and checked reversible rows against their individual printing IDs.

## Sagas

A Saga's chapter thresholds are abilities on the face that prints them. The
shared printed-line splitter supplies the numerals, including grouped chapters.
The five legacy effect bodies are a shrink-only baseline. A face with unread
chapter text stays refused until its body has a real-game proof (#3845).

`DefinitionBuild` reads every Saga face, of any layout, into data on the
definition (`PrintedSagaFaces`): one `ChapterDef` for each chapter line, with
the chapter numbers it names and the effect the grammar reads from it, read
ahead, and a Saga creature's keywords. `FaceDef.FinalChapter` is the greatest
number those lines name. A chapter whose effect the grammar cannot read is on
the card as an unread chapter: it still counts towards the final chapter
(CR 714.2d) and refuses the card. Deck cards of the pool are still built
by their factories or the binder.

Class and Case faces are read the same way, by the sections the line splitter
gives (`PrintedClassAndCaseFaces`). A `ClassLevelDef` is one level bar: its
level, its cost and the abilities under it (CR 716.2a); it feeds the one level
mechanism, `ClassState` and `ClassLevelUp`. A `CaseToSolveDef` is the "To solve"
line and its `ConditionDef`; it is the one way a permanent becomes solved
(`Permanent.IsSolved`, CR 719.3a). A `CaseSolvedDef` is the "Solved" section.
The permanent has a section's abilities only at that level or higher, or while
solved, and none of them once it has lost its abilities (`SectionGate`). Level
and solved belong to the permanent: neither is copied, and a new object has
neither. A line or condition the grammar cannot read refuses the card (#5544).
A section cannot hold a static or replacement ability yet (#5544).

Lore is a named counter kind. EntryCounters adds it to the incoming Saga
through the ordinary counter replacements (CR 122.6, 714.3a). Precombat main
adds it through CountersService as a turn-based action (CR 714.3b). Chapter
abilities match the committed counter event and use the ordinary trigger
queue and stack (CR 603.3, 714.2b). The sacrifice check uses the current
final chapter and the live pending and stack entries for that battlefield
object (CR 714.4, 704.5s). The facade exposes the counter kind as Lore.

An awaited entry asks for the starting chapter when the Saga has read ahead.
The deck gate refuses cards that print or grant read ahead until immediate
returns can also await that choice (#4801). Replay requires the original engine build. Snapshots and standalone log
recovery check the saved module identities of the engine and its API before
creating a game, including when the log is empty.
