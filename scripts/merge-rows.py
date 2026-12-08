#!/usr/bin/env python3
"""Three-way merge of the generated tables, row by row (#4869).

The tables listed in TABLES have one row per key (a file, a card, a printed
line). Git merges them as text, so two changes that touch neighbouring rows
conflict although they agree. This merges by key instead: a row changed,
added or removed on one side is taken; a row both sides changed to different
values is a real conflict, except in a count table, where the lower count
wins (the counts only fall, and a guard test says so if it is too low).

--install    register this script as the merge driver "majik-rows" of this
             clone (once per clone; .gitattributes names the files). Merges
             and rebases then resolve these files by themselves.
--resolve    after a merge or rebase stopped on conflicts, with no driver
             installed: resolve every conflicted table and stage it.
--self-test  check the merge itself.

As the driver git calls it with: BASE OURS THEIRS PATH (result in OURS).

GitHub does not run merge drivers: a pull request whose rows neighbour rows
changed on main still shows a conflict there. .github/workflows/merge-rows.yml
merges main into such a pull request after each push to main (#4897).
"""

import fnmatch
import glob
import os
import subprocess
import sys

# (path pattern, key columns, True when the last column is a count that only falls).
# Key columns 0: the whole line is the key (a list of names).
TABLES = [
    ("*/BannedApiBaseline.tsv", 2, True),
    ("*/BannedApiFunnels.tsv", 2, False),
    ("Majik.Core.Tests/Zones/zone-funnel-sites.tsv", 2, True),
    ("Majik.Core.Tests/Effects/damage-funnel-sites.tsv", 2, True),
    ("Majik.Core.Tests/Targeting/target-pool-sites.tsv", 2, True),
    ("Majik.Core.Tests/TestSupport/wall-clock-test-sites.tsv", 2, True),
    ("Majik.Core.Tests/Abilities/source-zone-checks.tsv", 1, False),
    ("Majik.Core.Tests/CardData/CostModifierInventory.tsv", 1, False),
    ("Majik.Core/CardData/uncalled-overload-losses.tsv", 0, False),
    ("Majik.Core.Tests/CardData/uncalled-overload-factories.txt", 0, False),
    ("Majik.Core.Tests/CardData/SpellTemplates/NotCastableSpells.txt", 0, False),
    ("Majik.Core.Tests/CardData/SpellTemplates/sweep-refusals.tsv", 1, False),
    ("Majik.Core/CardData/three-seat-proofs.tsv", 3, False),
    ("Majik.Core.Api.Tests/DeckCoverage/deck-coverage.tsv", 3, False),
    ("Majik.Core.Api.Tests/DeckCoverage/card-lines.tsv", 2, False),
    ("Majik.Core.Api.Tests/DeckValidation/*-validation.tsv", 2, False),
    ("Majik.Core.Api.Tests/DeckCardBehaviour/*-inventory.tsv", 1, False),
    ("Majik.TestSupport/ratchet-growth.tsv", 2, False),
    ("Majik.TestSupport/layer-shadow-differences.tsv", 2, False),
    ("Majik.Core/CardData/Records/*.tsv", 2, False),
]


class Conflict(Exception):
    pass


def table_of(path):
    path = path.replace("\\", "/")
    for pattern, columns, counted in TABLES:
        if fnmatch.fnmatchcase(path, pattern):
            return columns, counted
    return None


def keyed(lines, columns):
    """key -> line, in order. A comment, a blank line and a repeated key keep
    their place by their text and how often it has come before."""
    rows, seen = {}, {}
    for line in lines:
        key = line
        if columns and line and not line.startswith("#"):
            key = "\t".join(line.split("\t")[:columns])
        seen[key] = seen.get(key, 0) + 1
        rows[(key, seen[key])] = line
    return rows


def natural(line):
    return [(0, int(f), "") if f.isdigit() else (1, 0, f) for f in line.split("\t")]


ORDERS = [
    lambda l: l,
    natural,
    lambda l: natural("\t".join(l.split("\t")[1:2] + l.split("\t")[:1] + l.split("\t")[2:])),
    lambda l: l.casefold(),
]


def order_of(lines):
    """How the rows are sorted (a function to sort by) and where they start,
    or None when no known order fits."""
    start = 0
    while start < len(lines) and (lines[start].startswith("#") or not lines[start]):
        start += 1
    for first in (start, start + 1):  # with or without a heading row
        rows = lines[first:]
        if len(rows) < 2 or any(r.startswith("#") or not r for r in rows):
            continue
        for order in ORDERS:
            if all(order(a) <= order(b) for a, b in zip(rows, rows[1:])):
                return order, first
    return None


def merge(base, ours, theirs, columns, counted):
    """The merged lines, or Conflict."""
    b, o, t = keyed(base, columns), keyed(ours, columns), keyed(theirs, columns)

    def count(line):
        if line is None:
            return 0
        last = line.split("\t")[-1]
        if not last.isdigit():
            raise Conflict(line)
        return int(last)

    taken = {}
    for key in list(o) + [k for k in t if k not in o] + [k for k in b if k not in o and k not in t]:
        was, mine, yours = b.get(key), o.get(key), t.get(key)
        if mine == yours or yours == was:
            line = mine
        elif mine == was:
            line = yours
        elif counted and key[0] and not key[0].startswith("#"):
            line = mine if count(mine) <= count(yours) else yours
            if line is not None and count(line) == 0:
                line = None
        else:
            raise Conflict(key[0])
        if line is not None:
            taken[key] = line

    # Ours in its order; a row only theirs has goes after the row before it there.
    result = [k for k in o if k in taken]
    their_keys = list(t)
    for i, key in enumerate(their_keys):
        if key in o or key not in taken:
            continue
        before = next((k for k in reversed(their_keys[:i]) if k in taken and k in result), None)
        result.insert(result.index(before) + 1 if before else 0, key)
    lines = [taken[k] for k in result]

    # Sorted tables stay sorted, whatever both sides put in the same place.
    ours_order, theirs_order = order_of(ours), order_of(theirs)
    if ours_order and theirs_order and ours_order[0] is theirs_order[0]:
        order, first = ours_order
        first = min(first, len(lines))
        if not any(r.startswith("#") or not r for r in lines[first:]):
            lines = lines[:first] + sorted(lines[first:], key=order)
    return lines


def read(path):
    with open(path, encoding="utf-8", newline="") as f:
        return f.read()


def split(text):
    lines = text.replace("\r\n", "\n").split("\n")
    return lines[:-1] if lines and lines[-1] == "" else lines


def merged_text(base, ours, theirs, path):
    columns, counted = table_of(path)
    newline = "\r\n" if "\r\n" in ours else "\n"
    lines = merge(split(base), split(ours), split(theirs), columns, counted)
    return newline.join(lines) + (newline if lines else "")


def write(path, text):
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)


def driver(base_path, ours_path, theirs_path, path):
    try:
        if table_of(path) is None:
            raise Conflict(path)
        write(ours_path, merged_text(read(base_path), read(ours_path), read(theirs_path), path))
        return 0
    except (Conflict, UnicodeDecodeError):
        # Git's own text merge, with its conflict markers.
        return subprocess.run(["git", "merge-file", "-L", "ours", "-L", "base", "-L", "theirs",
                               ours_path, base_path, theirs_path]).returncode


def git(*arguments):
    return subprocess.run(["git", *arguments], check=True, capture_output=True, text=True, encoding="utf-8").stdout


def resolve():
    stages = {}
    for entry in git("ls-files", "-u", "-z").split("\0"):
        if entry:
            meta, path = entry.split("\t", 1)
            stages.setdefault(path, set()).add(meta.split(" ")[2])
    left = 0
    for path, have in sorted(stages.items()):
        if table_of(path) is None:
            print(f"not a generated table, left as it is: {path}")
            left += 1
        elif have != {"1", "2", "3"}:
            print(f"added or deleted on one side, left as it is: {path}")
            left += 1
        else:
            try:
                text = merged_text(*(git("show", f":{n}:{path}") for n in "123"), path)
            except Conflict as conflict:
                print(f"both sides changed the row \"{conflict}\", regenerate it: {path}")
                left += 1
                continue
            write(path, text)
            git("add", "--", path)
            print(f"merged by row: {path}")
    if not stages:
        print("no conflicted file")
    return 1 if left else 0


def install():
    command = f'"{sys.executable}" scripts/merge-rows.py %O %A %B %P'.replace("\\", "/")
    git("config", "merge.majik-rows.name", "generated tables, merged row by row")
    git("config", "merge.majik-rows.driver", command)
    print("merge driver majik-rows installed for this clone: " + command)
    return 0


def self_test():
    def check(base, ours, theirs, expected, columns=2, counted=True):
        try:
            got = merge(base, ours, theirs, columns, counted)
        except Conflict:
            got = "conflict"
        assert got == expected, f"\n base   {base}\n ours   {ours}\n theirs {theirs}\n got    {got}\n wanted {expected}"

    head = "# symbol\tfile\tcount"
    a, b, c, d = "S\ta.cs\t5", "S\tb.cs\t4", "S\tc.cs\t3", "S\td.cs\t2"
    low = lambda row, n: row.rsplit("\t", 1)[0] + f"\t{n}"
    base = [head, a, b, c, d]
    # Neighbouring rows, each lowered by one side: git's text merge conflicts here.
    check(base, [head, low(a, 4), b, c, d], [head, a, low(b, 1), c, d], [head, low(a, 4), low(b, 1), c, d])
    # Neighbouring rows, each removed by one side.
    check(base, [head, b, c, d], [head, a, c, d], [head, c, d])
    # One removed, its neighbour lowered.
    check(base, [head, b, c, d], [head, a, low(b, 2), c, d], [head, low(b, 2), c, d])
    # The same row lowered by both: the lower count; removed by one: removed.
    check(base, [head, low(a, 4), b, c, d], [head, low(a, 2), b, c, d], [head, low(a, 2), b, c, d])
    check(base, [head, low(a, 4), b, c, d], [head, b, c, d], [head, b, c, d])
    # Both add a row in the same place: both, sorted.
    e, f = "S\tbb.cs\t1", "S\tba.cs\t1"
    check(base, [head, a, b, e, c, d], [head, a, b, f, c, d], [head, a, b, f, e, c, d])
    # A table of verdicts: neighbours merge, the same row changed twice does not.
    x, y = "Card A\tkept", "Card B\tkept"
    check(["card\tverdict", x, y], ["card\tverdict", "Card A\tlost", y], ["card\tverdict", x, "Card B\tlost"],
          ["card\tverdict", "Card A\tlost", "Card B\tlost"], columns=1, counted=False)
    check(["card\tverdict", x, y], ["card\tverdict", "Card A\tlost", y], ["card\tverdict", "Card A\tdiffers", y],
          "conflict", columns=1, counted=False)
    # A list of names: each side removes one, one side adds one.
    check(["# only falls", "A", "B", "C"], ["# only falls", "B", "C"], ["# only falls", "A", "C", "D"],
          ["# only falls", "C", "D"], columns=0, counted=False)
    # Numbered lines sort as numbers.
    check(["c\tl", "X\t2", "X\t10"], ["c\tl", "X\t2", "X\t3", "X\t10"], ["c\tl", "X\t2", "X\t10", "X\t11"],
          ["c\tl", "X\t2", "X\t3", "X\t10", "X\t11"], columns=2, counted=False)
    assert table_of("Majik.Core/BannedApiBaseline.tsv") == (2, True)
    assert table_of("Majik.Core.Api.Tests\\DeckValidation\\yawg-validation.tsv") == (2, False)
    assert table_of("README.md") is None
    # .gitattributes and TABLES name the same files, and each names a file that exists
    # (a table renamed in one place only would silently fall back to git's text merge).
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    with open(os.path.join(root, ".gitattributes"), encoding="utf-8") as f:
        attributed = {line.split()[0] for line in f if "merge=majik-rows" in line.split()[1:]}
    listed = {pattern for pattern, _, _ in TABLES}
    assert attributed == listed, f".gitattributes and TABLES differ: {sorted(attributed ^ listed)}"
    missing = sorted(pattern for pattern in listed if not glob.glob(os.path.join(root, pattern)))
    assert not missing, f"no such table: {missing}"
    print("merge-rows: self-test passed")
    return 0


if __name__ == "__main__":
    arguments = sys.argv[1:]
    if arguments == ["--install"]:
        sys.exit(install())
    if arguments == ["--resolve"]:
        sys.exit(resolve())
    if arguments == ["--self-test"]:
        sys.exit(self_test())
    if len(arguments) == 4:
        sys.exit(driver(*arguments))
    sys.exit(__doc__)
