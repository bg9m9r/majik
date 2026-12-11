#!/usr/bin/env python3
"""Write a local Commander demand TSV from Scryfall's Oracle Cards bulk export."""

import argparse
import gzip
from http.client import HTTPException
from io import BytesIO
import json
from pathlib import Path
import sys
import tempfile
from urllib.request import Request, urlopen
import zlib


MAX_INDEX = 1 << 20
MAX_DOWNLOAD = 256 << 20
MAX_ORACLE = 1 << 30
MAX_LINE = 1 << 20


def open_url(url):
    if not url.startswith("https://"):
        raise ValueError("Scryfall download URL must use HTTPS")
    headers = {"User-Agent": "CatalogReport/1.0", "Accept": "application/json, */*;q=0.8"}
    return urlopen(Request(url, headers=headers), timeout=60)


def download(response, destination, limit):
    """Copy with a hard size limit even when the response lacks Content-Length."""
    if response.status != 200:
        raise ValueError(f"Expected a complete HTTP response, got {response.status}")
    length = response.headers.get("Content-Length")
    expected = int(length) if length is not None else None
    if expected is not None and not 0 < expected <= limit:
        raise ValueError(f"Invalid download size {expected} (limit {limit} bytes)")
    size = 0
    while chunk := response.read(min(1 << 16, limit - size + 1)):
        size += len(chunk)
        if size > limit:
            raise ValueError(f"Download exceeds {limit} bytes")
        destination.write(chunk)
    if not size or (expected is not None and size != expected):
        raise ValueError("Empty or incomplete download")
    destination.seek(0)
    return size


def read_ranks(source):
    rows = {}
    with tempfile.TemporaryFile() as compressed:
        with open_url(source["jsonl_download_uri"]) as response:
            size = download(response, compressed, MAX_DOWNLOAD)
        if size != source["compressed_size"]:
            raise ValueError("Bulk size differs from Scryfall's Oracle Cards metadata")
        with gzip.GzipFile(fileobj=compressed) as cards:
            remaining = MAX_ORACLE
            while line := cards.readline(min(MAX_LINE, remaining) + 1):
                remaining -= len(line)
                if remaining < 0 or len(line) > MAX_LINE:
                    raise ValueError("Decompressed Oracle Cards data exceeds its size limit")
                card = json.loads(line)
                if not isinstance(card, dict) or not isinstance(card.get("legalities"), dict):
                    raise ValueError("Invalid Oracle Cards JSONL entry")
                rank = card.get("edhrec_rank")
                if rank is None or card["legalities"].get("commander") != "legal":
                    continue
                name = card["name"]
                type_line = card["type_line"]
                if (type(rank) is not int or rank < 1 or not isinstance(name, str) or not name.strip()
                        or not isinstance(type_line, str) or any(c in name + type_line for c in "\t\r\n")):
                    raise ValueError("Invalid Commander rank row")
                if {"Basic", "Land"}.issubset(type_line.split(" — ", 1)[0].split()):
                    continue
                if name in rows:
                    raise ValueError(f"Duplicate Oracle Cards name: {name}")
                rows[name] = (rank, type_line)
    if not rows:
        raise ValueError("No ranked Commander cards in the Oracle Cards download")
    return rows


def write_tsv(path, rows):
    partial = None
    try:
        with tempfile.NamedTemporaryFile(mode="w", dir=path.parent, prefix=".catalog-demand-",
                                         encoding="utf-8", newline="\n", delete=False) as output:
            partial = Path(output.name)
            output.write("rank\tname\ttype\n")
            for name, (rank, type_line) in sorted(rows.items(), key=lambda row: (row[1][0], row[0])):
                output.write(f"{rank}\t{name}\t{type_line}\n")
        partial.replace(path)
        partial = None
    finally:
        if partial is not None:
            partial.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="output TSV path outside the repository")
    args = parser.parse_args()
    try:
        with open_url("https://api.scryfall.com/bulk-data") as response:
            index = BytesIO()
            download(response, index, MAX_INDEX)
            source = next(item for item in json.load(index)["data"] if item["type"] == "oracle_cards")
        rows = read_ranks(source)
        updated = source["updated_at"]
        write_tsv(args.output, rows)
    except (EOFError, HTTPException, KeyError, OSError, StopIteration, TypeError, ValueError, zlib.error) as error:
        parser.exit(1, f"Could not fetch Commander demand: {error or 'Oracle Cards bulk entry missing'}\n")
    print(f"Scryfall Oracle Cards {updated}: {len(rows):,} ranked cards", file=sys.stderr)


if __name__ == "__main__":
    main()
