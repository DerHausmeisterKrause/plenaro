#!/usr/bin/env bash
# Run only against the synthetic authenticated CI stack.
set -euo pipefail
api=$1
cookie=$2
csrf=$3
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
python3 - "$tmp" <<'PY'
import json, sqlite3, sys
from pathlib import Path
p=Path(sys.argv[1])
with sqlite3.connect(p / "TaskTool.db") as db:
    db.executescript("""
        CREATE TABLE schema_version(version INTEGER);
        INSERT INTO schema_version VALUES(32);
        CREATE TABLE tasks(id TEXT,title TEXT,description TEXT,start_local TEXT,status TEXT,
            priority INTEGER,tags TEXT,created_utc TEXT);
        CREATE TABLE work_days(day TEXT,day_type TEXT,is_br INTEGER,is_ho INTEGER);
        INSERT INTO tasks VALUES('a57142e1-84a3-4ee0-bc21-0123456789ab','Raw import smoke','Synthetic',
            '2026-10-30 10:00:00','Planned',2,'import','2026-10-01 09:00:00');
    """)
(p / "settings.json").write_text(json.dumps({
    "ClientInstanceId":"ci-raw-import",
    "ReminderLeadMinutes":7,
    "TicketSystemPassword":"CI_RAW_UNUSED_VALUE"
}), encoding="utf-8")
PY
url="$api/api/v1/classic-import/convert"
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$cookie" \
    -F "database=@$tmp/TaskTool.db" -F "settings=@$tmp/settings.json" "$url")" = 400
curl -fsS -b "$cookie" -H "X-CSRF-TOKEN: $csrf" \
    -F "database=@$tmp/TaskTool.db" -F "settings=@$tmp/settings.json" "$url" > "$tmp/converted.json"
python3 - "$tmp/converted.json" <<'PY'
import json, sys
s=open(sys.argv[1]).read()
assert "CI_RAW_UNUSED_VALUE" not in s
d=json.loads(s)
assert d["sourceId"] == "ci-raw-import"
assert d["settings"]["reminderLeadMinutes"] == 7
assert len(d["tasks"]) == 1 and d["tasks"][0]["title"] == "Raw import smoke"
PY
curl -fsS -b "$cookie" -H "X-CSRF-TOKEN: $csrf" -H 'Content-Type: application/json' \
    --data-binary "@$tmp/converted.json" "$api/api/v1/classic-import/preview" |
    python3 -c 'import json,sys;d=json.load(sys.stdin);assert d["newTasks"]==1 and d["newMetadata"]==1'
echo 'CI checkpoint: direct authenticated Classic upload and preview passed'
