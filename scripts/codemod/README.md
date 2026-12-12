# Codemod harness (#5367)

A Roslyn runner for mechanical sweeps over the engine's sources. A change that
reads the same way at hundreds of sites (a mechanism change applied to the
card factories, a call renamed, a captured player read off the resolution) is
written once as a **rewrite** and run over the code, instead of being cut into
slices for agents.

## The rule

> A change that edits more than about 20 call sites in the same way is made
> with this harness, in one pull request. It is not cut into agent slices.

What the harness cannot decide it reports as a skipped site with the reason and
the line; those sites are the part for a person (or for a second rewrite). Agent
slices are for judgement, never for typing the same edit 300 times.

## Run it

From the repository root. The first run restores and builds a small project.

```bash
dotnet run --project scripts/codemod -- --list
dotnet run --project scripts/codemod -- --rewrite you-from-resolution \
    --path Majik.Core/CardData/Factories --dry-run            # counts, nothing written
dotnet run --project scripts/codemod -- --rewrite you-from-resolution \
    --path Majik.Core/CardData/Factories --dry-run --diff     # and the changed lines
dotnet run --project scripts/codemod -- --rewrite you-from-resolution \
    --path Majik.Core/CardData/Factories --limit 40           # write the first 40 sites
dotnet run --project scripts/codemod -- --rewrite you-from-resolution \
    --path Majik.Core/CardData/Factories                      # write all of it
```

| Option | Meaning |
|---|---|
| `--rewrite <name>` | The rewrite (`--list` prints them). |
| `--path <p>` | A file, a folder or a glob (`*`, `**`, `?`); repeatable. |
| `--exclude <p>` | Files, folders or globs to leave out; repeatable (a file another open pull request changes). |
| `--dry-run` | Prints per-file counts and the report; writes nothing. |
| `--diff` | Also prints the changed lines of each file. |
| `--check` | A dry run that exits 1 while anything would still be rewritten. |
| `--limit <N>` | Rewrite at most N sites (in path order); the rest are listed as left. |
| `--project <dir>` | The folder whose sources make the compilation. Default: the folder with the `.csproj` above each path. |
| `--reference <dll>` | An extra assembly to bind against; repeatable. |
| `--self-test` | The harness's own tests (CI runs it). |

The report ends with the totals (files scanned, visited, changed; sites found,
rewritten, skipped), the skipped sites grouped by reason, and each skipped site
as `file:line  reason`. A rewrite is **idempotent**: a second run over its output
finds nothing to rewrite (the self-test checks that for every fixture). So after
merging `main`, run it again to take new or changed code.

How it reads the code: every `.cs` file of the project (the folder with the
`.csproj`, minus `bin`, `obj` and nested projects) goes into one
`CSharpCompilation` with the runtime's reference assemblies and, when the
project has been built, the assemblies in its `bin/` (packages and project
references). No MSBuild is used, so it is quick (about 15 seconds for the whole
engine) and does not depend on a build. A type the compilation cannot resolve
comes back as an error type: a rewrite checks symbols for null and
`TypeKind.Error` and skips the site with a reason rather than guess. The
rewrite asks for the semantic model only for the files it visits
(`MayApplyTo(text)` is a cheap text test that spares the rest).

What it changes: **text edits over spans**. Only the nodes a rewrite names change;
trivia, formatting and the rest of the file are byte for byte as they were. The
file's line endings (LF or CRLF) and byte order mark are kept (a replacement that
contains a line break takes the file's line ending). A file with syntax errors
is left alone; a result that does not parse is not written. Edits of two sites
that overlap are never half applied: the later site is skipped ("run again").

## Write a rewrite

A rewrite is a small class in `Rewrites/`, with a line in `Harness/Registry.cs`:

```csharp
public sealed class RenameFoo : Rewrite
{
    public override string Name => "rename-foo";                 // for --rewrite
    public override string Description => "Foo.Bar(x) becomes Foo.Baz(x)";
    public override bool MayApplyTo(string text) => text.Contains("Foo.Bar");

    public override void Visit(FileContext file)
    {
        foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (file.Model.GetSymbolInfo(call).Symbol is not IMethodSymbol { Name: "Bar" } m || !Roslyn.IsType(m.ContainingType, "Majik.Core", "Foo"))
                continue;                                           // not a site: say nothing
            if (call.Expression is not MemberAccessExpressionSyntax access)
            {
                file.Skipped(call, "called without a receiver");     // a site it leaves, with the reason
                continue;
            }
            file.Rewritten(call, "Bar to Baz", FileContext.Replace(access.Name, "Baz"));
        }
    }
}
```

- `file.Root`, `file.Tree`, `file.Model` (semantic, built on first use) and
  `file.Eol` are what a rewrite reads. `Roslyn` has helpers for named arguments
  and type tests by namespace and name.
- `file.Rewritten(site, note, edits...)` makes a site with one or more edits
  (`FileContext.Replace(node | token | span, text)`). All of a site's edits go in together or not at all.
  Sites that need the same edit (two reads in one lambda that must take the
  context) give the identical edit; it is applied once.
- `file.Skipped(site, reason)` records a site it recognises and does not change.
  Make the reason say what a person must decide ("in a method with no resolution
  context parameter"). A pattern that is not a site at all is not reported.
- `file.Retract(scope, reason)` turns the rewritten sites inside a scope into
  skipped ones, for a rewrite that learns only afterwards (a method's reads stand only if every call of the method fits).
- Do not rewrite what you cannot prove. Leave it as a skipped site. A rewrite that
  guesses puts its errors into 300 files; one that reports puts them on a list.

### Fixtures: every rewrite has them

`fixtures/<rewrite-name>/` holds `_stubs.cs.fixture` (the types the cases bind
against: the engine's names, no engine) and, for each case,
`<case>.before.cs.fixture`, `<case>.after.cs.fixture` (the same text when the case
must be left alone) and, when sites must be skipped, `<case>.skips.txt` with one
line per skipped site: a part of the reason, in file order. The files end in
`.fixture` so no project or guard reads them as code.

`dotnet run --project scripts/codemod -- --self-test` runs every case twice (as
written, and with CRLF line endings and a byte order mark), a dry run first (it
must write nothing), then the run (the result must be the `.after` file, byte
for byte), then a second run (it must change nothing). A rewrite needs at least
one case that changes something and one that skips a site. The runner's own
behaviour (limit, overlaps, invalid output, folders, globs, exclusions) is tested
with throwaway rewrites in `Harness/SelfTest.cs`. CI runs `--self-test` in the
engine shard of `core-tests`.

## After a sweep, in the same pull request

1. Build (`dotnet build`) and look at the diff of a few files.
2. Regenerate the sweep's baseline with its switch (`scripts/generated-tables.tsv`,
   `CONTRIBUTING.md`); the count falls by what was rewritten, and the failure of a
   guard that was not lowered tells you what is still listed.
3. Run the tests that cover the files (`tools/test-slot.sh`), and `tools/test-slot.sh --guards`
   before the push.
4. The pull request says: sites rewritten by the tool, sites left for a person
   (the report's list), the baseline before and after.

Files another open pull request changes are `--exclude`d and listed as left, so the sweep does not collide with them.

## The rewrites

| Name | Sweep | What |
|---|---|---|
| `you-from-resolution` | #5274 | In the effects of a `new TriggeredAbility(source: S, ...)`, `S.Controller ?? player` becomes `rc.You(S)` (CR 109.5, 603.3a); a plain `new Effect(label, () => ..)` takes the context by becoming `Effect.WithContext(label, rc => ..)`. Follows effects named by a local, a local function, and a private method every call of which passes the source. |
| `awaited-departure` | #5516 | A departure from the battlefield in an effect becomes the awaited move of the resolving instruction (CR 610.3): `Fx.MoveToGraveyard(c, r)` becomes `await Fx.MoveToGraveyardAsync(c, r, rc).ConfigureAwait(false)`, with `SacrificeAsync`, `BounceToHandAsync`, `MoveCardAsync` and the others alike. The lambda or private method around it becomes asynchronous and takes the resolution from its caller; a loop over the cards of one instruction becomes one move of all of them. MJKB14 refuses a new one. |
| `bulk-zone-moves` | #5297 | Replaces a loop that removes each selected card from one nonbattlefield zone and adds it to another with a simultaneous move (CR 603.2c). Reorders, battlefield moves, conditional transfers and additional instructions require separate review. |

## Re-running a sweep after `main` moves

A sweep is re-runnable, which is the point of a rewrite over a hand edit. When
`main` changes the files a sweep rewrote (a merge conflict in 300 factories),
do not merge by hand: merge `main` into the branch taking main's side for every
file the sweep rewrote, run the rewrite again over the merged tree (with the
same `--exclude`s, re-checked against the open pull requests), regenerate the
sweep's baseline with its switch, build and re-run the tests. #5389 was
brought up to date this way (re-run: about two minutes from the merge to the
rewritten tree). `tools/pr-refresh.sh` merges `main` and regenerates the
generated tables but has no hook for a rewrite; a re-run would be wired there as one
more kind of step after the merge, `scripts/codemod --rewrite <name> --path
<folder> --check` (exit 1 while sites are left) followed by the same command
without `--check`, then the table regeneration it already does. That wiring is
not part of this change.

## Relation to the line-shape proof design (majik.project#154)

The line-shape proof design (`docs/superpowers/specs/2026-12-09-line-shape-proof-design.md`
in `Majik-Gaming/majik.project`) asks for codemod tooling twice: rollout step
L12 ("a first codemod under `tools/` that deletes the factory code a committed
definition replaces") and step L17 (migration of cards with factories "by
generator and codemod", in batches of about 200 cards, each lowering the ban's
baseline; section 6.3 and 10.9). **This harness is that tooling.**

- L12's factory-deleting codemod and each L17 migration batch are added as
  **rewrites in this harness** (`--rewrite <name>`), not as a new tool under
  `tools/`. There is one mechanism: the runner, the report, the dry run, the
  `--limit` and `--exclude` options, the fixtures and the CI self-test are
  shared.
- The harness lives in `scripts/codemod/` because it is a .NET project outside
  `Majik.sln`, like the other generators in `scripts/`. Where the spec says
  "under `tools/`", read `scripts/codemod/`.
- What a new rewrite must supply:
  1. a **name** and a one-line description (`Rewrite.Name`, `Rewrite.Description`);
  2. the **rewrite class** in `Rewrites/`, registered in `Harness/Registry.cs`,
     reporting every site it recognises as rewritten or skipped with a reason
     (a card whose factory a definition does not replace whole is a skipped site
     with the reason, never a guess);
  3. **self-test cases** in `fixtures/<name>/` (`before`, `after`, `skips`; at least
     one case that changes and one that skips), which run in CI;
  4. a **`--check` baseline**: the rewrite run with `--check` over its paths
     exits 1 while sites remain, so a sweep's end state ("the last batch ends at
     zero") is a command that exits 0, next to the sweep's own ratchet table.
- The rule above still holds: a deletion across many factories is one run of a
  rewrite reviewed by its diff, not agent edits file by file. A migration
  batch's reviewer reads the rewrite and samples the diff; the PR states the
  sites rewritten by the tool and the sites left for a person.

## `scripts/resolving-game-rewriter` stays separate

The older rewriter of #4001 (`scripts/resolving-game-rewriter`) is not ported:
its sweep is finished (run over `Majik.Core/CardData` it finds 0 files to
rewrite; the 41 sites it prints as `MANUAL` are the guard's shrink-only list,
sites with no resolution context that need a person), it is purely syntactic, it
works in two passes whose second reads the first's output, and
`verify.sh` proves it against the commits of that sweep. Moving it would touch
working code to rewrite nothing. It remains as the tool to re-run, after a merge, to
pick up a new factory that reads a captured service; a next sweep of that kind
should be a rewrite here. `scripts/migrate-payment-tests.py` is an older
text-based sweep, also finished.
