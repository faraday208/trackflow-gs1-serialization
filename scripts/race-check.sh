#!/usr/bin/env bash
# Race check for the soft-delete referential integrity guarantees.
#
# Since soft delete replaced hard delete, the database foreign keys no longer stop a child from pointing at a
# deleted parent. The services protect that with a lock on the parent row. This script proves it under real
# concurrency: for N iterations it creates demo data, fires a delete of the parent and a create of a child at the
# same moment, and finally asks SQL Server for orphans (a live child whose parent is soft-deleted).
# One more scenario covers the GTIN rule: a product's GTIN cannot change once it has had a work order.
# Two scenarios cover the unique values: concurrent duplicates must be answered with 409 (never 5xx) and the database
# must hold exactly one winner; SSCC allocation across work orders of one company must never collide.
#
# Scenarios (all run per iteration count):
#   customer   DELETE /api/customers/{id}   against   POST /api/products          (customer deleted, product created)
#   product    DELETE /api/products/{id}    against   POST /api/workorders        (product deleted, work order created)
#   workorder  DELETE /api/workorders/{id}  against   POST /api/workorders/{id}/aggregate
#   gtinchange PUT /api/products/{id} (new GTIN)  against   POST /api/workorders  (stored barcodes must match the product GTIN)
#   duplicate  two POST /api/customers with the same GLN, and two POST /api/products with the same GTIN under two
#              customers: exactly one 201 and one 409 each, no duplicate live GLN / GTIN
#   sscc       4 work orders of one customer (verified serials), POST .../aggregate on all four at once: all 200,
#              every packing unit has a distinct, valid 18-digit SSCC
#
# Exits 0 only when there are no integrity violations, no 5xx (or failed/timed-out) responses and no unexpected answer
# in the duplicate and sscc scenarios. Prints a status code summary.
# Safe to re-run: it only creates demo rows named "race-check-<run id>-..." and never deletes anything it did not
# create. The rows stay in the database volume (soft deleted or not); orphans are counted for this run only.
#
# Requires: curl, jq, and the compose stack running (docker compose up -d --build) because the orphan query runs
# through `docker compose exec sqlserver` with the container's own $MSSQL_SA_PASSWORD (never printed, never read
# from .env here).
#
# SQLite stack (docker-compose.demo.yml): add -d sqlite -V <docker volume holding trackflow.db>. The same integrity
# checks then run as SQLite SQL (same questions, same counts) inside a throwaway python container that opens the
# database file read-only from that volume (the image is the one scripts/epcis-validate.sh pins). `-l <container>` also
# counts "database is locked" lines in that API container's log since the run started. The API under test must run
# with the demo limits off or raised (RATE_LIMIT_ENABLED=false, DEMO_ENABLED=false, large LIMIT_* values): the
# rate limit and the work order caps would otherwise answer 429 / 409 to a load this size.
#
# If the API is protected, export TRACKFLOW_API_KEY first; it is sent as the X-Api-Key header.
#
# Usage: scripts/race-check.sh [-n iterations] [-p parallelism] [-u api-url] [-s "customer product workorder"]
#                              [-d sqlserver|sqlite] [-V sqlite-volume] [-l api-container]
#   defaults: -n 200 -p 8 -u http://localhost:5101 -s all six scenarios -d sqlserver
set -uo pipefail

N=200
PAR=8
API="http://localhost:5101"
SCENARIOS="customer product workorder gtinchange duplicate sscc"
DB="sqlserver"
SQLITE_VOLUME=""
LOG_CONTAINER=""
while getopts "n:p:u:s:d:V:l:" opt; do
  case $opt in
    n) N=$OPTARG ;;
    p) PAR=$OPTARG ;;
    u) API=$OPTARG ;;
    s) SCENARIOS=$OPTARG ;;
    d) DB=$OPTARG ;;
    V) SQLITE_VOLUME=$OPTARG ;;
    l) LOG_CONTAINER=$OPTARG ;;
    *) sed -n '2,48p' "$0"; exit 2 ;;
  esac
done
case $DB in
  sqlserver) ;;
  sqlite) [ -n "$SQLITE_VOLUME" ] || { echo "-d sqlite needs -V <docker volume that holds trackflow.db>" >&2; exit 2; } ;;
  *) echo "-d must be sqlserver or sqlite" >&2; exit 2 ;;
esac

cd "$(dirname "$0")/.."
RUN="$(date +%s)$RANDOM"
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
: >"$WORK/results.txt"
GTIN_BASE=$(((RANDOM * 32768 + RANDOM) % 400000000))
export TRACKFLOW_API_KEY="${TRACKFLOW_API_KEY:-}"
export API WORK RUN GTIN_BASE N

# GS1 mod-10 check digit: weights 3,1,3,... starting from the rightmost digit.
check_digit() {
  local digits=$1 sum=0 weight=3 i
  for ((i = ${#digits} - 1; i >= 0; i--)); do
    sum=$((sum + ${digits:i:1} * weight))
    weight=$((4 - weight))
  done
  echo $(((10 - sum % 10) % 10))
}

# The key reaches curl through a config stream (-K), not as an argument, so it never shows up in the process list.
auth_config() { [ -z "$TRACKFLOW_API_KEY" ] || printf 'header = "X-Api-Key: %s"\n' "$TRACKFLOW_API_KEY"; }

# call <scenario> <label> <method> <path> [json body]: records "scenario|label|status", prints the body to stdout.
call() {
  local scenario=$1 label=$2 method=$3 path=$4 body=${5:-} out code
  out=$(mktemp -p "$WORK")
  code=$(curl -sS --max-time 60 -o "$out" -w '%{http_code}' -X "$method" "$API$path" \
    -K <(auth_config) -H 'Content-Type: application/json' ${body:+-d "$body"} 2>/dev/null) || code=000
  echo "$scenario|$label|$code" >>"$WORK/results.txt"
  cat "$out"
  rm -f "$out"
}

new_customer() { # <scenario> <i> -> customer id
  local gln
  gln=$(curl -fsS --max-time 30 "$API/api/customers/generate-gln" | jq -r .gln)
  call "$1" setup-customer POST /api/customers \
    "{\"companyName\":\"race-check-$RUN-$1-$2\",\"gln\":\"$gln\"}" | jq -r .id
}

new_gtin() { # <scenario offset> <i>
  local body
  body=$(printf '0869%09d' $((GTIN_BASE + $1 * 100000000 + $2)))
  echo "$body$(check_digit "$body")"
}

new_product() { # <scenario> <offset> <i> <customer id> -> product id
  call "$1" setup-product POST /api/products \
    "{\"customerId\":\"$4\",\"gtin\":\"$(new_gtin "$2" "$3")\",\"name\":\"race-check\"}" | jq -r .id
}

new_work_order_body() { # <product id> <quantity> [serial start]
  echo "{\"productId\":\"$1\",\"quantity\":$2,\"lotNumber\":\"RACE\",\"expiryDate\":\"2028-06-30\",\"serialStart\":${3:-1},\"boxCapacity\":2,\"palletCapacity\":2}"
}

race_customer() {
  local i=$1 cid
  cid=$(new_customer customer "$i")
  call customer delete-customer DELETE "/api/customers/$cid" >/dev/null &
  call customer create-product POST /api/products \
    "{\"customerId\":\"$cid\",\"gtin\":\"$(new_gtin 1 "$i")\",\"name\":\"race-check\"}" >/dev/null &
  wait
}

race_product() {
  local i=$1 cid pid
  cid=$(new_customer product "$i")
  pid=$(new_product product 2 "$i" "$cid")
  call product delete-product DELETE "/api/products/$pid" >/dev/null &
  call product create-workorder POST /api/workorders "$(new_work_order_body "$pid" 1)" >/dev/null &
  wait
}

race_workorder() {
  local i=$1 cid pid wid attempt verified
  cid=$(new_customer workorder "$i")
  pid=$(new_product workorder 3 "$i" "$cid")
  wid=$(call workorder setup-workorder POST /api/workorders "$(new_work_order_body "$pid" 3)" | jq -r .id)
  # Print and verify until at least one serial is Verified (the simulated devices fail a few percent of the time)
  for attempt in 1 2 3 4 5; do
    verified=$(call workorder setup-status GET "/api/serialization/$wid/status" | jq -r '.verified // 0')
    [ "${verified:-0}" -ge 1 ] && break
    call workorder setup-print POST "/api/serialization/$wid/print" >/dev/null
    call workorder setup-verify POST "/api/serialization/$wid/verify" >/dev/null
  done
  call workorder delete-workorder DELETE "/api/workorders/$wid" >/dev/null &
  call workorder aggregate POST "/api/workorders/$wid/aggregate" >/dev/null &
  wait
}
race_gtinchange() {
  local i=$1 cid pid
  cid=$(new_customer gtinchange "$i")
  pid=$(new_product gtinchange 4 "$i" "$cid")
  call gtinchange change-gtin PUT "/api/products/$pid" \
    "{\"customerId\":\"$cid\",\"gtin\":\"$(new_gtin 5 "$i")\",\"name\":\"race-check\"}" >/dev/null &
  call gtinchange create-workorder POST /api/workorders "$(new_work_order_body "$pid" 1)" >/dev/null &
  wait
}

race_duplicate() {
  local i=$1 gln gtin cid1 cid2
  # Same GLN, two creates at once
  gln=$(curl -fsS --max-time 30 "$API/api/customers/generate-gln" | jq -r .gln)
  call duplicate create-customer-gln POST /api/customers \
    "{\"companyName\":\"race-check-$RUN-duplicate-gln-$i-a\",\"gln\":\"$gln\"}" >/dev/null &
  call duplicate create-customer-gln POST /api/customers \
    "{\"companyName\":\"race-check-$RUN-duplicate-gln-$i-b\",\"gln\":\"$gln\"}" >/dev/null &
  wait
  # Same GTIN under two customers (two different customer locks), two creates at once
  cid1=$(new_customer duplicate "gtin-$i-a")
  cid2=$(new_customer duplicate "gtin-$i-b")
  gtin=$(new_gtin 0 "$i")
  call duplicate create-product-gtin POST /api/products \
    "{\"customerId\":\"$cid1\",\"gtin\":\"$gtin\",\"name\":\"race-check\"}" >/dev/null &
  call duplicate create-product-gtin POST /api/products \
    "{\"customerId\":\"$cid2\",\"gtin\":\"$gtin\",\"name\":\"race-check\"}" >/dev/null &
  wait
}

race_sscc() {
  local i=$1 cid pid k wid attempt verified
  local -a wids=()
  cid=$(new_customer sscc "$i")
  pid=$(new_product sscc 0 $((N + i)) "$cid")
  for k in 1 2 3 4; do
    wid=$(call sscc setup-workorder POST /api/workorders "$(new_work_order_body "$pid" 3 $((k * 100 - 99)))" | jq -r .id)
    for attempt in 1 2 3 4 5; do
      verified=$(call sscc setup-status GET "/api/serialization/$wid/status" | jq -r '.verified // 0')
      [ "${verified:-0}" -ge 1 ] && break
      call sscc setup-print POST "/api/serialization/$wid/print" >/dev/null
      call sscc setup-verify POST "/api/serialization/$wid/verify" >/dev/null
    done
    # The camera simulation rejects units at random; a work order whose units were all rejected has nothing to
    # aggregate (the API answers 409 by design), so it does not take part in the race
    if [ "${verified:-0}" -lt 1 ]; then
      verified=$(call sscc setup-status GET "/api/serialization/$wid/status" | jq -r '.verified // 0')
    fi
    if [ "${verified:-0}" -ge 1 ]; then
      wids+=("$wid")
    else
      echo "sscc|skipped-no-verified-units|-" >>"$WORK/results.txt"
    fi
  done
  # All work orders belong to one company prefix: their aggregations compete for the same SSCC references
  for wid in "${wids[@]}"; do
    call sscc aggregate POST "/api/workorders/$wid/aggregate" >/dev/null &
  done
  wait
}
export -f check_digit auth_config call new_customer new_gtin new_product new_work_order_body race_customer race_product race_workorder race_gtinchange race_duplicate race_sscc

echo "race-check run $RUN: $N iterations x [$SCENARIOS], parallelism $PAR, API $API"
if ! curl -fsS -o /dev/null --max-time 10 "$API/health/ready"; then
  echo "API is not ready at $API (docker compose up -d --build)" >&2
  exit 2
fi

STARTED=$(date -u +%Y-%m-%dT%H:%M:%SZ)
SECONDS=0
for scenario in $SCENARIOS; do
  seq 1 "$N" | xargs -P "$PAR" -I{} bash -c "race_$scenario {}"
done
elapsed=$SECONDS

echo
echo "== Status codes (scenario | operation | status: count) =="
sort "$WORK/results.txt" | uniq -c | awk -F'[ |]+' '{printf "%-10s %-18s %-4s %6d\n", $3, $4, $5, $2}'
errors=$(grep -Ec '\|(5[0-9][0-9]|000)$' "$WORK/results.txt")
setup_failures=$(grep -E '\|setup-[a-z]+\|' "$WORK/results.txt" | grep -Evc '\|(200|201)$' || true)

# Outcome expectations of the duplicate and sscc scenarios (a 5xx is counted above; here the answer must also be the right one)
unexpected=0
for scenario in $SCENARIOS; do
  case $scenario in
    duplicate)
      for label in create-customer-gln create-product-gtin; do
        won=$(grep -Fc "duplicate|$label|201" "$WORK/results.txt")
        rejected=$(grep -Fc "duplicate|$label|409" "$WORK/results.txt")
        if [ "$won" -ne "$N" ] || [ "$rejected" -ne "$N" ]; then
          echo "duplicate $label: expected $N x 201 and $N x 409, got $won x 201 and $rejected x 409" >&2
          unexpected=$((unexpected + 1))
        fi
      done ;;
    sscc)
      ok=$(grep -Fc "sscc|aggregate|200" "$WORK/results.txt")
      fired=$(grep -Fc "sscc|aggregate|" "$WORK/results.txt")
      if [ "$fired" -eq 0 ] || [ "$ok" -ne "$fired" ]; then
        echo "sscc aggregate: expected $fired x 200, got $ok" >&2
        unexpected=$((unexpected + 1))
      fi ;;
  esac
done

QUERY="SET NOCOUNT ON;
SELECT 'product under deleted customer', COUNT(*) FROM Products p JOIN Customers c ON c.Id = p.CustomerId
  WHERE p.IsDeleted = 0 AND c.IsDeleted = 1 AND c.CompanyName LIKE 'race-check-$RUN-%'
UNION ALL
SELECT 'work order under deleted product', COUNT(*) FROM WorkOrders w JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId
  WHERE w.IsDeleted = 0 AND p.IsDeleted = 1 AND c.CompanyName LIKE 'race-check-$RUN-%'
UNION ALL
SELECT 'packing unit under deleted work order', COUNT(*) FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId
  WHERE u.IsDeleted = 0 AND w.IsDeleted = 1 AND c.CompanyName LIKE 'race-check-$RUN-%'
UNION ALL
SELECT 'serial number under deleted work order', COUNT(*) FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId
  WHERE s.IsDeleted = 0 AND w.IsDeleted = 1 AND c.CompanyName LIKE 'race-check-$RUN-%'
UNION ALL
SELECT 'serial barcode GTIN differs from product', COUNT(*) FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId
  WHERE SUBSTRING(s.GS1Barcode, 5, 14) <> p.GTIN AND c.CompanyName LIKE 'race-check-$RUN-%'
UNION ALL
SELECT 'duplicate live GLN', COUNT(*) FROM (SELECT GLN FROM Customers
  WHERE IsDeleted = 0 AND CompanyName LIKE 'race-check-$RUN-duplicate-gln-%' GROUP BY GLN HAVING COUNT(*) > 1) d
UNION ALL
SELECT 'duplicate live GTIN', COUNT(*) FROM (SELECT p.GTIN FROM Products p JOIN Customers c ON c.Id = p.CustomerId
  WHERE p.IsDeleted = 0 AND c.CompanyName LIKE 'race-check-$RUN-duplicate-gtin-%' GROUP BY p.GTIN HAVING COUNT(*) > 1) d
UNION ALL
SELECT 'duplicate SSCC', COUNT(*) FROM (SELECT u.SSCC FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId
  WHERE c.CompanyName LIKE 'race-check-$RUN-sscc-%' GROUP BY u.SSCC HAVING COUNT(*) > 1) d
UNION ALL
SELECT 'packing unit without valid 18-digit SSCC', COUNT(*) FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId
  WHERE (LEN(u.SSCC) <> 18 OR u.SSCC LIKE '%[^0-9]%') AND c.CompanyName LIKE 'race-check-$RUN-sscc-%'"
if [ "$DB" = sqlite ]; then
  # The same checks as above in SQLite SQL: LEN -> length, SUBSTRING -> substr, LIKE '%[^0-9]%' -> GLOB '*[^0-9]*'
  # (the uid is the "app" user of the aspnet image, so a database file that does not exist yet is never created by root)
  orphan_rows=$(docker run --rm -i --user "${SQLITE_UID:-1654}" -v "$SQLITE_VOLUME":/data \
    'python:3.12-slim@sha256:d348349087e79cfc52b4a3eda389c62ff9cee8f71f01cafb9e0f4e3e7eb70c14' \
    python -I - "$RUN" <<'PY'
import sqlite3, sys
run = sys.argv[1]
con = sqlite3.connect("file:/data/trackflow.db?mode=ro", uri=True, timeout=60)
chain = "JOIN Products p ON p.Id = w.ProductId JOIN Customers c ON c.Id = p.CustomerId"
mine = "c.CompanyName LIKE 'race-check-%s-%%'" % run
checks = [
    ("product under deleted customer",
     "SELECT COUNT(*) FROM Products p JOIN Customers c ON c.Id = p.CustomerId WHERE p.IsDeleted = 0 AND c.IsDeleted = 1 AND " + mine),
    ("work order under deleted product",
     "SELECT COUNT(*) FROM WorkOrders w " + chain + " WHERE w.IsDeleted = 0 AND p.IsDeleted = 1 AND " + mine),
    ("packing unit under deleted work order",
     "SELECT COUNT(*) FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId " + chain + " WHERE u.IsDeleted = 0 AND w.IsDeleted = 1 AND " + mine),
    ("serial number under deleted work order",
     "SELECT COUNT(*) FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId " + chain + " WHERE s.IsDeleted = 0 AND w.IsDeleted = 1 AND " + mine),
    ("serial barcode GTIN differs from product",
     "SELECT COUNT(*) FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId " + chain + " WHERE substr(s.GS1Barcode, 5, 14) <> p.GTIN AND " + mine),
    ("duplicate live GLN",
     "SELECT COUNT(*) FROM (SELECT GLN FROM Customers WHERE IsDeleted = 0 AND CompanyName LIKE 'race-check-%s-duplicate-gln-%%' GROUP BY GLN HAVING COUNT(*) > 1)" % run),
    ("duplicate live GTIN",
     "SELECT COUNT(*) FROM (SELECT p.GTIN FROM Products p JOIN Customers c ON c.Id = p.CustomerId WHERE p.IsDeleted = 0 AND c.CompanyName LIKE 'race-check-%s-duplicate-gtin-%%' GROUP BY p.GTIN HAVING COUNT(*) > 1)" % run),
    ("duplicate SSCC",
     "SELECT COUNT(*) FROM (SELECT u.SSCC FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId " + chain + " WHERE c.CompanyName LIKE 'race-check-%s-sscc-%%' GROUP BY u.SSCC HAVING COUNT(*) > 1)" % run),
    ("packing unit without valid 18-digit SSCC",
     "SELECT COUNT(*) FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId " + chain + " WHERE (length(u.SSCC) <> 18 OR u.SSCC GLOB '*[^0-9]*') AND c.CompanyName LIKE 'race-check-%s-sscc-%%'" % run),
]
for label, sql in checks:
    print("%s|%d" % (label, con.execute(sql).fetchone()[0]))
PY
  ) || { echo "orphan query failed" >&2; exit 2; }
else
  orphan_rows=$(docker compose exec -T -e Q="$QUERY" sqlserver bash -c \
    '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -d TrackflowDb -h -1 -W -s "|" -Q "$Q"') \
    || { echo "orphan query failed" >&2; exit 2; }
fi

echo
echo "== Integrity violations (orphans: live child whose parent is soft-deleted; barcode GTIN mismatches; duplicate GLN / GTIN / SSCC) =="
violations=0
while IFS='|' read -r label count; do
  [ -z "${count:-}" ] && continue
  printf '%-42s %s\n' "$label" "$count"
  violations=$((violations + count))
done <<<"$orphan_rows"

locked=0
if [ -n "$LOG_CONTAINER" ]; then
  locked=$(docker logs --since "$STARTED" "$LOG_CONTAINER" 2>&1 | grep -c 'database is locked' || true)
  echo "'database is locked' lines in the log of $LOG_CONTAINER during the run: $locked"
fi

echo
echo "elapsed ${elapsed}s, integrity violations $violations, 5xx/failed responses $errors, setup failures $setup_failures, unexpected outcomes $unexpected"
if [ "$violations" -gt 0 ] || [ "$errors" -gt 0 ] || [ "$setup_failures" -gt 0 ] || [ "$unexpected" -gt 0 ]; then
  echo "FAIL" >&2
  exit 1
fi
echo "OK"
