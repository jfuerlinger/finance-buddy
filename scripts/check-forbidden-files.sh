#!/usr/bin/env bash
# Meldet Dateien, die laut .gitignore nicht ins Repository gehören,
# auch wenn sie mit "git add -f" erzwungen wurden.
#
#   check-forbidden-files.sh               vorgemerkte Dateien (pre-commit)
#   check-forbidden-files.sh --tracked     alle versionierten Dateien
#   check-forbidden-files.sh <von>..<bis>  alle Dateien aus diesen Commits
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

files=$(mktemp)
hits=$(mktemp)
trap 'rm -f "$files" "$hits"' EXIT

case "${1:-}" in
  "")        git diff --cached --name-only --no-renames --diff-filter=d -z > "$files" ;;
  --tracked) git ls-files -z > "$files" ;;
  *)         git log --format= --name-only --no-renames --diff-filter=d -z "$1" > "$files" ;;
esac

# ignoreCase: Depot.CSV soll auch unter Linux auffallen.
status=0
git -c core.ignoreCase=true check-ignore --no-index -z --stdin < "$files" > "$hits" || status=$?

case "$status" in
  0)
    echo "Diese Dateien dürfen nicht ins Repository (siehe SECURITY.md):" >&2
    tr '\0' '\n' < "$hits" | sort -u | sed 's/^/  /' >&2
    exit 1
    ;;
  1) echo "Keine verbotenen Dateien gefunden." ;;
  *) exit "$status" ;;
esac
