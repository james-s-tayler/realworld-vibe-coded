#!/bin/bash
# parse-results.sh — Parse test output from Reports/ directory into JSON counts
# Usage: ./scripts/parse-results.sh [REPO_ROOT]
#
# Parses Newman JSON reports and E2E TRX results into a unified JSON object:
# {
#   "postman": { "Auth": { "total": N, "passed": N, "failed": N, "skipped": N, "missing": bool }, ... },
#   "e2e": { "total": N, "passed": N, "failed": N, "skipped": N, "missing": bool },
#   "summary": { "total": N, "passed": N, "failed": N, "skipped": N,
#                "complete": bool, "all_passing": bool }
# }
#
# A result is "complete" when every evaluation report exists (a missing report
# is not a zero-test suite — it is an absent one). all_passing requires a
# complete run with zero failures and zero skips, so a suite that never ran,
# bailed early, or skipped tests can no longer masquerade as success.

set -euo pipefail

REPO_ROOT="${1:-$(pwd)}"
REPORTS_DIR="$REPO_ROOT/Reports/Test"

POSTMAN_COLLECTIONS=("Auth" "Profiles" "ArticlesEmpty" "Article" "FeedAndArticles")

# Start building JSON
postman_json="{"
total_all=0
passed_all=0
failed_all=0
skipped_all=0
complete=true
first=true

for collection in "${POSTMAN_COLLECTIONS[@]}"; do
  report_file="$REPORTS_DIR/Postman/$collection/Results/newman-report.json"

  if [[ -f "$report_file" ]]; then
    missing=false
    total=$(jq '.run.stats.assertions.total // 0' "$report_file")
    failed=$(jq '.run.stats.assertions.failed // 0' "$report_file")
    # Newman reports pending assertions; TRX-style skips are parsed below.
    pending=$(jq '.run.stats.assertions.pending // 0' "$report_file")
    skipped=$pending
    passed=$((total - failed - skipped))
    [[ "$passed" -ge 0 ]] || passed=0
  else
    missing=true
    complete=false
    total=0
    passed=0
    failed=0
    skipped=0
  fi

  total_all=$((total_all + total))
  passed_all=$((passed_all + passed))
  failed_all=$((failed_all + failed))
  skipped_all=$((skipped_all + skipped))

  if [[ "$first" == "true" ]]; then
    first=false
  else
    postman_json+=","
  fi
  postman_json+="\"$collection\":{\"total\":$total,\"passed\":$passed,\"failed\":$failed,\"skipped\":$skipped,\"missing\":$missing}"
done
postman_json+="}"

# Parse E2E TRX results
e2e_trx="$REPORTS_DIR/e2e/Results/e2e-results.trx"
if [[ -f "$e2e_trx" ]]; then
  missing=false
  # TRX is XML — extract Counters from ResultSummary
  e2e_total=$(xmllint --xpath 'string(//*[local-name()="Counters"]/@total)' "$e2e_trx" 2>/dev/null || echo "0")
  e2e_passed=$(xmllint --xpath 'string(//*[local-name()="Counters"]/@passed)' "$e2e_trx" 2>/dev/null || echo "0")
  e2e_failed=$(xmllint --xpath 'string(//*[local-name()="Counters"]/@failed)' "$e2e_trx" 2>/dev/null || echo "0")
  e2e_skipped=$(xmllint --xpath 'string(//*[local-name()="Counters"]/@skipped)' "$e2e_trx" 2>/dev/null || echo "0")

  # Handle empty strings
  e2e_total=${e2e_total:-0}
  e2e_passed=${e2e_passed:-0}
  e2e_failed=${e2e_failed:-0}
  e2e_skipped=${e2e_skipped:-0}
else
  missing=true
  complete=false
  e2e_total=0
  e2e_passed=0
  e2e_failed=0
  e2e_skipped=0
fi

total_all=$((total_all + e2e_total))
passed_all=$((passed_all + e2e_passed))
failed_all=$((failed_all + e2e_failed))
skipped_all=$((skipped_all + e2e_skipped))

if [[ "$complete" == "true" && "$failed_all" -eq 0 && "$skipped_all" -eq 0 && "$total_all" -gt 0 ]]; then
  all_passing="true"
else
  all_passing="false"
fi

# Output unified JSON
cat <<EOF
{
  "postman": $postman_json,
  "e2e": {"total": $e2e_total, "passed": $e2e_passed, "failed": $e2e_failed, "skipped": $e2e_skipped, "missing": $missing},
  "summary": {"total": $total_all, "passed": $passed_all, "failed": $failed_all, "skipped": $skipped_all, "complete": $complete, "all_passing": $all_passing}
}
EOF