#!/usr/bin/env bash
# Rule 707.2. Pass --dry-run --diff to inspect the mechanical changes.
set -euo pipefail
cd "$(dirname "$0")/.."
exec dotnet run --project scripts/codemod -- --rewrite permanent-source \
    --path Majik.Core/CardData --path Majik.Core/Keywords --path Majik.Core/Tokens \
    --path Majik.Core/Abilities/BattleCry.cs "$@"
