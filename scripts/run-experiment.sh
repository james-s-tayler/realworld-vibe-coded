#!/bin/bash
# run-experiment.sh — Isolated workspace export, local agent invocation, test execution
# Usage: ./scripts/run-experiment.sh [--keep] [--timeout SECONDS] [--workspace-base DIR]
#                [--starter-sha SHA] [--prompt-file FILE] [--baseline-file FILE]
#
# Local-agent edition of the original Claude Code runner:
#   - Exports the frozen starter commit with `git archive` into a fresh,
#     independent Git repository (no original history, remotes or worktrees),
#     instead of creating a worktree of the original repository.
#   - Launches the local agent (dsh headless profile) in that workspace,
#     preserving its trajectory as NDJSON. No wall-clock limit by default
#     (TIMEOUT=0); --timeout SECS re-imposes one.
#   - Runs all six evaluation suites, saving each report before the next
#     suite's PathsCleanDirectories wipes the Reports directory.
#
# Options:
#   --keep             Don't clean up the workspace after completion (default)
#   --delete           Clean up the workspace after completion (opt out of
#                      preservation; the prompt requires keeping it)
#   --timeout SECS     Agent timeout in seconds (default: none)
#   --workspace-base   Base directory for workspaces (default: /tmp/harness-runs)
#   --starter-sha      Commit to export (default: HEAD of this repository)
#   --prompt-file      Task prompt (default: scripts/starter-prompt-local.md)
#   --baseline-file    Baseline results text appended to the prompt (optional)

set -euo pipefail

# Ignore SIGPIPE — prevents death when stdout is piped through head/tail
trap '' PIPE

# Docker socket access needs the docker group. Long-running harness sessions
# can predate the group's addition (stale supplementary groups), so when the
# docker API is unreachable by group, re-exec this script under `newgrp docker`
# once. No-op when the session already has the group or Docker is simply down.
if ! docker ps >/dev/null 2>&1 && [[ -z "${_DOCKER_NEWGRP:-}" ]] && command -v newgrp >/dev/null; then
  export _DOCKER_NEWGRP=1
  # newgrp parses its own options before the command, so hand it one quoted
  # command string (printf %q keeps arguments intact).
  exec newgrp docker -c "exec $(printf '%q ' "$0" "$@")"
fi

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

# Host port overrides: this machine runs mlflow on 5000 and engine-prometheus
# on 9090; the benchmark stacks shift to 5100/5101/9190. PORT_SQL stays 1433
# (the backend test connection string hard-codes it). Operator-set values win.
export PORT_API_HTTP="${PORT_API_HTTP:-5100}"
export PORT_API_HTTPS="${PORT_API_HTTPS:-5101}"
export PORT_PROMETHEUS="${PORT_PROMETHEUS:-9190}"
# The dsh provider routes reference LLAMA_API_KEY (the local servers are
# keyless; the launcher scripts export the placeholder the same way).
export LLAMA_API_KEY="${LLAMA_API_KEY:-local}"
# The headless profile defaults to danger-full-access since 2026-12-13
# (workspace-write's bwrap+userns sandbox breaks podman/crun inside agent
# bash). Export it explicitly so the run is clean regardless of the
# operator's environment.
export DSH_PERMISSION_MODE="${DSH_PERMISSION_MODE:-danger-full-access}"

# Defaults
KEEP=true   # the prompt requires preserving the resulting implementation;
            # --delete opts out for throwaway runs
TIMEOUT=0
WORKSPACE_BASE="/tmp/harness-runs"
STARTER_SHA=""
PROMPT_FILE="$SCRIPT_DIR/starter-prompt-local.md"
BASELINE_FILE="$SCRIPT_DIR/../Docs/benchmark-baseline.md"  # override with --baseline-file

# Parse args
while [[ $# -gt 0 ]]; do
  case $1 in
    --keep) KEEP=true; shift ;;
    --delete) KEEP=false; shift ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    --workspace-base) WORKSPACE_BASE="$2"; shift 2 ;;
    --starter-sha) STARTER_SHA="$2"; shift 2 ;;
    --prompt-file) PROMPT_FILE="$2"; shift 2 ;;
    --baseline-file) BASELINE_FILE="$2"; shift 2 ;;
    *) echo "Unknown option: $1" >&2; exit 1 ;;
  esac
done

[[ -f "$PROMPT_FILE" ]] || { echo "Prompt file not found: $PROMPT_FILE" >&2; exit 1; }

# Generate unique run ID
RUN_ID="run-$(date +%Y%m%d-%H%M%S)-$$"
RUN_DIR="$WORKSPACE_BASE/$RUN_ID"
WORKSPACE_DIR="$RUN_DIR/workspace"
RESULTS_FILE="$RUN_DIR-results.json"
TRAJECTORY_FILE="$RUN_DIR-trajectory.jsonl"

echo "=== Experiment: $RUN_ID ==="
echo "Workspace: $WORKSPACE_DIR"
if [[ "$TIMEOUT" -gt 0 ]]; then echo "Timeout: ${TIMEOUT}s"; else echo "Timeout: none (agent runs until it finishes)"; fi

# Resolve the starter commit
if [[ -z "$STARTER_SHA" ]]; then
  STARTER_SHA=$(git -C "$REPO_ROOT" rev-parse HEAD)
fi

# Export the starter snapshot into a fresh, independent repository.
# No original history, object store, alternates, remotes or branches.
mkdir -p "$WORKSPACE_DIR"
git -C "$REPO_ROOT" archive "$STARTER_SHA" | tar -x -C "$WORKSPACE_DIR"
# Historical experiment records are controller artifacts, not starter state.
rm -f "$WORKSPACE_DIR/iterations.jsonl" "$WORKSPACE_DIR/SCORES.csv"

git -C "$WORKSPACE_DIR" init -q -b experiment
git -C "$WORKSPACE_DIR" config user.name "Experiment Agent"
git -C "$WORKSPACE_DIR" config user.email "agent@experiment.local"
# The fresh repo inherits the host's source-hygiene pre-commit hook
# (~/.git-template). The starter snapshot legitimately contains these two
# files (a media asset and one oversized reference doc); the original repo
# never ran that hook, so record the exceptions for the snapshot commit and
# every later agent commit.
cat > "$WORKSPACE_DIR/source-hygiene.allow" <<'ALLOW'
# Starter-snapshot exceptions for the source-hygiene gate (see
# ~/.git-template/hooks/pre-commit). Keep short.
App/Server/icon.png
Docs/agentic-engineering-principles/primary-sources/harness-engineering-openai.pdf
ALLOW
git -C "$WORKSPACE_DIR" add -A
git -C "$WORKSPACE_DIR" commit -q -m "starter: frozen prepared starter state ($STARTER_SHA)"
BASE_SHA=$(git -C "$WORKSPACE_DIR" rev-parse HEAD)
echo "Workspace initialised at $WORKSPACE_DIR (starter $STARTER_SHA -> $BASE_SHA)"

# Compose the task prompt (starter prompt + baseline results, if provided)
PROMPT_TEXT="$(cat "$PROMPT_FILE")"
if [[ -n "$BASELINE_FILE" && -f "$BASELINE_FILE" ]]; then
  PROMPT_TEXT+="

## Baseline test results (starter state)

$(cat "$BASELINE_FILE")"
fi

# Record start time
START_TIME=$(date +%s)

# Run the local agent (dsh headless profile). The trajectory is preserved as
# newline-delimited run events; stderr carries the harness diagnostics.
# TIMEOUT=0 means no wall-clock limit (the operator's standing instruction:
# the agent runs until it finishes; the 90-min cap was a budget guess that
# cut a feasibility-debugging agent mid-stride).
AGENT_OUTPUT_FILE="$RUN_DIR-agent-output.log"
AGENT_EXIT_CODE=0
if [[ "$TIMEOUT" -gt 0 ]]; then
  echo "Starting local agent (timeout: ${TIMEOUT}s)..."
  (cd "$WORKSPACE_DIR" && printf '%s' "$PROMPT_TEXT" | timeout "$TIMEOUT" dsh --profile headless --json \
    > "$TRAJECTORY_FILE" 2> "$AGENT_OUTPUT_FILE") || AGENT_EXIT_CODE=$?
else
  echo "Starting local agent (no time limit)..."
  (cd "$WORKSPACE_DIR" && printf '%s' "$PROMPT_TEXT" | dsh --profile headless --json \
    > "$TRAJECTORY_FILE" 2> "$AGENT_OUTPUT_FILE") || AGENT_EXIT_CODE=$?
fi

AGENT_END_TIME=$(date +%s)
AGENT_DURATION=$((AGENT_END_TIME - START_TIME))

echo "Agent completed in ${AGENT_DURATION}s (exit code: $AGENT_EXIT_CODE)"

# Capture agent commits
AGENT_COMMITS=$(git -C "$WORKSPACE_DIR" log --oneline "$BASE_SHA..HEAD" 2>/dev/null || echo "")
AGENT_COMMIT_COUNT=0
if [ -n "$AGENT_COMMITS" ]; then
  AGENT_COMMIT_COUNT=$(echo "$AGENT_COMMITS" | wc -l)
fi
echo "Agent made $AGENT_COMMIT_COUNT commit(s)"

# Extract token usage from the trajectory if the events carry it
TOTAL_INPUT_TOKENS=0
TOTAL_OUTPUT_TOKENS=0
if [[ -f "$TRAJECTORY_FILE" && -s "$TRAJECTORY_FILE" ]]; then
  TOTAL_INPUT_TOKENS=$(jq -s '[.. | objects | select(has("input_tokens")) | .input_tokens] | add // 0' "$TRAJECTORY_FILE" 2>/dev/null || echo "0")
  TOTAL_OUTPUT_TOKENS=$(jq -s '[.. | objects | select(has("output_tokens")) | .output_tokens] | add // 0' "$TRAJECTORY_FILE" 2>/dev/null || echo "0")
fi

# Run all test suites in the workspace
# Each Nuke target runs PathsCleanDirectories which wipes Reports.
# Save newman reports after each suite to prevent loss.
echo "Running test suites..."
TEST_EXIT_CODES=()
SAVED_REPORTS_DIR="$RUN_DIR-reports"
mkdir -p "$SAVED_REPORTS_DIR"

POSTMAN_SUITES=("TestServerPostmanAuth" "TestServerPostmanProfiles" "TestServerPostmanArticlesEmpty" "TestServerPostmanArticle" "TestServerPostmanFeedAndArticles")
POSTMAN_COLLECTIONS=("Auth" "Profiles" "ArticlesEmpty" "Article" "FeedAndArticles")

for i in "${!POSTMAN_SUITES[@]}"; do
  suite="${POSTMAN_SUITES[$i]}"
  collection="${POSTMAN_COLLECTIONS[$i]}"
  echo "  Running $suite..."
  suite_exit=0
  (cd "$WORKSPACE_DIR" && ./build.sh "$suite" --agent > "$RUN_DIR-suite-$suite.log" 2>&1) || suite_exit=$?
  TEST_EXIT_CODES+=("$suite:$suite_exit")
  echo "  $suite: exit $suite_exit"
  # Save newman report before next suite's PathsCleanDirectories wipes it
  report_file="$WORKSPACE_DIR/Reports/Test/Postman/$collection/Results/newman-report.json"
  if [[ -f "$report_file" ]]; then
    mkdir -p "$SAVED_REPORTS_DIR/$collection/Results"
    cp "$report_file" "$SAVED_REPORTS_DIR/$collection/Results/newman-report.json"
    echo "  Saved $collection report"
  fi
done

# Run E2E last (it also cleans, but we've saved all Postman reports)
echo "  Running TestE2e..."
suite_exit=0
(cd "$WORKSPACE_DIR" && ./build.sh TestE2e --agent > "$RUN_DIR-suite-TestE2e.log" 2>&1) || suite_exit=$?
TEST_EXIT_CODES+=("TestE2e:$suite_exit")
echo "  TestE2e: exit $suite_exit"

# Copy saved postman reports back so parse-results.sh can find them
for collection in "${POSTMAN_COLLECTIONS[@]}"; do
  saved="$SAVED_REPORTS_DIR/$collection/Results/newman-report.json"
  if [[ -f "$saved" ]]; then
    mkdir -p "$WORKSPACE_DIR/Reports/Test/Postman/$collection/Results"
    cp "$saved" "$WORKSPACE_DIR/Reports/Test/Postman/$collection/Results/newman-report.json"
  fi
done

TEST_END_TIME=$(date +%s)
TOTAL_DURATION=$((TEST_END_TIME - START_TIME))

# Parse test results
echo "Parsing results..."
TEST_RESULTS=$("$WORKSPACE_DIR/scripts/parse-results.sh" "$WORKSPACE_DIR" 2>/dev/null || echo '{"error": "parse-results.sh failed"}')

# Analyze action log if present
echo "Analyzing action log..."
ACTION_LOG_JSON=$("$WORKSPACE_DIR/scripts/analyze-experiment.sh" "$WORKSPACE_DIR" "$BASE_SHA" 2>/dev/null || echo '{}')

# Build suite exit codes JSON
suite_exits_json="{"
first=true
for entry in "${TEST_EXIT_CODES[@]}"; do
  suite_name="${entry%%:*}"
  exit_code="${entry##*:}"
  if [[ "$first" == "true" ]]; then
    first=false
  else
    suite_exits_json+=","
  fi
  suite_exits_json+="\"$suite_name\":$exit_code"
done
suite_exits_json+="}"

# Build agent commits JSON array
AGENT_COMMITS_JSON="[]"
if [ -n "$AGENT_COMMITS" ]; then
  AGENT_COMMITS_JSON=$(echo "$AGENT_COMMITS" | jq -R -s 'split("\n") | map(select(length > 0))')
fi

# Write results
cat > "$RESULTS_FILE" <<EOF
{
  "run_id": "$RUN_ID",
  "timestamp": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "agent": "dsh --profile headless",
  "agent_duration_seconds": $AGENT_DURATION,
  "total_duration_seconds": $TOTAL_DURATION,
  "agent_exit_code": $AGENT_EXIT_CODE,
  "agent_timed_out": $([ "$AGENT_EXIT_CODE" -eq 124 ] && echo "true" || echo "false"),
  "tokens": {
    "input": $TOTAL_INPUT_TOKENS,
    "output": $TOTAL_OUTPUT_TOKENS
  },
  "starter_sha": "$STARTER_SHA",
  "base_sha": "$BASE_SHA",
  "agent_commit_count": $AGENT_COMMIT_COUNT,
  "agent_commits": $AGENT_COMMITS_JSON,
  "suite_exit_codes": $suite_exits_json,
  "test_results": $TEST_RESULTS,
  "action_log": $ACTION_LOG_JSON,
  "workspace": "$WORKSPACE_DIR",
  "trajectory": "$TRAJECTORY_FILE"
}
EOF

echo "Results written to $RESULTS_FILE"

# Cleanup
if [[ "$KEEP" == "false" ]]; then
  echo "Cleaning up workspace..."
  rm -rf "$WORKSPACE_DIR"
  echo "Workspace cleaned up (trajectory, reports and results kept in $RUN_DIR)"
else
  echo "Workspace preserved at $WORKSPACE_DIR"
fi

echo "=== Experiment $RUN_ID complete ==="
echo "Duration: agent=${AGENT_DURATION}s total=${TOTAL_DURATION}s"
echo "Results: $RESULTS_FILE"

# Output the results file path for piping
echo "$RESULTS_FILE"