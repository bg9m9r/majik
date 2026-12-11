"""Seed the synchronous entry inventory from an EntryBaselineReport build."""
import argparse
from functools import lru_cache
from pathlib import Path
import re


TABLE = Path("Majik.Core.Analyzers/awaited-entry-sites.tsv")
WARNING = re.compile(
    r"^(.*)\((\d+),\d+\): (?:warning|error) MJKB13: .*?\[([0-9A-F]{64}\.\d+)\]"
)
LIVE = {
    "CollectedCompany", "Ephemerate", "Flickerwisp", "GoblinEngineer",
    "Refurbish", "TameshiRealityArchitect", "AetherVial", "OtherworldlyJourney",
}
SPECIAL = re.compile(r"Tapped|Token|Aura|FaceDown|Manifest|Ninjutsu|Pregame|OpeningHand")


@lru_cache(maxsize=None)
def source_lines(file):
    return file.read_text(encoding="utf-8-sig").splitlines()


def entry(file, line):
    source = file.stem.removesuffix("Factory")
    if source in LIVE:
        return "#5517", "Playable route awaiting its entry-choice conversion"
    if SPECIAL.search(file.as_posix()) or SPECIAL.search(line):
        return "#5519", "Tapped entry, token, Aura or special entry path"
    return "#5518", "Existing zone move or fallback with a possible battlefield destination"


def regenerate(report):
    generated = {}
    for message in report.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        match = WARNING.match(message)
        if match is None:
            continue
        path, line, site = match.groups()
        relative = Path(path).resolve().relative_to(Path.cwd())
        owner, reason = entry(relative, source_lines(relative)[int(line) - 1])
        generated[site] = f"{site}\t{owner}\t{reason} ({relative.as_posix()})"
    if not generated:
        raise SystemExit("No MJKB13 sites found. Build with EntryBaselineReport=true and keep the diagnostics.")
    TABLE.write_text("# Site fingerprint\tOwner item\tReason\n"
                     + "".join(generated[key] + "\n" for key in sorted(generated)),
                     encoding="utf-8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, required=True)
    regenerate(parser.parse_args().report)
