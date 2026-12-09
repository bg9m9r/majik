#!/usr/bin/env python3
"""Three-way merge of the generated tables, row by row (#4869).

The tables listed in generated-tables.tsv (beside this script) have one row per key (a file, a card, a printed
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
--worse BASE OURS THEIRS   for the rewritten tables named on stdin: print each
             row that is worse than the merge of OURS and THEIRS would be, by the
             table's "judge" column; exit 1 when there is one (#5085).

As the driver git calls it with: BASE OURS THEIRS PATH (result in OURS).

GitHub does not run merge drivers: a pull request whose rows neighbour rows
changed on main still shows a conflict there. .github/workflows/merge-rows.yml
merges main into such a pull request after each push to main (#4897).
"""

import collections
import fnmatch
import glob
import os
import subprocess
import sys

LIST = os.path.join(os.path.dirname(os.path.abspath(__file__)), "generated-tables.tsv")


def list_rows():
    """The fields of each row of the list of generated tables."""
    with open(LIST, encoding="utf-8") as f:
        return [line.rstrip("\r\n").split("\t") for line in f
                if line.strip() and not line.startswith("#")]


# The judges of what is no row table: never run, a folder of one file per record, a file gone.
NOT_ROWS = ("manual", "files", "old")

# (path pattern, key columns, True when the last column is a count that only falls).
# Key columns 0: the whole line is the key (a list of names).
TABLES = [(row[1], int(row[2]), row[3] in ("count", "total")) for row in list_rows() if row[3] not in NOT_ROWS]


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


def worse(base, ours, theirs, new, columns, judge):
    """The rows of new that are worse than what merging ours and theirs gives.
    For "total": each name (the first column) whose sum is above both sides'."""
    if judge == "total":
        def sums(lines):
            found = collections.Counter()
            for line in lines:
                if line and not line.startswith("#"):
                    fields = line.split("\t")
                    found[fields[0]] += int(fields[-1])
            return found

        mine, yours = sums(ours), sums(theirs)
        return [f"{name}\t{n}" for name, n in sums(new).items() if n > max(mine[name], yours[name])]
    if judge == "count":
        def bad(line, expected):
            allowed = min(int(e.split("\t")[-1]) if e else 0 for e in expected)
            return int(line.split("\t")[-1]) > allowed
    elif "=" in judge or "!" in judge:
        sign = "=" if "=" in judge else "!"
        column, values = judge.split(sign, 1)
        column, values = int(column) - 1, values.split(",")

        def field(line):
            fields = line.split("\t")
            return fields[column] if column < len(fields) else None

        def bad(line, expected):
            value = field(line)
            if (value in values) != (sign == "="):
                return False
            had = [field(e) for e in expected if e is not None]
            # "N=v" is a row turning into v; a new row has nothing to turn from.
            return value not in had and (sign == "!" or bool(had))
    else:
        return []

    b, o, t = keyed(base, columns), keyed(ours, columns), keyed(theirs, columns)
    found = []
    for index, (key, line) in enumerate(keyed(new, columns).items()):
        # A comment, a blank line or the heading row.
        if not line or line.startswith("#") or (index == 0 and "!" in judge):
            continue
        was, mine, yours = b.get(key), o.get(key), t.get(key)
        expected = [yours] if mine == was else [mine] if yours == was else [mine, yours]
        if line not in expected and bad(line, expected):
            found.append(line)
    return found


def report_worse(base, ours, theirs):
    def at(revision, path):
        run = subprocess.run(["git", "show", f"{revision}:{path}"], capture_output=True)
        return split(run.stdout.decode("utf-8")) if run.returncode == 0 else []

    status = 0
    for path in sys.stdin.read().splitlines():
        row = next((r for r in list_rows() if r[3] not in NOT_ROWS and fnmatch.fnmatchcase(path, r[1])), None)
        if row is None or not os.path.exists(path):
            continue
        for line in worse(at(base, path), at(ours, path), at(theirs, path), split(read(path)),
                          int(row[2]), row[3]):
            sys.stdout.buffer.write(f"{path}: {line}\n".encode("utf-8"))
            status = 1
    return status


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
    # A regeneration may lower a count and prove a row, never the other way.
    def judged(judge, merged, new, columns=2):
        return worse(merged, merged, merged, new, columns, judge)

    assert judged("count", [head, a, b], [head, low(a, 4)]) == []
    assert judged("count", [head, a], [head, low(a, 6), b]) == [low(a, 6), b]
    # Each side lowered it: the merge allows the lower.
    assert worse([head, a], [head, low(a, 3)], [head, low(a, 4)], [head, low(a, 4)], 2, "count") == []
    assert worse([head, a], [head, low(a, 3)], [head, a], [head, low(a, 4)], 2, "count") == [low(a, 4)]
    # A total: uses may move between files and a new name starts at one side's
    # count, but no name may end above both sides.
    assert worse([head], [head, a], [head], [head, b], 2, "total") == []
    assert worse([head, a], [head, low(a, 3), low(b, 2)], [head, a], [head, c, d], 2, "total") == []
    assert worse([head], [head, a], [head, b], [head, a, b], 2, "total") == ["S\t9"]
    # A row only one side has stays: it is not a count of none on the other.
    check([head, a], [head, a, "T\ta.cs\t2"], [head, low(a, 4)], [head, low(a, 4), "T\ta.cs\t2"])
    proofs = ["card\tline\tproved by", "A\t1\tT.One", "B\t1\t-"]
    assert judged("3=-", proofs, ["card\tline\tproved by", "A\t1\tT.Two", "B\t1\t-"]) == []
    # A proof lost is worse; a new row with none is the guards' to judge.
    assert judged("3=-", proofs, ["card\tline\tproved by", "A\t1\t-", "C\t1\t-"]) == ["A\t1\t-"]
    verdicts = ["card\tverdict", "A\tpresent", "B\tcannot tell"]
    assert judged("2!present", verdicts, ["card\tverdict", "A\tpresent", "B\tpresent"], columns=1) == []
    assert judged("2!present", verdicts, ["card\tverdict", "A\tabsent", "B\tcannot tell"], columns=1) == ["A\tabsent"]
    assert judged("-", verdicts, ["card\tverdict", "A\tabsent"], columns=1) == []
    kept = ["# card\tverdict", "A\tkept", "B\tkept"]
    assert judged("2=differs,unmeasured", kept,
                  ["# card\tverdict", "A\tunmeasured", "B\tduration", "C\tdiffers"], columns=1) == ["A\tunmeasured"]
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
    if len(arguments) == 4 and arguments[0] == "--worse":
        sys.exit(report_worse(*arguments[1:]))
    if len(arguments) == 4:
        sys.exit(driver(*arguments))
    sys.exit(__doc__)
