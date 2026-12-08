#!/bin/bash
# Upload every finished state to R2 as z12 bundles, once. Sources: local held packs, then project-files packs.
# Marker: /home/user/bwsafe/_r2/<st>.json (the uploader's summary). With --free, held local parts are deleted after upload.
. /root/.bw/r2.env
mkdir -p /home/user/bwsafe/_r2
for d in /home/user/bwsafe/*/ /mnt/project-files/national-map/us-v2/*/; do
  st=$(basename $d); [ -f $d/DONE.json ] || continue; [ -f /home/user/bwsafe/_r2/$st.json ] && continue
  ls $d/*.sqlite.gz.part-* >/dev/null 2>&1 || continue
  out=$(BW_TMP=/home/user python3 -I /home/user/bluworld-world/pipeline/bundle_r2.py $d $st 2>&1 | tail -1)
  if echo "$out" | grep -q '"bundles"'; then echo "$out" > /home/user/bwsafe/_r2/$st.json; echo "uploaded $st $out"
    if [ "$1" = "--free" ] && [ "$d" = "/home/user/bwsafe/$st/" ]; then rm -f $d/*.sqlite.gz.part-*; fi
  else echo "FAILED $st $out"; fi
done
