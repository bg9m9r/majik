#!/usr/bin/env python3
"""Write rule-numbers.txt: the numbers of the Comprehensive Rules that govern play (#5370).

    python Majik.Core.Api.Tests/RulesMap/extract-rule-numbers.py <path to the rules text> [--check]

The rules text is not redistributed with this repository: download it from
https://magic.wizards.com/en/rules and pass its path. Only the NUMBERS of the rules go
into rule-numbers.txt, never any text or heading. The guard test needs only that file.

A rule is a numbered line of sections 1 to 9 (before the glossary), a rule with a
decimal (704.5) or a lettered subrule (704.5j). A section head (704.) is not a rule and
is left out. Run it again when a new edition of the rules adds or removes a number, and
read the diff: a row of rules-map.tsv that loses its rule goes with it.

--check  print how many numbers the text has and whether the file is current; write nothing.
"""

import re
import sys
from pathlib import Path

RULE = re.compile(r"^([1-9]\d\d\.\d+[a-z]{0,2})\.?(\s|$)")
HEADER = (
    "# The numbers of the Comprehensive Rules (2025-11-14) that govern play: sections 1 to 9, rules and lettered\n"
    "# subrules. Numbers only; the rules text is not redistributed. Written by extract-rule-numbers.py from a\n"
    "# private copy of the text; read by RulesMap. One number to a line.\n"
)


def numbers(text: str) -> list[str]:
    lines = text.lstrip("\ufeff").splitlines()
    # The contents list comes first: the body starts at the second "1. Game Concepts".
    starts = [i for i, line in enumerate(lines) if re.match(r"^1\. Game Concepts\s*$", line)]
    if len(starts) < 2:
        return []
    found: list[str] = []
    seen: set[str] = set()
    for line in lines[starts[1] + 1:]:
        if line.strip() == "Glossary":
            break
        match = RULE.match(line)
        if match and match.group(1) not in seen:
            seen.add(match.group(1))
            found.append(match.group(1))
    return found


def sort_key(number: str):
    m = re.match(r"(\d+)\.(\d+)([a-z]*)$", number)
    return int(m.group(1)), int(m.group(2)), len(m.group(3)), m.group(3)


def main() -> int:
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if len(args) != 1:
        print(__doc__)
        return 2
    text = Path(args[0]).read_text(encoding="utf-8")
    ordered = sorted(numbers(text), key=sort_key)
    if not ordered:
        print("no rule found: is this the rules text?", file=sys.stderr)
        return 1
    out = Path(__file__).with_name("rule-numbers.txt")
    body = HEADER + "\n".join(ordered) + "\n"
    if "--check" in sys.argv:
        current = out.exists() and out.read_text(encoding="utf-8") == body
        print(f"{len(ordered)} numbers; {out.name} is {'current' if current else 'NOT current'}")
        return 0 if current else 1
    out.write_text(body, encoding="utf-8", newline="\n")
    print(f"wrote {len(ordered)} numbers to {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
