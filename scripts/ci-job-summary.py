#!/usr/bin/env python3
"""CI job summary lines for the step summary (#5261).

  ci-job-summary.py duration <name> <start-epoch> <limit-minutes>
      one line: the job's elapsed time against its timeout-minutes, with a
      warning above 70% (the share a passing run should stay under).
  ci-job-summary.py classes <trx-dir> [top-n]
      the slowest test classes of the TRX files in a directory, and the totals.
  ci-job-summary.py blame <results-dir>
      unfinished tests from any VSTest blame sequences in the directory.

Commands print Markdown on stdout; the workflow appends it to $GITHUB_STEP_SUMMARY.
"""
import collections
import pathlib
import re
import sys
import time
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def seconds(text):
    h, m, s = text.split(":")
    return int(h) * 3600 + int(m) * 60 + float(s)


def duration(name, start, limit_min):
    elapsed = time.time() - float(start)
    pct = 100 * elapsed / (limit_min * 60)
    flag = " **over 70% of the limit: split or speed up (#5261)**" if pct > 70 else ""
    print(f"**{name}**: {int(elapsed // 60)}m{int(elapsed % 60):02d}s of {limit_min} min ({pct:.0f}%){flag}")


def classes(trx_dir, top):
    per_class = collections.Counter()
    count = collections.Counter()
    for trx in pathlib.Path(trx_dir).glob("*.trx"):
        root = ET.parse(trx).getroot()
        class_of = {}
        for ut in root.iter("{%s}UnitTest" % NS["t"]):
            tm = ut.find("t:TestMethod", NS)
            if tm is not None:
                class_of[ut.get("id")] = tm.get("className")
        for r in root.iter("{%s}UnitTestResult" % NS["t"]):
            cls = class_of.get(r.get("testId"), "?")
            per_class[cls] += seconds(r.get("duration", "00:00:00"))
            count[cls] += 1
    total = sum(per_class.values())
    print(f"Tests: {sum(count.values())} in {len(per_class)} classes, {total:.0f}s summed test time.\n")
    print("| Slowest classes | Tests | Seconds |\n| --- | ---: | ---: |")
    for cls, sec in per_class.most_common(top):
        print(f"| {cls} | {count[cls]} | {sec:.1f} |")


def blame(results_dir):
    unfinished = set()
    for sequence in pathlib.Path(results_dir).rglob("Sequence_*.xml"):
        try:
            root = ET.parse(sequence).getroot()
        except (OSError, ET.ParseError, LookupError, ValueError) as error:
            print(f"Warning: could not read {str(sequence)!r}: {str(error)!r}", file=sys.stderr)
            continue

        for test in root.iter("Test"):
            name = test.get("Name", "").strip()
            if test.get("Completed") == "False" and name:
                unfinished.add(name)

    if unfinished:
        print("### Unfinished tests at testhost abort\n")
        for name in sorted(unfinished):
            name = " ".join(name.splitlines())
            # A longer backtick run keeps the whole name in one Markdown code span.
            ticks = "`" * (1 + max(map(len, re.findall(r"`+", name)), default=0))
            print(f"- {ticks} {name} {ticks}")


if __name__ == "__main__":
    a = sys.argv[1:]
    if len(a) == 4 and a[0] == "duration":
        duration(a[1], a[2], float(a[3]))
    elif len(a) >= 2 and a[0] == "classes":
        classes(a[1], int(a[2]) if len(a) > 2 else 15)
    elif len(a) == 2 and a[0] == "blame":
        blame(a[1])
    else:
        print(__doc__)
        sys.exit(2)
