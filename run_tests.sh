#!/usr/bin/env sh
# Runs the Low Poly Worldbuilder test suites in Unity batch mode.
# Usage: ./run_tests.sh [All|EditMode|PlayMode] [testFilter]
# Set UNITY_EDITOR to override the editor path. The project must not be open in the editor.
set -u
PLATFORM="${1:-All}"
FILTER="${2:-}"
TOOL_ROOT="$(cd "$(dirname "$0")" && pwd)"

PROJECT="$TOOL_ROOT"
while [ "$PROJECT" != "/" ] && [ ! -f "$PROJECT/ProjectSettings/ProjectVersion.txt" ]; do
  PROJECT="$(dirname "$PROJECT")"
done
[ -f "$PROJECT/ProjectSettings/ProjectVersion.txt" ] || { echo "No Unity project found above $TOOL_ROOT"; exit 1; }
TOOL_REL="${TOOL_ROOT#"$PROJECT"/}"
TOOL_PAT="$(echo "$TOOL_REL" | sed 's#/#[\/]#g')"

VERSION="$(sed -n 's/^m_EditorVersion:[[:space:]]*//p' "$PROJECT/ProjectSettings/ProjectVersion.txt" | tr -d '\r')"
if [ -z "${UNITY_EDITOR:-}" ]; then
  case "$(uname -s)" in
    Darwin) UNITY_EDITOR="/Applications/Unity/Hub/Editor/$VERSION/Unity.app/Contents/MacOS/Unity" ;;
    Linux) UNITY_EDITOR="$HOME/Unity/Hub/Editor/$VERSION/Editor/Unity" ;;
    *) UNITY_EDITOR="/c/Program Files/Unity/Hub/Editor/$VERSION/Editor/Unity.exe" ;;
  esac
fi
[ -x "$UNITY_EDITOR" ] || [ -f "$UNITY_EDITOR" ] || { echo "Unity editor not found: $UNITY_EDITOR"; exit 1; }

OUT="$PROJECT/Logs/LPW"
mkdir -p "$OUT"
FAILED=0
[ "$PLATFORM" = "All" ] && PLATFORMS="EditMode PlayMode" || PLATFORMS="$PLATFORM"

for P in $PLATFORMS; do
  XML="$OUT/results-$P.xml"; LOG="$OUT/log-$P.log"
  rm -f "$XML"
  if [ -n "$FILTER" ]; then
    "$UNITY_EDITOR" -batchmode -projectPath "$PROJECT" -runTests -testPlatform "$P" -testResults "$XML" -logFile "$LOG" -testFilter "$FILTER"
  else
    "$UNITY_EDITOR" -batchmode -projectPath "$PROJECT" -runTests -testPlatform "$P" -testResults "$XML" -logFile "$LOG"
  fi
  CODE=$?
  if [ ! -f "$XML" ]; then echo "[$P] no results (exit $CODE), see $LOG"; FAILED=1; continue; fi
  SUMMARY="$(grep -o '<test-run [^>]*>' "$XML" | head -1)"
  attr() { echo "$SUMMARY" | sed -n "s/.* $1=\"\([^\"]*\)\".*/\1/p"; }
  echo "[$P] total $(attr total), passed $(attr passed), failed $(attr failed), skipped $(attr skipped)"
  grep -o '<test-case [^>]*result="Failed"[^>]*>' "$XML" | sed -n 's/.*fullname="\([^"]*\)".*/  FAIL \1/p'
  [ "$CODE" -ne 0 ] && FAILED=1
  if grep -E "$TOOL_PAT.*(warning|error) CS[0-9]+" "$LOG" | sed 's/\\/\//g' | sort -u | grep . ; then
    echo "Compiler warnings or errors found in $TOOL_REL"; FAILED=1
  fi
done
exit $FAILED
