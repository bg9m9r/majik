# Banned members (#4467)

Stops new code in `Majik.Core` and `Majik.Core.Api` from bypassing the replacement pipeline or the
CR 613 layer system (structural review, umbrella `docs/superpowers/specs/2026-12-07-engine-structural-review.md`,
sections 2.2 and 2.3).

| Diagnostic | Reports | Listed in |
| --- | --- | --- |
| `RS0030` (`Microsoft.CodeAnalysis.BannedApiAnalyzers`) | raw mutators and printed reads | `BannedSymbols.txt` |
| `MJKB01` (`ClassTypeTestAnalyzer`) | `is Creature`, `as Land`, `OfType<Planeswalker>()` and type patterns | the analyzer |
| `MJKB02` (`RawSetterAnalyzer`) | writes to `Player.LifeTotal` / `PoisonCounters` | the analyzer |

Each engine project has two tab-separated files, applied by `BannedApiBaselineSuppressor`:

- `BannedApiBaseline.tsv` — `symbol, file, count`: existing debt. One use over the count and every use
  of that symbol in that file is reported, so the build fails. Counts only go down.
- `BannedApiFunnels.tsv` — `symbol, file, reason`: the funnels and layered reads themselves. Add a row only
  for code that is the one way through, with the reason.

No `#pragma`, `[SuppressMessage]`, `NoWarn`, editorconfig severity or generated-code marker may silence a
ban; `BannedApiBaselineTests.NoBanIsSilencedOutsideTheBaseline` fails on any of them.

## When the build fails

Use the funnel or layered read the error names. For a card that may not be on the battlefield,
`CurrentTypes.HasType` / `HasSubtype` read the layers on the battlefield and the card's own types elsewhere
(cast face and CR 604.3 off-battlefield characteristics included).

## Lowering the baseline

After removing uses:

```bash
python scripts/banned-api-baseline.py --update
```

Then lower the same numbers in `Majik.Core.Tests/Analyzers/BannedApiBaselineTests.cs`. The script refuses to
raise a symbol's total (a moved or renamed file keeps it). Banning a new member needs `--allow-growth` once
and a new ceiling line.

On a merge conflict in a baseline, take either side and run `--update`.
