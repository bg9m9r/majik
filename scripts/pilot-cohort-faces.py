"""Reproduce the face data for the frozen L11 cohort from the same part-one revision."""
import csv
import gzip
import json
from pathlib import Path
import subprocess

root = Path(__file__).resolve().parents[1]
folder = root / "Majik.Core.Api.Tests/NodePilot"
revision = "2984aeadbcad55f75d83b70d449a9f770d5e29ff"
seed = "Majik.Core/CardData/Embedded/modern-cards.json.gz"
fields = ("name", "layout", "manaCost", "typeLine", "power", "toughness", "loyalty", "colors", "oracleText", "faces")

with (folder / "part1-lines.tsv").open(encoding="utf-8", newline="") as source:
    rows = csv.reader(source, delimiter="\t")
    next(rows)
    names = {row[0] for row in rows}
pool = json.loads(gzip.decompress(subprocess.check_output(["git", "show", f"{revision}:{seed}"], cwd=root)))
cards = sorted(({k: c[k] for k in fields if c.get(k) is not None} for c in pool if c["name"] in names),
               key=lambda c: c["name"])
if {c["name"] for c in cards} != names:
    raise ValueError("Missing original printings")
raw = json.dumps(cards, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
with (folder / "part1-faces.json.gz").open("wb") as output:
    with gzip.GzipFile(filename="", mode="wb", fileobj=output, mtime=0) as compressed:
        compressed.write(raw)
print(f"{len(cards)} original card printings")
