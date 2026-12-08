# Deck validation

Each validated deck (Burn, Yawg, EldraziTron) has a generated table, `<deck>-validation.tsv`:
one row per printed line (line 0 is the card's characteristics) naming the tests
that prove it. `DeckValidationTableTests` keeps it honest.

## Keeping parallel PRs conflict-free (#4334)

Every shared file is shaped so that two PRs that prove different lines touch
different lines of text:

- The table has a fixed header, rows in a stable order, no totals. Regenerate it
  with `MAJIK_UPDATE_DECK_VALIDATION=1 dotnet test Majik.Core.Api.Tests -c Release --filter DeckValidationTableTests`
  and commit only the rows that changed.
- There is no gap count. Lines no test proves yet are listed in `UnprovedLines.cs`,
  one entry per line (`"Deck|Card|Line" = issue`), sorted. The guard fails when an
  unproved line is unlisted, when a listed line is now proved (delete the entry in
  the PR that proves it), or when the list is out of order. Closed-issue checking
  is opt-in online (`MAJIK_CHECK_DECK_VALIDATION_ISSUES=1`, needs `gh`); there is
  no offline way to know an issue's state.
- `CharacteristicsInAGameTests.NotYet` and `Majik.Bot.Tests/FullGameGate/NoChangeAllowList.cs`
  follow the same shape: one entry per line, sorted, each naming its issue.
- Mark proofs with `[Validates("Card", line)]`. Line 0 of a deck card is claimed only
  by `CharacteristicsInAGameTests`, never by a `[Validates]`.
- Put new proofs in a new test file per fix (for example `Fix4334FooInAGameTests.cs`),
  not in the shared `*RemainingLinesInAGameTests.cs` files, which stay as they are
  and get no new tests.
- Never keep a changelog in a source comment; history lives in git.

## Done records (#4886)

A card outside the validated decks is proved the same way: `[Validates("Card", line)]`
on real-game tests, by the card's name in the card data. Its done record
(`Majik.Core/CardData/Records/<card>.tsv`, one generated file per card) lists every
printed line with the tests that claim it, and the engine refuses the card until no
line is open. That holds for a card with no definition too (#4937): it is refused,
and gets its record file once a test claims a line of it. Line 0 comes from `CharacteristicsInAGameTests`, which runs for every
card a `[Validates]` names. Write the files with
`MAJIK_UPDATE_CARD_RECORDS=1 tools/test-slot.sh -- dotnet test Majik.Core.Api.Tests --filter "FullyQualifiedName~CardRecordGuardTests"`,
build again, and commit only the files of the cards you proved.
