#!/usr/bin/env bash
# Race check for the soft-delete referential integrity guarantees.
#
# Since soft delete replaced hard delete, the database foreign keys no longer stop a child from pointing at a
# deleted parent. The services protect that with a lock on the parent row. This script proves it under real
# concurrency: for N iterations it creates demo data, fires a delete of the parent and a create of a child at the
# same moment, and finally asks SQL Server for orphans (a live child whose parent is soft-deleted).
# One more scenario covers the GTIN rule: a product's GTIN cannot change once it has had a work order.
#
# Scenarios (all run per iteration count):
#   customer   DELETE /api/customers/{id}   against   POST /api/products          (customer deleted, product created)
#   product    DELETE /api/products/{id}    against   POST /api/workorders        (product deleted, work order created)
#   workorder  DELETE /api/workorders/{id}  against   POST /api/workorders/{id}/aggregate
#   gtinchange PUT /api/products/{id} (new GTIN)  against   POST /api/workorders  (stored barcodes must match the product GTIN)
#
# Exits 0 only when there are no integrity violations and no 5xx (or failed/timed-out) responses. Prints a status code summary.
# Safe to re-run: it only creates demo rows named "race-check-<run id>-..." and never deletes anything it did not
# create. The rows stay in the database volume (soft deleted or not); orphans are counted for this run only.
#
# Requires: curl, jq, and the compose stack running (docker compose up -d --build) because the orphan query runs
# through `docker compose exec sqlserver` with the container's own $MSSQL_SA_PASSWORD (never printed, never read
# from .env here).
#
# Usage: scripts/race-check.sh [-n iterations] [-p parallelism] [-u api-url] [-s "customer product workorder"]
#   defaults: -n 200 -p 8 -u http://localhost:5101 -s all four scenarios
set -uo pipefail

N=200
PAR=8
API="http://localhost:5101"
SCENARIOS="customer product workorder gtinchange"
while getopts "n:p:u:s:" opt; do
  case $opt in
    n) N=$OPTARG ;;
    p) PAR=$OPTARG ;;
    u) API=$OPTARG ;;
    s) SCENARIOS=$OPTARG ;;
    *) sed -n '2,26p' "$0"; exit 2 ;;
  esac
done

cd "$(dirname "$0")/.."
RUN="$(date +%s)$RANDOM"
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
: >"$WORK/results.txt"
GTIN_BASE=$(((RANDOM * 32768 + RANDOM) % 400000000))
export API WORK RUN GTIN_BASE

# GS1 mod-10 check digit: weights 3,1,3,... starting from the rightmost digit.
check_digit() {
  local digits=$1 sum=0 weight=3 i
  for ((i = ${#digits} - 1; i >= 0; i--)); do
    sum=$((sum + ${digits:i:1} * weight))
    weight=$((4 - weight))
  done
  echo $(((10 - sum % 10) % 10))
}

# call <scenario> <label> <method> <path> [json body]: records "scenario|label|status", prints the body to stdout.
call() {
  local scenario=$1 label=$2 method=$3 path=$4 body=${5:-} out code
  out=$(mktemp -p "$WORK")
  code=$(curl -sS --max-time 60 -o "$out" -w '%{http_code}' -X "$method" "$API$path" \
    -H 'Content-Type: application/json' ${body:+-d "$body"} 2>/dev/null) || code=000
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

new_work_order_body() { # <product id> <quantity>
  echo "{\"productId\":\"$1\",\"quantity\":$2,\"lotNumber\":\"RACE\",\"expiryDate\":\"2028-06-30\",\"serialStart\":1,\"boxCapacity\":2,\"palletCapacity\":2}"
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
export -f check_digit call new_customer new_gtin new_product new_work_order_body race_customer race_product race_workorder race_gtinchange

echo "race-check run $RUN: $N iterations x [$SCENARIOS], parallelism $PAR, API $API"
if ! curl -fsS -o /dev/null --max-time 10 "$API/health/ready"; then
  echo "API is not ready at $API (docker compose up -d --build)" >&2
  exit 2
fi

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
  WHERE SUBSTRING(s.GS1Barcode, 5, 14) <> p.GTIN AND c.CompanyName LIKE 'race-check-$RUN-%'"
orphan_rows=$(docker compose exec -T -e Q="$QUERY" sqlserver bash -c \
  '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -d TrackflowDb -h -1 -W -s "|" -Q "$Q"') \
  || { echo "orphan query failed" >&2; exit 2; }

echo
echo "== Integrity violations (orphans: live child whose parent is soft-deleted; barcode GTIN mismatches) =="
violations=0
while IFS='|' read -r label count; do
  [ -z "${count:-}" ] && continue
  printf '%-42s %s\n' "$label" "$count"
  violations=$((violations + count))
done <<<"$orphan_rows"

echo
echo "elapsed ${elapsed}s, integrity violations $violations, 5xx/failed responses $errors, setup failures $setup_failures"
if [ "$violations" -gt 0 ] || [ "$errors" -gt 0 ] || [ "$setup_failures" -gt 0 ]; then
  echo "FAIL" >&2
  exit 1
fi
echo "OK"
