#!/usr/bin/env bash
# Walks through the whole flow against a running API:
# customer -> product -> work order -> print -> verify -> aggregate -> DataMatrix -> ZPL label -> EPCIS export.
# Requires curl 7.76 or newer and jq. Usage: scripts/demo.sh [api-base-url]
# If the API is protected, export TRACKFLOW_API_KEY first; it is sent as the X-Api-Key header.
set -euo pipefail

API="${1:-http://localhost:5101}"

# The key is handed to curl through a config stream (-K), not as an argument, so it never shows up in the process list
auth() { [ -z "${TRACKFLOW_API_KEY:-}" ] || printf 'header = "X-Api-Key: %s"\n' "$TRACKFLOW_API_KEY"; }

# A failed call stops the script and prints the problem details the API answered (to stderr, because the callers
# capture stdout)
request() {
  local body
  if ! body=$(curl --fail-with-body -sS "$@"); then
    [ -z "$body" ] || printf '%s\n' "$body" >&2
    return 1
  fi
  printf '%s' "$body"
}
post() { request -K <(auth) -X POST "$API$1" -H 'Content-Type: application/json' ${2:+-d "$2"}; }
get()  { request "$API$1"; }
step() { printf '\n\033[1;36m==> %s\033[0m\n' "$1"; }

# GS1 mod-10 check digit: weights 3,1,3,... starting from the rightmost digit.
check_digit() {
  local digits=$1 sum=0 weight=3 i
  for ((i = ${#digits} - 1; i >= 0; i--)); do
    sum=$((sum + ${digits:i:1} * weight))
    weight=$((4 - weight))
  done
  echo $(((10 - sum % 10) % 10))
}

# The API applies database migrations on startup; wait until it reports ready.
printf 'Waiting for the API at %s ' "$API"
for attempt in $(seq 1 60); do
  if curl -fsS -o /dev/null "$API/health/ready" 2>/dev/null; then ready=1; break; fi
  printf '.'; sleep 2
done
echo
[ "${ready:-}" = 1 ] || { echo "API did not become ready. Check: docker compose logs api" >&2; exit 1; }

step "Customer"
gln=$(get /api/customers/generate-gln | jq -r .gln)
customer=$(post /api/customers "{\"companyName\":\"Acme Pharma\",\"gln\":\"$gln\"}")
customer_id=$(jq -r .id <<<"$customer")
echo "Acme Pharma, GLN $gln"

step "Product"
body=$(printf '0869%09d' $(((RANDOM * 32768 + RANDOM) % 1000000000)))
gtin="$body$(check_digit "$body")"
product_id=$(post /api/products "{\"customerId\":\"$customer_id\",\"gtin\":\"$gtin\",\"name\":\"Demo Tablets 20mg\"}" | jq -r .id)
echo "Demo Tablets 20mg, GTIN $gtin"

step "Work order: 25 units, 10 per box, 2 boxes per pallet"
work_order_id=$(post /api/workorders "{\"productId\":\"$product_id\",\"quantity\":25,\"lotNumber\":\"LOT2026A\",\"expiryDate\":\"2028-06-30\",\"serialStart\":1,\"boxCapacity\":10,\"palletCapacity\":2}" | jq -r .id)
detail=$(get "/api/workorders/$work_order_id/detail")
jq -r '.serialNumbers[:3][] | .gs1Barcode' <<<"$detail"
echo "... $(jq '.serialNumbers | length' <<<"$detail") serial numbers generated"

step "Print (simulated printer)"
post "/api/plc/$work_order_id/start" >/dev/null
post "/api/serialization/$work_order_id/print" | jq -r '"\(.printed) printed, \(.failed) failed"'

step "Verify (simulated camera)"
post "/api/serialization/$work_order_id/verify" | jq -r '"\(.verified) verified, \(.rejected) rejected"'

step "Aggregate verified units into boxes and pallets"
post "/api/workorders/$work_order_id/aggregate" | jq -r '"\(.totalSerials) units -> \(.totalBoxes) boxes -> \(.totalPallets) pallets"'
detail=$(get "/api/workorders/$work_order_id/detail")
jq -r '.packingUnits | sort_by(.sscc)[] | "Pallet SSCC \(.sscc)", (.children | sort_by(.sscc)[] | "  Box SSCC \(.sscc)  (\(.itemCount) units)")' <<<"$detail"

step "GS1 DataMatrix for the first unit"
serial_id=$(jq -r '.serialNumbers[0].id' <<<"$detail")
curl -fsS "$API/api/serialization/$serial_id/datamatrix" -o datamatrix.svg
echo "saved to datamatrix.svg"

step "ZPL logistic label (GS1-128 SSCC) for the first pallet"
pallet_id=$(jq -r '.packingUnits[0].id' <<<"$detail")
curl -fsS "$API/api/packing-units/$pallet_id/label.zpl" -o pallet-label.zpl
echo "saved to pallet-label.zpl"

step "EPCIS 2.0 export (derived from the recorded state; validate with scripts/epcis-validate.sh)"
epcis=$(get "/api/workorders/$work_order_id/epcis")
jq -r '"\(.epcisBody.eventList | length) events: \(.epcisBody.eventList | map(.bizStep) | group_by(.) | map("\(length) \(.[0])") | join(", "))"' <<<"$epcis"
