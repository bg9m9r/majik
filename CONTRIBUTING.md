# Contributing to Majik (engine + server)

Thanks for your interest. This repo holds the C# / .NET 10 rules engine, server, bot, and console tooling that powers [majik.tech](https://majik.tech).

## Before you start

- Read [`README.md`](./README.md) for the project layout and common commands.
- Read [`CLAUDE.md`](./CLAUDE.md) for architecture (state machines, event bus, stack/priority/SBAs, abilities/effects, keyword pipeline).
- Game-logic decisions cite the official Magic: The Gathering Comprehensive Rules (2025-11-14) and reference rule numbers (e.g. `Rule 704.5j`). The Comp Rules text itself is **not redistributed in this repository** — download the latest TXT from <https://magic.wizards.com/en/rules> and (optionally) place it at `MagicCompRules 20251114.txt` (gitignored). [`RULES_REFERENCE.md`](./RULES_REFERENCE.md) indexes the most-touched rules.

## Development setup

```bash
# 1. Mongo (profiles, decks, matches)
docker compose -f docker-compose.dev.yml up -d

# 2. Build + test
dotnet build Majik.sln
dotnet test  Majik.sln

# 3. Server (REST + SignalR + OpenAPI on :5057)
dotnet run --project Majik.Server
```

The card pool (Modern, Legacy and Vintage) is embedded at `Majik.Core/CardData/Embedded/modern-cards.json.gz`; no seed step required.

## Adding card behaviour

Two paths, in order of preference:

1. **Spell template binder.** Check `Majik.Core/CardData/SpellTemplates/` first — many vanilla spells ("deal N damage to any target", etc.) are covered by oracle-text regex binders. No new code needed.
2. **Named factory.** For unique behaviour, add a class under `Majik.Core/CardData/Factories/` with `[CardName("Card Name")]`. `Majik.Core.SourceGen.NamedCardFactoryGenerator` wires it into the dispatch table at build time.

Adding a factory flips `IsImplemented` automatically — it is derived at load time from the `[CardName]` registry (`Majik.Core/CardData/ImplementedCardNames.cs`), so **you do not need to regenerate `modern-cards.json.gz` for a card PR.** That file is only regenerated on a Scryfall data refresh (new cards / errata):

```bash
dotnet run --project Majik.Console -- export-modern-cards <path-to-scryfall-bulk-file>
git add Majik.Core/CardData/Embedded/modern-cards.json.gz
```

## Tests

xUnit + FluentAssertions + Moq. ~5,975 tests across `Majik.Core.Tests`, `Majik.Core.Api.Tests`, `Majik.Server.Tests`, `Majik.Bot.Tests`.

```bash
dotnet test Majik.sln
dotnet test --filter "FullyQualifiedName~StateBasedActionsTests.LegendRule"
```

Rules code without a corresponding test in `Majik.Core.Tests/Rules/` will not be merged. Shared fixtures: `TestDataBuilder.cs` + `TestEventBus.cs` — use these instead of hand-rolling setup.

## Generated tables and counts that only fall

Many guards keep a checked-in table (one row per file, card or printed line) or a count that may only fall. They are built so that two pull requests do not meet on a line (#4869):

- **No total is checked in.** A count that only falls (the banned-API totals per symbol, the layer matrix's expected failures, the unproved three-seat rows, the refused ways to cast) is compared with the same count on `main`, read through git at test time (`Majik.TestSupport/Ratchet.cs`). Lower a count by removing the uses and their rows; there is no number to edit. Locally the comparison is with the merge base of `HEAD` and `origin/main` (`git fetch origin main` if the clone has none); CI sets `MAJIK_RATCHET_BASE=HEAD^1`, which is what the change is merged onto, in the merge queue too.
- **A rise still fails.** If it is intended (a newly banned member, a new matrix cell that records a defect), add the row the failure message prints to `Majik.TestSupport/ratchet-growth.tsv` (`ratchet, key, from, to, why`). It allows that one rise from exactly `from` on main, shows in the diff for the reviewer, and the guard asks for its removal once it is spent.
- **Tables merge row by row.** Install the merge driver once per clone:

  ```bash
  python scripts/merge-rows.py --install
  ```

  A merge or rebase then resolves the tables listed in `.gitattributes` by itself: a row changed on one side is taken, and in a count table the lower count wins when both sides lowered the same row. Without the driver, after a merge stopped on conflicts, `python scripts/merge-rows.py --resolve` does the same for every conflicted table and stages it. GitHub does not run merge drivers, so after each push to `main` a workflow (`.github/workflows/merge-rows.yml`, #4897) merges `main` into every open pull request whose only conflicts are in these tables and pushes the result: pull before you push again. It leaves alone a pull request with any other conflict, one where both sides changed a row that no count rule settles, and one from a fork; merge `main` locally for those.
- **When both sides changed the same row** (or the table's test fails after a merge), regenerate the table from the merged tree with its one command:

| Table | Regenerate |
|---|---|
| `*/BannedApiBaseline.tsv` | `python scripts/banned-api-baseline.py --update` |
| `Majik.Core.Tests/Zones/zone-funnel-sites.tsv` | `MAJIK_UPDATE_ZONE_FUNNEL_SITES=1`, filter `ZoneFunnelScanTests` |
| `Majik.Core.Tests/Effects/damage-funnel-sites.tsv` | `MAJIK_UPDATE_DAMAGE_FUNNEL_SITES=1`, filter `DamageFunnelScanTests` |
| `Majik.Core.Tests/Targeting/target-pool-sites.tsv` | `MAJIK_UPDATE_TARGET_POOL_SITES=1`, filter `TargetSpecInFactoriesGuardTests` |
| `Majik.Core.Tests/TestSupport/wall-clock-test-sites.tsv` | `MAJIK_UPDATE_WALL_CLOCK_SITES=1`, filter `WallClockInTestsGuardTests` |
| `Majik.Core.Tests/CardData/CostModifierInventory.tsv` | `MAJIK_UPDATE_COST_INVENTORY=1`, filter `CostModifierInventoryTests` |
| `Majik.Core/CardData/uncalled-overload-losses.tsv`, `Majik.Core.Tests/CardData/uncalled-overload-factories.txt` | `MAJIK_UPDATE_UNCALLED_OVERLOADS=1`, filter `UncalledOverloadGuardTests`; then rebuild (`Majik.Core` embeds `uncalled-overload-losses.tsv`: its cards are refused) |
| `Majik.Core.Tests/CardData/SpellTemplates/sweep-refusals.tsv` | `MAJIK_UPDATE_SWEEP_REFUSALS=1`, filter `TemplateRefusalGuardTests` |
| `Majik.Core/CardData/three-seat-proofs.tsv` | `MAJIK_UPDATE_THREE_SEAT_TABLE=1`, filter `ThreeSeatTableTests` |
| `Majik.Core.Api.Tests/DeckCoverage/*.tsv` | `MAJIK_UPDATE_DECK_COVERAGE=1`, filter `Category=DeckCoverage` |
| `Majik.Core.Api.Tests/DeckValidation/*-validation.tsv` | `MAJIK_UPDATE_DECK_VALIDATION=1`, filter `DeckValidationTableTests` |
| `Majik.Core/CardData/Records/*.tsv` (one file per card) | `MAJIK_UPDATE_CARD_RECORDS=1`, filter `CardRecordGuardTests`, then build again |
| `Majik.Core.Api.Tests/DeckCardBehaviour/*-inventory.tsv` | `MAJIK_UPDATE_ENTERS_INVENTORY=1`, `MAJIK_UPDATE_TRIGGERED_MAY_INVENTORY=1`, `MAJIK_UPDATE_SWEEPER_INVENTORY=1` or `MAJIK_UPDATE_HAND_CHOICE_INVENTORY=1`, filter the inventory's test class |

Two snapshots are not row tables. They are folders with one JSON file for each record (#4898), so changes to different cards, schemas or paths do not meet and no merge driver is needed:

| Snapshot | Regenerate |
|---|---|
| `Majik.Core.Tests/CardData/Definitions/golden/` (one file per card with a JSON definition) | `MAJIK_REGEN_JSON_PARITY=1`, filter `JsonCardDefToCardDefParityTests` |
| `Majik.Server.Tests/Snapshots/openapi/` (one file per schema and per path, `document.json` for the rest) | `MAJIK_REGEN_OPENAPI=1`, filter `OpenApiContractDriftTests` |

When both sides changed the same file, regenerate from the merged tree. A branch from before the split conflicts on the old single file (`json-carddef-parity.txt`, `openapi.v1.json`): delete it and regenerate. `tools/pr-refresh.sh <PR>` does both.

Each is one line, for example `MAJIK_UPDATE_ZONE_FUNNEL_SITES=1 tools/test-slot.sh -- dotnet test Majik.Core.Tests --filter "FullyQualifiedName~ZoneFunnelScanTests"`. The lists kept by hand (`BannedApiFunnels.tsv`, `source-zone-checks.tsv`, `NotCastableSpells.txt`) have no command: their guard names the row to change. The per-deck summary of the built-in decks is not checked in: `BuiltInDeckCoverageTests` writes it to its output and to the CI job summary.

A new guard with a count follows the same rules: no checked-in total, one row per key in a sorted table, a regenerate switch, a line in `.gitattributes` and in `scripts/merge-rows.py`, and its generator in `tools/pr-refresh.sh` (`tools/pr-refresh.tests.sh` fails otherwise).

## PR conventions

- Branch from `main`.
- Conventional Commits style for titles (`feat:`, `fix:`, `chore:`, `feat(card):`, `feat(rules):`, etc.).
- Cite rule numbers in code comments and PR descriptions for rules-engine changes.
- Keep PRs small and focused — one card / one rule / one bug per PR is ideal.
- CI must be green before merge.
- Parse an edited workflow file (`.github/workflows/*.yml`) with any YAML parser before pushing: a file GitHub cannot parse never reports its required check, and the pull request stays blocked.

## Sign your commits (DCO)

This project uses the [Developer Certificate of Origin](https://developercertificate.org/) (DCO). Every commit must carry a `Signed-off-by` trailer asserting you have the right to submit the change under the project's Apache-2.0 license.

```bash
git commit -s -m "your message"      # the -s adds the trailer
```

The trailer looks like:

```
Signed-off-by: Your Name <your.email@example.com>
```

If you forget, amend the last commit:

```bash
git commit --amend -s --no-edit
```

For a branch with several commits, rebase and sign all of them:

```bash
git rebase --signoff main
```

By signing off you confirm:

- The contribution was created in whole or part by you, **or**
- You have permission to submit it under the open-source license indicated, **or**
- The contribution was provided to you by someone who certified one of the above, and you have not modified it.

## Licensing of contributions

Per Apache-2.0 §5, any contribution you submit is licensed under the same Apache-2.0 terms as the rest of the project. You retain copyright in your work; you grant the project the rights set out in the license. No separate CLA.

## Magic: The Gathering Fan Content

This engine exists under the [Wizards Fan Content Policy](https://company.wizards.com/en/legal/fancontentpolicy). Contributions must not push the project outside that policy:

- No monetisation, ads, paywalls, or commercial branding in the server or APIs.
- Bundled card metadata (Scryfall) and the comp rules text are Wizards' property — never re-license, and don't replace the Fan Content disclaimer in [`NOTICE`](./NOTICE).
- Don't add Wizards artwork to the repo.

## Reporting issues

Use GitHub issues on this repo for engine, server, bot, and card bugs. UI bugs go to [`majik.portal`](https://github.com/bg9m9r/majik.portal).
