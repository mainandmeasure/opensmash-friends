#!/bin/sh
set -eu

root="D:/Games/PC Recompilations/Friends_Mods_Test/OpenSmash"
fixture="$root/dump/modules/main.reloc.bin"
[ -f "$fixture" ] && exit 0

printf '%s\n' "Missing $fixture" >&2
cat >&2 <<'MSG'
Prepare the OpenSmash test installation with an authorized game dump.
See docs/known-gaps.md for the fixture-only exception and release requirements.
MSG
exit 1
