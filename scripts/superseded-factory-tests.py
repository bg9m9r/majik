#!/usr/bin/env python3
"""Per-factory tests that a complete done record supersedes (#5368).

`Majik.Core.Tests/CardData/Factories/` holds one test file for most card
factories. Most build the card through factory `Create` overloads on a
hand-assembled engine; the engine structural review (section 2.8) found such a
test can be green while the card does nothing in a real game. A done record
(`Majik.Core/CardData/Records/*.tsv`) that proves every printed line of the
card in a real game supersedes it. This script lists which files may go and,
for every file, why it qualifies or what keeps it.

A file is a candidate only when ALL of these hold:

  a. Every card it builds is mapped, has a done record, and the record proves
     every line, line 0 included (no `-`). The cards are the factory classes
     it names (each `[CardName]` of them) and the names it gives to
     `NamedCardFactory.Create`; a name it cannot resolve (a variable, a
     theory parameter) keeps the file out.
  b. It builds no real game (`TestGame`, `CdaTestGame`, `GameBuilder`,
     `GameFacade`, `TwoSeatCombat`, `LiveAttack`).
  c. Nothing refers to it: no other file of the repository (code, table,
     inventory, workflow, script) names one of its classes or its file; it
     has no `[Validates]` proof, no `ExpectedFailure` and no skipped test.
     Rows of the banned-API baselines that name the file are the exception:
     they fall with it (`python scripts/banned-api-baseline.py --update`).
  d. Every behaviour it asserts is a printed line. A file whose tests or
     comments cite an issue, which asserts that an event is published, whose test names say a guard clause, empty input,
     refusal or no-op (`PROBE_TEST_NAMES`), or that probe something that is not a printed line of
     the card (clones, simulation, snapshots, the bot, layers, serialization,
     prompts, replacement or copy effects, a regression), is not a candidate.
     The words are `PROBE_WORDS`; what they cannot see is read by eye before a
     batch is deleted.

Reasons, in the order the primary one is chosen:

  no-card, unresolved-name, no-record, unproved, real-game, referenced,
  validates, expected-failure, beyond-printed-line.

Usage (from any directory; no network; the output is deterministic):

  python scripts/superseded-factory-tests.py              summary and candidates
  python scripts/superseded-factory-tests.py --files      one line for each file
  python scripts/superseded-factory-tests.py --candidates just the candidate paths
  python scripts/superseded-factory-tests.py --kinds      candidates, shape-only or behaviour
  python scripts/superseded-factory-tests.py --self-test  checks the rules on a made-up tree
"""

import argparse
import collections
import os
import re
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TESTS_DIR = "Majik.Core.Tests/CardData/Factories"
FACTORIES_DIR = "Majik.Core/CardData/Factories"
RECORDS_DIR = "Majik.Core/CardData/Records"
BASELINE_NAME = "BannedApiBaseline.tsv"

REAL_GAME = ("TestGame", "CdaTestGame", "GameBuilder", "GameFacade", "TwoSeatCombat", "LiveAttack")
CORPUS_EXTENSIONS = (
    ".cs", ".tsv", ".txt", ".json", ".yml", ".yaml", ".csproj", ".props", ".targets",
    ".sh", ".ps1", ".py", ".md", ".slnx", ".sln",
)
# Words that say a test is about something other than a printed line of the card.
PROBE_WORDS = (
    "Clone", "Simulat", "Snapshot", r"Bot(?![a-z])", "Layer", "Regression", "Serializ", "Json",
    "Prompt", "Determiniz", "Fingerprint",
)
# Test names that say the test probes an engine mechanism or a defensive path rather than a
# printed line: a guard clause, an empty or absent input, a refusal, a no-op, a rule that
# blocks an action.
PROBE_TEST_NAMES = re.compile(
    r"Throws|Null|Empty|NoOp|Cannot|CanNot|Fizzle|Illegal|Invalid|Wrong|Stale|LossFlag|Sba|NoAgent|"
    r"WhenBusSupplied|Left|Leaves|Zero|Twice|Multiple|Already|Idempot|NotChecked|Negative|Missing|Absent|"
    r"DoesNothing|NotOnBattlefield|NotQueued|NoDestroy|Reset|Wired|TurnState|Tracks|IgnoresNon|Dispatch|Registers|Registry|Bus")
TEST_METHOD = re.compile(r"\[\s*(?:Fact|Theory)[^\]]*\]\s*(?:\[[^\]]*\]\s*)*public\s+(?:async\s+)?(?:Task|void)\s+(\w+)")
# Test names that only check what a printed line says about the card's shape: characteristics,
# keywords, which abilities exist, the mana a land taps for. A candidate whose tests all look like
# this is `shape-only`; the others are `behaviour` and are read by eye before they are deleted.
SHAPE_TEST_NAMES = re.compile(
    r"Identity|IsLand|IsCreature|IsArtifact|Is[A-Z][a-z]+$|IsNot|Name|ManaCost|ManaValue|Colou?rs?|"
    r"OwnerAnd|Subtype|Supertype|PowerAnd|Power\d|Vanilla|Keyword|Flying|Haste|Trample|Infect|Menace|DoubleStrike|"
    r"NoOtherAbilities|NoTriggered|HasNo|HasExactly|HasOne|HasTwo|HasThree|HasFive|HasSix|HasMana|HasSnow|"
    r"HasCycling|HasSingle|ManaAbilit|CarriesBasic|Producing|Produces|CoverEveryColor|NoAbilities|HasProtection|"
    r"HasDefender|HasWall|HasPrinted|HasCorrect")
ISSUE = re.compile(r"(?<![\w&])#\d{3,}\b")
COMMENT_OR_STRING = re.compile(
    r'(@"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])\'|//[^\n]*|/\*.*?\*/)', re.S)
TEST_ATTRIBUTE = re.compile(r"\[\s*(Fact|Theory)\b")
INLINE_DATA = re.compile(r"\[\s*InlineData\b")
TYPE_DECLARATION = re.compile(r"\b(?:class|record|struct|interface|enum)\s+([A-Za-z_]\w*)")
IDENTIFIER = re.compile(r"[A-Za-z_]\w*")
CREATE_BY_NAME = re.compile(r"\bNamedCardFactory\s*\.\s*(?:Try)?Create\s*\(\s*(\"(?:\\.|[^\"\\])*\"|[A-Za-z_][\w.]*)")
CONST_STRING = re.compile(r"\bconst\s+string\s+(\w+)\s*=\s*\"((?:\\.|[^\"\\])*)\"")
CARD_NAME_ATTRIBUTE = re.compile(
    r"^[ \t]*\[CardName\(\s*(\"(?:\\.|[^\"\\])*\"|[\w.]+)[^\]]*\)\][ \t]*\r?\n"
    r"(?:[ \t]*\[[^\n]*\][ \t]*\r?\n)*[ \t]*(?:public |internal )?(?:static |sealed |abstract |partial )*"
    r"(?:class|record) (\w+)", re.M)

ORDER = ("no-card", "unresolved-name", "no-record", "unproved", "real-game", "referenced",
         "validates", "expected-failure", "beyond-printed-line")


def read(path):
    with open(path, encoding="utf-8-sig", errors="replace") as f:
        return f.read()


def code_of(text):
    """The text with comments removed; strings stay."""
    return COMMENT_OR_STRING.sub(lambda m: m.group(1) if m.group(1)[0] in "\"'@" else " ", text)


def unquote(token):
    return token[1:-1] if token.startswith('"') else token


def load_records(root):
    """card name (and each face name) -> (record name, [unproved line numbers])."""
    records = {}
    folder = os.path.join(root, RECORDS_DIR)
    for name in sorted(os.listdir(folder)):
        if not name.endswith(".tsv"):
            continue
        rows = [line.rstrip("\r\n").split("\t") for line in read(os.path.join(folder, name)).splitlines()[1:]]
        rows = [r for r in rows if len(r) >= 3]
        if not rows:
            continue
        card = rows[0][0]
        lines = [r for r in rows if r[1] != "hash"]
        open_lines = [r[1] for r in lines if r[2] == "-"] if lines else ["none"]
        records[card] = (card, open_lines)
        if " // " in card:
            for face in card.split(" // "):
                records.setdefault(face, (card, open_lines))
    return records


def load_factories(root):
    """factory class -> card names, from the [CardName] attributes."""
    factories = collections.defaultdict(list)
    folder = os.path.join(root, FACTORIES_DIR)
    for dirpath, _, files in os.walk(folder):
        for name in sorted(files):
            if not name.endswith(".cs"):
                continue
            text = read(os.path.join(dirpath, name))
            consts = dict(CONST_STRING.findall(text))
            for m in CARD_NAME_ATTRIBUTE.finditer(text):
                argument = m.group(1)
                card = unquote(argument) if argument.startswith('"') else consts.get(argument.split(".")[-1], "?" + argument)
                factories[m.group(2)].append(card)
    return factories


def corpus(root):
    """Every tracked text file: path -> set of identifiers in it."""
    try:
        out = subprocess.run(["git", "-C", root, "ls-files", "-z"], capture_output=True, check=True).stdout
        paths = [p for p in out.decode("utf-8").split("\0") if p]
    except (OSError, subprocess.CalledProcessError):
        paths = []
        for dirpath, dirs, files in os.walk(root):
            dirs[:] = [d for d in dirs if d not in (".git", "bin", "obj", "node_modules", ".wt")]
            paths += [os.path.relpath(os.path.join(dirpath, f), root).replace(os.sep, "/") for f in files]
    tokens = {}
    for path in sorted(paths):
        if not path.endswith(CORPUS_EXTENSIONS) or path.startswith("Majik.Core/CardData/Embedded/"):
            continue
        full = os.path.join(root, path)
        if os.path.isfile(full):
            tokens[path] = set(IDENTIFIER.findall(read(full) + " " + path))
    return tokens


def tests_in(text):
    code = code_of(text)
    facts = len(TEST_ATTRIBUTE.findall(code))
    cases = facts - len(re.findall(r"\[\s*Theory\b", code)) + len(INLINE_DATA.findall(code))
    theories_without_data = len(re.findall(r"\[\s*Theory\b", code)) and not INLINE_DATA.search(code)
    return facts, max(cases, facts) if not theories_without_data else facts


def analyse(root, only=None):
    """One result for each test file: dict(path, tests, cards, reasons, detail)."""
    records = load_records(root)
    factories = load_factories(root)
    tokens = corpus(root)
    results = []
    folder = os.path.join(root, TESTS_DIR)
    files = sorted(f for f in os.listdir(folder) if f.endswith(".cs"))
    for name in files:
        path = f"{TESTS_DIR}/{name}"
        if only and path not in only:
            continue
        text = read(os.path.join(root, path))
        code = code_of(text)
        consts = dict(CONST_STRING.findall(code))
        identifiers = set(IDENTIFIER.findall(code))
        reasons = collections.OrderedDict()

        cards = set()
        for cls in sorted(identifiers & set(factories)):
            cards.update(factories[cls])
        unresolved = []
        for m in CREATE_BY_NAME.finditer(code):
            argument = m.group(1)
            if argument.startswith('"'):
                cards.add(unquote(argument))
            elif argument.split(".")[-1] in consts:
                cards.add(consts[argument.split(".")[-1]])
            else:
                unresolved.append(argument)
        if not cards:
            reasons["no-card"] = "names no factory and builds no card by name"
        if unresolved:
            reasons["unresolved-name"] = "builds by " + ", ".join(sorted(set(unresolved)))
        missing = sorted(c for c in cards if c not in records)
        if missing:
            reasons["no-record"] = "; ".join(missing)
        unproved = sorted(f"{records[c][0]} (line {','.join(records[c][1])})" for c in cards
                          if c in records and records[c][1])
        if unproved:
            reasons["unproved"] = "; ".join(sorted(set(unproved)))
        games = sorted(identifiers & set(REAL_GAME))
        if games:
            reasons["real-game"] = ", ".join(games)

        declared = set(TYPE_DECLARATION.findall(code))
        stem = os.path.splitext(name)[0]
        mine = declared | {stem}
        refs = []
        for other, other_tokens in tokens.items():
            if other == path:
                continue
            hit = sorted(mine & other_tokens)
            if not hit:
                continue
            if other.endswith("/" + BASELINE_NAME) or other == BASELINE_NAME:
                if hit == [stem] or set(hit) <= {stem}:
                    continue  # a baseline row naming only the file falls with it
            if other.endswith(".md"):
                continue  # prose, not read by any test
            refs.append(f"{other} ({', '.join(hit)})")
        if refs:
            reasons["referenced"] = "; ".join(refs[:6]) + (f"; and {len(refs) - 6} more" if len(refs) > 6 else "")
        if re.search(r"\[\s*Validates\b", code):
            reasons["validates"] = "a [Validates] proof lives here"
        if "ExpectedFailure" in identifiers or re.search(r"\bSkip\s*=", code):
            reasons["expected-failure"] = "ExpectedFailure or a skipped test"

        probes = []
        if ISSUE.search(text):
            probes.append("cites " + ",".join(sorted(set(ISSUE.findall(text)))[:4]))
        words = [w.replace("(?![a-z])", "") for w in PROBE_WORDS if re.search(w, text)]
        if words:
            probes.append("mentions " + ",".join(words))
        if re.search(r"\bSubscribe\s*<|\bEventBus\b|\bPublish", code):
            probes.append("asserts a published event")
        named = sorted({m for m in TEST_METHOD.findall(code) if PROBE_TEST_NAMES.search(m)})
        if named:
            probes.append("tests " + ",".join(named[:4]) + (f" and {len(named) - 4} more" if len(named) > 4 else ""))
        if probes:
            reasons["beyond-printed-line"] = "; ".join(probes)

        facts, cases = tests_in(text)
        names = TEST_METHOD.findall(code)
        shape = bool(names) and all(SHAPE_TEST_NAMES.search(m) for m in names)
        results.append(dict(path=path, tests=facts, cases=cases, cards=sorted(cards), reasons=reasons,
                            kind="shape-only" if shape else "behaviour"))
    return results


def primary(result):
    return next((r for r in ORDER if r in result["reasons"]), "candidate")


def report(results, files=False, candidates=False, kinds=False):
    out = []
    if candidates:
        return [r["path"] for r in results if not r["reasons"]]
    if kinds:
        return [f"{r['path']}\t{r['kind']}" for r in results if not r["reasons"]]
    if files:
        for r in results:
            detail = " | ".join(f"{k}: {v}" for k, v in r["reasons"].items())
            outcome = primary(r)
            if outcome == "candidate":
                outcome += " (" + r["kind"] + ")"
            out.append(f"{r['path']}\t{r['tests']}\t{outcome}\t{detail}")
        return out
    by = collections.OrderedDict((k, [0, 0]) for k in ("candidate",) + ORDER)
    anyreason = collections.Counter()
    for r in results:
        p = primary(r)
        by[p][0] += 1
        by[p][1] += r["tests"]
        for k in r["reasons"]:
            anyreason[k] += 1
    out.append("outcome (first reason)\tfiles\ttests\tfiles with the reason at all")
    for k, (n, t) in by.items():
        out.append(f"{k}\t{n}\t{t}\t{anyreason[k] if k != 'candidate' else n}")
    kind_counts = collections.Counter(r["kind"] for r in results if not r["reasons"])
    for k in ("shape-only", "behaviour"):
        out.append(f"  of the candidates, {k}\t{kind_counts[k]}\t{sum(r['tests'] for r in results if not r['reasons'] and r['kind'] == k)}")
    out.append(f"total\t{len(results)}\t{sum(r['tests'] for r in results)}")
    return out


def self_test():
    """A made-up tree: one file for each outcome."""
    def put(root, path, text):
        full = os.path.join(root, path)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8") as f:
            f.write(text)

    def record(root, slug, card, proofs):
        rows = ["card\tline\tproved by\ttext", f"{card}\thash\tabc\t"]
        rows += [f"{card}\t{i}\t{p}\ttext" for i, p in enumerate(proofs)]
        put(root, f"{RECORDS_DIR}/{slug}.tsv", "\n".join(rows) + "\n")

    def factory(root, cls, card):
        put(root, f"{FACTORIES_DIR}/{cls}.cs", f'[CardName("{card}")]\npublic static class {cls} {{ }}\n')

    def test(root, cls, body):
        put(root, f"{TESTS_DIR}/{cls}.cs", f"public class {cls}\n{{\n{body}\n}}\n")

    fact = "[Fact] public void A() {{ {0} }}"
    with tempfile.TemporaryDirectory() as root:
        subprocess.run(["git", "init", "-q", root], check=True)
        record(root, "done", "Done Card", ["T.A", "family:x(1)"])
        record(root, "open", "Open Card", ["T.A", "-"])
        record(root, "face", "Front Face // Back Face", ["T.A"])
        for cls, card in (("DoneFactory", "Done Card"), ("OpenFactory", "Open Card"),
                          ("NoRecordFactory", "No Record Card"), ("FrontFactory", "Front Face")):
            factory(root, cls, card)
        test(root, "DoneFactoryTests", fact.format("DoneFactory.Create(p);"))
        test(root, "DfcFactoryTests", fact.format("FrontFactory.Create(p);"))
        test(root, "ByNameFactoryTests", fact.format('NamedCardFactory.Create("Done Card", p);'))
        test(root, "OpenFactoryTests", fact.format("OpenFactory.Create(p);"))
        test(root, "NoRecordFactoryTests", fact.format("NoRecordFactory.Create(p);"))
        test(root, "VariableFactoryTests", fact.format("NamedCardFactory.Create(name, p);"))
        test(root, "NothingFactoryTests", fact.format("var x = 1;"))
        test(root, "GameFactoryTests", fact.format("var g = new TestGame(); DoneFactory.Create(p);"))
        test(root, "SharedFactoryTests", fact.format("DoneFactory.Create(p);"))
        put(root, "Majik.Core.Tests/Other/Uses.cs", "class U : SharedFactoryTests { }\n")
        test(root, "ProofFactoryTests", "[Validates(\"Done Card\", 1)]\n" + fact.format("DoneFactory.Create(p);"))
        test(root, "SkippedFactoryTests", "[Fact(Skip = \"x\")] public void A() { DoneFactory.Create(p); }")
        test(root, "IssueFactoryTests", "// regression of #4821\n" + fact.format("DoneFactory.Create(p);"))
        test(root, "CloneFactoryTests", "[Fact] public void Clone_Works() { DoneFactory.Create(p); }")
        test(root, "ThrowsFactoryTests", "[Fact] public void Create_NullOwner_Throws() { DoneFactory.Create(p); }")
        test(root, "EventFactoryTests", fact.format("bus.Subscribe<CardCycledEvent>(e => x = e); DoneFactory.Create(p);"))
        test(root, "BaselinedFactoryTests", fact.format("DoneFactory.Create(p);"))
        put(root, "Majik.Core.Tests/BannedApiBaseline.tsv", "sym\tCardData/Factories/BaselinedFactoryTests.cs\t2\n")
        test(root, "TabledFactoryTests", fact.format("DoneFactory.Create(p);"))
        put(root, "Majik.Core.Tests/CardData/some-inventory.tsv", "TabledFactoryTests\t1\n")
        test(root, "CommentedFactoryTests", "// mentions TestGame only here\n" + fact.format("DoneFactory.Create(p);"))
        subprocess.run(["git", "-C", root, "add", "-A"], check=True)
        got = {os.path.basename(r["path"])[:-3]: (primary(r), r) for r in analyse(root)}
        want = {
            "DoneFactoryTests": "candidate", "DfcFactoryTests": "candidate", "ByNameFactoryTests": "candidate",
            "BaselinedFactoryTests": "candidate",
            "OpenFactoryTests": "unproved", "NoRecordFactoryTests": "no-record",
            "VariableFactoryTests": "no-card", "NothingFactoryTests": "no-card",
            "GameFactoryTests": "real-game", "SharedFactoryTests": "referenced",
            "TabledFactoryTests": "referenced", "ProofFactoryTests": "validates",
            "SkippedFactoryTests": "expected-failure", "IssueFactoryTests": "beyond-printed-line",
            "ThrowsFactoryTests": "beyond-printed-line", "EventFactoryTests": "beyond-printed-line",
            "CloneFactoryTests": "beyond-printed-line", "CommentedFactoryTests": "candidate",
        }
        failures = [f"{k}: wanted {v}, got {got[k][0]} {dict(got[k][1]['reasons'])}" for k, v in want.items() if got[k][0] != v]
        assert not failures, "\n".join(failures)
        assert got["VariableFactoryTests"][1]["reasons"].get("unresolved-name"), "a variable name is unresolved"
        assert got["DoneFactoryTests"][1]["tests"] == 1
        # The report is deterministic.
        first = report(analyse(root), files=True)
        assert first == report(analyse(root), files=True)
    print("self-test passed: %d cases" % len(want))


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--files", action="store_true", help="one tab-separated line for each file")
    parser.add_argument("--candidates", action="store_true", help="only the candidate paths")
    parser.add_argument("--kinds", action="store_true", help="candidate paths with shape-only or behaviour")
    parser.add_argument("--self-test", action="store_true", help="check the rules on a made-up tree")
    parser.add_argument("--root", default=ROOT, help="repository root (default: this checkout)")
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    if args.self_test:
        self_test()
        return 0
    for line in report(analyse(args.root), args.files, args.candidates, args.kinds):
        print(line)
    return 0


if __name__ == "__main__":
    sys.exit(main())
