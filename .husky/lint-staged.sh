#!/bin/sh
# Applies csharp-lint's safe fixes to staged C# files and re-stages them.
# Partially staged files are skipped: csharp-lint reads whole projects from
# disk, so it needs the real file, and staging that would add unstaged hunks.
# For the same reason, do not pass ${staged} here: Husky's temp copies would
# duplicate types in the project and make csharp-lint delete used members.
set -e

partial=$(git -c core.quotePath=false diff --name-only -- '*.cs')
staged=$(git -c core.quotePath=false diff --cached --name-only --diff-filter=ACMR -- '*.cs')
[ -n "$staged" ] || exit 0

skipped=$(printf '%s\n' "$staged" | grep -xF -e "$partial" || true)
files=$(printf '%s\n' "$staged" | grep -vxF -e "$partial" || true)

if [ -n "$skipped" ]; then
    echo "csharp-lint skipped partially staged files:"
    printf '%s\n' "$skipped"
fi

[ -n "$files" ] || exit 0

# Only show the report on failure; it also lists findings that have no fix.
report=$(printf '%s\n' "$files" | tr '\n' '\0' | xargs -0 dotnet csharp-lint --fix 2>&1) || {
    printf '%s\n' "$report"
    exit 1
}

printf '%s\n' "$files" | tr '\n' '\0' | xargs -0 git add --
