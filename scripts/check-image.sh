#!/usr/bin/env bash
# Runs a built image with the options from compose.yaml and checks that it works. Usage: check-image.sh <image>
# Everything it creates is named after its process ID and removed at the end.
set -euo pipefail
export MSYS_NO_PATHCONV=1 # For Git Bash on Windows.

image="$1"
fixtures="$(cd "$(dirname "$0")/../tests/Fenrarr.Tests/Fixtures" && { pwd -W 2>/dev/null || pwd; })"
name="fenrarr-check-$$"
helper_image=mcr.microsoft.com/dotnet/sdk:10.0
watch=/data/watch
out=/data/out

cleanup() {
  docker rm --force "$name" "$name-helper" > /dev/null 2>&1 || true
  docker volume rm "$name-config" "$name-data" > /dev/null 2>&1 || true
}
trap cleanup EXIT

fail() {
  echo "FAILED: $1" >&2
  docker logs "$name" 2>&1 | tail -40 >&2
  exit 1
}
in_helper() { docker exec --user "${as:-99:100}" "$name-helper" sh -c "$1"; }
wait_for() { # <what> <command>
  for _ in $(seq 1 120); do
    if eval "$2" > /dev/null 2>&1; then echo "ok: $1"; return; fi
    sleep 0.5
  done
  fail "$1"
}
expect() { # <what> <expected> <actual>
  [[ "$2" == "$3" ]] || fail "$1: expected '$2' but got '$3'"
  echo "ok: $1"
}

# The image has no shell, so a second container prepares and inspects the volumes.
docker run --detach --name "$name-helper" --volume "$name-config:/config" --volume "$name-data:/data" \
  --volume "$fixtures:/fixtures:ro" --entrypoint sleep "$helper_image" infinity > /dev/null
as=0 in_helper "mkdir -p $watch $out && chown -R 99:100 /config /data"

docker run --detach --name "$name" --user 99:100 --read-only --tmpfs /tmp --memory 4g \
  --cap-drop ALL --security-opt no-new-privileges \
  --volume "$name-config:/config" --volume "$name-data:/data" \
  --env FENRARR_ADMIN_PASSWORD= --env FENRARR_RESET_PASSWORD= --env UMASK= --env TZ=Europe/Berlin \
  --env Fenrarr__Settings__StabilityPeriod=00:00:02 --env Fenrarr__Settings__FreeSpaceReserveBytes=0 \
  --env Fenrarr__Folders__0__Path=$watch --env Fenrarr__Folders__0__PostAction=Delete \
  --env Fenrarr__Folders__0__OutputLocation=ChosenDirectory --env Fenrarr__Folders__0__OutputDirectory=$out \
  --env Fenrarr__Folders__0__Passwords__0=test \
  "$image" > /dev/null

wait_for "becomes healthy" '[[ "$(docker inspect --format "{{.State.Health.Status}}" "$name")" == healthy ]]'
wait_for "prints a setup code" 'docker logs "$name" 2>&1 | grep -q "setup code: "'
wait_for "takes the baseline" 'docker logs "$name" 2>&1 | grep -q "Application started"'
sleep 2
expect "runs as 99:100" "99:100" "$(docker inspect --format '{{.Config.User}}' "$name")"
expect "keys are private" "700 99:100" "$(in_helper 'stat -c "%a %u:%g" /config/keys')"
expect "setup code is not in the log files" "" "$(in_helper 'grep -h "setup code" /config/logs/* || true')"

# First setup as a browser would do it, then every script and style that the page asks for.
code="$(docker logs "$name" 2>&1 | sed -n 's/.*setup code: //p' | tr -d '[:space:]')"
web="$(docker run --rm --interactive --network "container:$name" --env "CODE=$code" --entrypoint bash "$helper_image" -s << 'WEB'
set -euo pipefail
site=http://127.0.0.1:8080
cd "$(mktemp -d)"
get() { curl --silent --show-error --fail --cookie jar --cookie-jar jar "$@"; }
get "$site/setup" > setup.html
fields=()
while read -r name value; do fields+=(--data-urlencode "$name=$value"); done \
  < <(sed -n 's/.*<input type="hidden" name="\([^"]*\)" value="\([^"]*\)".*/\1 \2/p' <(sed 's/<input/\n<input/g' setup.html))
get "${fields[@]}" --data-urlencode "Code=$CODE" --data-urlencode "Password=image-check-1" --data-urlencode "Repeat=image-check-1" "$site/setup" > /dev/null
get "$site/" > page.html
assets="$(grep -oE '(src|href)="[^"]+\.(js|css|svg)"' page.html | cut -d'"' -f2)"
grep -q blazor.web <<< "$assets"
for asset in $assets; do get --output /dev/null "$site/${asset#/}"; done
get --request POST --header "Origin: $site" "$site/_blazor/negotiate?negotiateVersion=1" | grep -q WebSockets
echo works
WEB
)" || true
expect "setup, login, page scripts and live connection" "works" "$web"

in_helper "cp /fixtures/Rar/Rar5.multi.part0* /fixtures/Zip/aes.zip /fixtures/Rar/symlink.rar $watch/"
wait_for "extracts a multi-volume rar" "in_helper 'test -f $out/Rar5.multi/exe/test.exe'"
wait_for "extracts an encrypted zip" "in_helper 'test -f $out/aes/small.txt'"
wait_for "deletes verified archives only" "in_helper '[ \"\$(ls -A $watch)\" = symlink.rar ]'"
wait_for "rejects links" 'docker logs "$name" 2>&1 | grep -q UnsafeEntry'
expect "nothing else in the output" "Rar5.multi aes" "$(in_helper "ls -A $out | tr '\n' ' ' | sed 's/ \$//'")"
expect "file permissions follow the umask" "664 99:100" "$(in_helper "stat -c '%a %u:%g' $out/aes/small.txt")"
expect "folder permissions follow the umask" "775 99:100" "$(in_helper "stat -c '%a %u:%g' $out/aes")"

docker stop "$name" > /dev/null
expect "stops cleanly" "0" "$(docker inspect --format '{{.State.ExitCode}}' "$name")"
echo "The image works."
