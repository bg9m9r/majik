#!/usr/bin/env python3
"""Write a local Commander demand TSV from Scryfall's Oracle Cards bulk export."""

import argparse
import gzip
import json
from pathlib import Path
import sys
from urllib.request import Request, urlopen


def open_url(url):
    headers = {"User-Agent": "CatalogReport/1.0", "Accept": "application/json, */*;q=0.8"}
    return urlopen(Request(url, headers=headers), timeout=60)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="output TSV path outside the repository")
    args = parser.parse_args()
    with open_url("https://api.scryfall.com/bulk-data") as response:
        source = next(item for item in json.load(response)["data"] if item["type"] == "oracle_cards")

    rows = {}
    with open_url(source["jsonl_download_uri"]) as response, gzip.GzipFile(fileobj=response) as cards:
        for line in cards:
            card = json.loads(line)
            rank = card.get("edhrec_rank")
            if rank is None or card["legalities"].get("commander") != "legal":
                continue
            name = card["name"]
            type_line = card["type_line"]
            if not {"Basic", "Land"}.issubset(type_line.split(" — ", 1)[0].split()):
                rows[name] = (rank, type_line)

    with args.output.open("w", encoding="utf-8", newline="\n") as output:
        output.write("rank\tname\ttype\n")
        for name, (rank, type_line) in sorted(rows.items(), key=lambda row: (row[1][0], row[0])):
            output.write(f"{rank}\t{name}\t{type_line}\n")
    print(f"Scryfall Oracle Cards {source['updated_at']}: {len(rows):,} ranked cards", file=sys.stderr)


if __name__ == "__main__":
    main()
