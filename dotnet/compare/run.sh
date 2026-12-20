#!/bin/sh
# Starts the Bun image (A) and the .NET one (B) side by side on copies of one
# database seeded with these pictures, lets both group them, and compares their
# answers (compare.ts) and what grouping wrote (dump.ts) with Bun in a container.
#
#   B_IMAGE=lgtm-dotnet dotnet/compare/run.sh <dir of WebPs>
#
# Then the same writes to both (writes.ts), with the first picture as the upload.
#
# DOCKER picks the docker-compatible CLI (wslc here). COMPARE_DIR and the
# pictures' dir are paths the CLI can mount (D:/... for wslc on Windows).
set -eu
D=${DOCKER:-docker}
A_IMAGE=${A_IMAGE:-ghcr.io/danything/lgtm:70a7cc316e843d3fb0b515c29acb1595f9da1581}
: "${B_IMAGE:?set B_IMAGE}"
pics=${1:?a directory of WebPs}
dir=${COMPARE_DIR:-$(cd "$(dirname "$0")" && pwd)}
BUN="oven/bun:1.5.0-slim"
# What the servers and the checks may use; both servers get the same settings.
mem="--memory 1g"
env="-e HASH=compare -e GITHUB_CLIENT_ID=compare -e GITHUB_CLIENT_SECRET=compare -e ADMIN_GH_LOGINS=two"
id=$$
net="lgtm-compare-$id"
cleanup() {
  for n in a b; do $D rm -f "lgtm-compare-$n-$id" >/dev/null 2>&1 || true; done
  for v in seed a-d a-i b-d b-i; do $D volume rm "lgtm-compare-$v-$id" >/dev/null 2>&1 || true; done
  $D network rm "$net" >/dev/null 2>&1 || true
}
trap cleanup EXIT
$D network create --subnet 10.231.158.0/24 "$net" >/dev/null
for v in seed a-d a-i b-d b-i; do $D volume create "lgtm-compare-$v-$id" >/dev/null; done
$D run --rm $mem -v "lgtm-compare-seed-$id:/s" -v "$pics:/p:ro" -v "$dir:/c:ro" $BUN \
  sh -c 'bun /c/seed.ts /s /p/*.webp'
# Each server gets its own copy, owned by the images' user.
for n in a b; do
  $D run --rm $mem -v "lgtm-compare-seed-$id:/s:ro" -v "lgtm-compare-$n-d-$id:/d" -v "lgtm-compare-$n-i-$id:/i" $BUN \
    sh -c 'cp /s/data/* /d/ && cp /s/images/* /i/ && chown -R 1000:1000 /d /i'
done
$D run -d $mem $env --name "lgtm-compare-a-$id" --network "$net" -v "lgtm-compare-a-d-$id:/usr/src/app/data" -v "lgtm-compare-a-i-$id:/usr/src/app/images" "$A_IMAGE" >/dev/null
$D run -d $mem $env --name "lgtm-compare-b-$id" --network "$net" -v "lgtm-compare-b-d-$id:/usr/src/app/data" -v "lgtm-compare-b-i-$id:/usr/src/app/images" "$B_IMAGE" >/dev/null

status=0
$D run --rm $mem --network "$net" -v "$dir:/c:ro" $BUN bun /c/compare.ts "http://lgtm-compare-a-$id:3000" "http://lgtm-compare-b-$id:3000" || status=$?
$D stop "lgtm-compare-a-$id" "lgtm-compare-b-$id" >/dev/null
for n in a b; do
  $D run --rm $mem -v "lgtm-compare-$n-d-$id:/d:ro" -v "$dir:/c:ro" $BUN sh -c 'cp /d/* /tmp/ && bun /c/dump.ts /tmp/lgtm.db' > "/tmp/lgtm-compare-$n-$id.txt"
done
if diff "/tmp/lgtm-compare-a-$id.txt" "/tmp/lgtm-compare-b-$id.txt" >/dev/null; then
  echo "grouping: the same ($(wc -l < "/tmp/lgtm-compare-a-$id.txt") lines: groups, scenes, copies, embeddings, tags and scores)"
else
  diff "/tmp/lgtm-compare-a-$id.txt" "/tmp/lgtm-compare-b-$id.txt" | head -40
  status=1
fi
rm -f "/tmp/lgtm-compare-a-$id.txt" "/tmp/lgtm-compare-b-$id.txt"
for n in a b; do $D start "lgtm-compare-$n-$id" >/dev/null; done
first=$(ls "$pics" | head -1)
$D run --rm $mem --network "$net" -v "$pics:/p:ro" -v "$dir:/c:ro" $BUN sh -c "sleep 3 && bun /c/writes.ts http://lgtm-compare-a-$id:3000 http://lgtm-compare-b-$id:3000 /p/$first" || status=$?
if [ "$status" -ne 0 ]; then
  echo "--- A" && $D logs "lgtm-compare-a-$id" 2>&1 | tail -20
  echo "--- B" && $D logs "lgtm-compare-b-$id" 2>&1 | tail -20
fi
exit "$status"
