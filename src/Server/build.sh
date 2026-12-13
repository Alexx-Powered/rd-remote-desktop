#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p ../../bin
output=$(mktemp ../../bin/.rd-server.XXXXXX)
trap 'rm -f -- "$output"' EXIT
cc -Wall -Wextra -Werror -Wl,-z,relro,-z,now -O2 -s launcher.c -o "$output"
python3 -I -B - "$output" <<'PY'
import json,re,sys,zipfile
from pathlib import Path
schema=json.loads(Path('baseline.json').read_text())
local=Path('baseline.local.json')
if local.exists():
    cfg=json.loads(local.read_text())
    if (not isinstance(cfg,dict) or cfg.keys()!=schema.keys()
        or any(not isinstance(v,str) or not re.fullmatch('[0-9a-f]{64}',v) for v in cfg.values())):
        raise SystemExit('Invalid baseline.local.json: expected one SHA-256 per required path')
else:
    cfg=schema
with zipfile.ZipFile(sys.argv[1],'a',compression=zipfile.ZIP_DEFLATED) as z:
    for n in ('__main__.py','baseline.json','relay.py','access.py','adaptive_v1.py','capture.py','cold.py','prepare_seat.py','legacy_gate.py','shared.py','shared_client.py'):
        z.writestr(n,json.dumps(cfg).encode() if n=='baseline.json' else Path(n).read_bytes())
PY
chmod 755 "$output"
"$output" self-test
mv -f -- "$output" ../../bin/rd-server
trap - EXIT
file ../../bin/rd-server
sha256sum ../../bin/rd-server
