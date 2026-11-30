#!/usr/bin/env bash
# #4001 — proves the mechanical part of the resolving-game rewrite.
#
#   scripts/resolving-game-rewriter/verify.sh <from> [<to>]
#
# Takes Majik.Core/CardData as it is at <from>, runs the rewriter over it, and
# compares the result with Majik.Core/CardData at <to> (default: <from>).
#   verify.sh <hand-edit commit> <rewrite commit>   the rewrite commit is exactly
#                                                   the rewriter's output
#   verify.sh HEAD                                  the rewriter is idempotent on
#                                                   HEAD (nothing left to rewrite)
# Exits non-zero and prints the difference when they differ. Run from the
# repository root. Uses git archive into a temporary directory: no worktree,
# nothing in the checkout changes.
set -euo pipefail

from=${1:?usage: verify.sh <from> [<to>]}
to=${2:-$from}
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/run" "$tmp/expected"

git archive "$from" Majik.Core/CardData | tar -x -C "$tmp/run"
git archive "$to" Majik.Core/CardData | tar -x -C "$tmp/expected"

dotnet run --project scripts/resolving-game-rewriter -- "$tmp/run/Majik.Core/CardData" --fix | tail -n 12

if diff -r --strip-trailing-cr "$tmp/expected/Majik.Core/CardData" "$tmp/run/Majik.Core/CardData"; then
  echo "OK: the rewriter applied to $from gives exactly Majik.Core/CardData at $to"
else
  echo "DIFFERENT: the rewriter applied to $from does not give $to (diff above)" >&2
  exit 1
fi
