#!/usr/bin/env bash
# Validates the EPCIS 2.0 export of a work order against the official EPCIS 2.0 JSON schema.
#
# Fetches GET /api/workorders/{id}/epcis from a running API and checks it with the JSON schema that GS1 publishes at
# https://ref.gs1.org/standards/epcis/epcis-json-schema.json. The schema is downloaded at run time inside a throwaway,
# pinned container (python:3.12-slim + jsonschema 4.23.0) and is never stored in the repository. The schema declares
# JSON Schema draft-07, which that jsonschema version supports; the "format" keywords (uri, date-time) are checked too.
# Exits non-zero when the document violates the schema (the violations are printed) or cannot be fetched.
#
# What this proves and what it does not: the document is valid against the JSON schema only. It is not checked against
# the SHACL shapes or the CBV rules (for example which bizStep / disposition combinations are meaningful), and it says
# nothing about certification.
#
# Requires: curl, jq, docker (internet access for the container: pypi.org and ref.gs1.org).
# The export is an anonymous GET, so no API key is needed or sent.
#
# Usage: scripts/epcis-validate.sh [api-base-url] [work-order-id]
#        scripts/epcis-validate.sh --file path/to/document.json     validate a local file instead of fetching
#   defaults: http://localhost:5101 and the most recent work order
set -euo pipefail

IMAGE='python:3.12-slim@sha256:d348349087e79cfc52b4a3eda389c62ff9cee8f71f01cafb9e0f4e3e7eb70c14'
SCHEMA_URL='https://ref.gs1.org/standards/epcis/epcis-json-schema.json'

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

if [ "${1:-}" = "--file" ]; then
  [ -f "${2:-}" ] || { echo "usage: $0 --file path/to/document.json" >&2; exit 2; }
  cp "$2" "$work/doc.json"
else
  API="${1:-http://localhost:5101}"
  id="${2:-}"
  if [ -z "$id" ]; then
    id=$(curl -fsS "$API/api/workorders" | jq -r '.[0].id // empty')
    [ -n "$id" ] || { echo "No work order found at $API" >&2; exit 1; }
  fi
  echo "Fetching $API/api/workorders/$id/epcis"
  curl -fsS "$API/api/workorders/$id/epcis" -o "$work/doc.json"
fi

jq -e . "$work/doc.json" >/dev/null || { echo "The response is not JSON" >&2; exit 1; }
echo "Events in the document: $(jq '.epcisBody.eventList | length' "$work/doc.json" 2>/dev/null || echo '?')"
echo "Schema: $SCHEMA_URL (downloaded now, not stored)"

cat >"$work/validate.py" <<'PY'
import json, sys, urllib.request
sys.path.insert(0, "/tmp/pkgs")  # python -I ignores PYTHONPATH
from jsonschema import Draft7Validator, FormatChecker
from jsonschema.exceptions import best_match

with urllib.request.urlopen(sys.argv[1], timeout=60) as r:
    schema = json.load(r)
declared = schema.get("$schema", "")
if "draft-07" not in declared:
    sys.exit(f"Unexpected schema draft {declared!r}: this script validates draft-07 only")
Draft7Validator.check_schema(schema)
with open("/work/doc.json") as f:
    doc = json.load(f)

validator = Draft7Validator(schema, format_checker=FormatChecker())
errors = sorted(validator.iter_errors(doc), key=lambda e: [str(p) for p in e.absolute_path])
if not errors:
    print("VALID: the document conforms to the EPCIS 2.0 JSON schema (%s)" % declared)
    sys.exit(0)
print("INVALID: %d violation(s) against the EPCIS 2.0 JSON schema" % len(errors))
for e in errors[:50]:
    leaf = best_match(e.context) if e.context else e
    where = "/" + "/".join(str(p) for p in e.absolute_path)
    print("  at %s: %s" % (where, leaf.message[:300]))
sys.exit(1)
PY

# Throwaway container: unprivileged user, packages installed into a temp dir, the document mounted read-only
docker run --rm -i --user "$(id -u):$(id -g)" -e HOME=/tmp \
  -v "$work:/work:ro" "$IMAGE" sh -c \
  "pip install --quiet --disable-pip-version-check --no-cache-dir --target /tmp/pkgs 'jsonschema==4.23.0' rfc3987 rfc3339-validator >/dev/null && python -I /work/validate.py '$SCHEMA_URL'"
