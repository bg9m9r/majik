# Comprehensive Rules map (#5370)

`rules-map.tsv` says, for each rule of the Comprehensive Rules (2025-11-14) that governs play, which engine
types cite it, whether a real-game test cites it too, and which board item owns the gap. It exists so that a
mechanism gap is visible before many cards are proved on top of it. The rules text is not redistributed:
this folder holds rule numbers only.

| File | Written by | Says |
| --- | --- | --- |
| `rule-numbers.txt` | `extract-rule-numbers.py` (once per edition of the rules) | the rules of the map: sections 1 to 9, rules and lettered subrules, as numbers |
| `rule-owners.tsv` | by hand | rule (or section, or range) and the board item that owns the gap |
| `rules-map.tsv` | `tools/rules-map.sh`, or `MAJIK_UPDATE_RULES_MAP=1` | one row for each rule: `rule`, `status`, `mechanism`, `owner` |

## Level

One row for every number of `rule-numbers.txt`: each rule (`704.5`) and each lettered subrule (`704.5j`), 3183
in all. The code cites at the letter (of the 1025 rules that engine types cite, 569 are lettered), so the row is the lettered rule; the parent row is the rule's own text. A citation of `704.5` does
not credit `704.5j`, and the reverse. A section head (`704.`) is no rule and has no row.

## Status, derived from the code

A citation is `CR 704.5j`, `Rule 704.5j`, `rule 704.5j`, `SBA 704.5j` or `§704.5j` in any comment, string or doc
comment, a list after one marker (`CR 704.5, 704.6`, `CR 603.6a and 603.6b`), `a/b` and `a-c` for letters, and
a test name such as `Rule613_8a_...`. Files scanned: `Majik.Core`, `Majik.Core.Api`, `Majik.Bot` and the three
test projects `Majik.Core.Tests`, `Majik.Core.Api.Tests`, `Majik.Bot.Tests`.

| Status | Means |
| --- | --- |
| `proved in a game` | an engine type cites it and a real-game test cites it |
| `implemented` | an engine type cites it; no real-game test does |
| `tested only` | a real-game test cites it; no engine type does |
| `cited elsewhere` | only card definitions, the bot or a test that plays no game cite it |
| `not started` | nothing cites it |

* An **engine type** is the outermost type of a file of `Majik.Core` or `Majik.Core.Api`, except a card's own
  factory (`Majik.Core/CardData/Factories`, which is a card definition: it makes a rule `cited elsewhere`, not
  `implemented`). The binders, templates and keyword types are engine types.
* A **real-game test** is a test file (it holds a `[Fact]` or `[Theory]`) of `Majik.Core.Api.Tests` (real games
  through the facade) or of another test project that builds a game with `TestGame`, `GameBuilder` or
  `GameFacade`.
* `mechanism` names the (at most three) engine types with the most lines citing the rule, then `...` when
  more cite it. It is the types that cite, in order of weight, not a judgement of which one implements.
* `owner` is the board item of `rule-owners.tsv`, shown only while the rule is not `proved in a game`.

## What "cited" does and does not prove

A citation is a claim made in a comment, by whoever wrote the code or the test. It does not prove that the type
implements the rule, nor all of it (a type that cites `704.5` may do one case), nor that the test checks the rule
(a test file cites a rule in a comment and the game it plays may exercise it in passing). It does not see a rule that
is implemented and never cited, nor a number cited wrongly: the numbers cited that are no rule of the list are
printed by `tools/rules-map.sh --inventory FILE`. The map shows where nobody has even claimed to look: `not started`
in a rule that governs play is the first sign of a gap, `implemented` is a mechanism with no game that cites its
rule, `proved in a game` is the best this method can see. It is the table to read before building on a rule,
and a reason to open an item, not a verdict.

## Low churn

Rows are by rule, not by file or line, and carry no count and no line number. A pull request changes a row only
when its status, its (top three) mechanism types or its owner changes: citing an already-cited rule from a type
that is cited already changes nothing, and a new citation of a not started rule changes that one row.

## Commands

```bash
tools/rules-map.sh                          # regenerate, print the totals by section
tools/rules-map.sh --inventory FILE         # also write who cites what, and the numbers that are no rule
MAJIK_UPDATE_RULES_MAP=1 tools/test-slot.sh -- dotnet test Majik.Core.Api.Tests --filter "FullyQualifiedName~RulesMapGuardTests.TheMap_IsCurrent"
python Majik.Core.Api.Tests/RulesMap/extract-rule-numbers.py <path to the rules text> [--check]
```

`RulesMapGuardTests` (`Category=Guard`) fails when `rules-map.tsv` differs from what the code gives (it prints
the rows that differ and the command above), and when `rule-owners.tsv` names a rule, section or range that is
not in `rule-numbers.txt`. It needs no rules text. The table is listed in `scripts/generated-tables.tsv`, so
`tools/pr-refresh.sh` regenerates it when it drifts.

Adding an owner: a row `rules<TAB>#item<TAB>note`. `704.5` names that rule and all its lettered subrules, `612`
the whole of section 612, `704.5a-704.5c` a range of the list.
