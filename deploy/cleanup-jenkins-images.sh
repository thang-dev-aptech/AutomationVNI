#!/usr/bin/env sh
set -eu

for repository in vni-automation vni-automation-crm; do
    tags=$(docker image ls --filter label=io.automationvni.preview=jenkins --format '{{.Tag}}' "$repository")
    old_tags=$(printf '%s\n' "$tags" | awk '/^build-[0-9]+-[0-9a-f]+$/' |
        sort -t - -k 2,2nr | awk -v keep="$KEEP_IMAGE_BUILDS" 'NR > keep')
    for tag in $old_tags; do
        ref="$repository:$tag"
        image_id=$(docker image inspect --format '{{.Id}}' "$ref")
        containers=$(docker ps -aq --filter "ancestor=$image_id")
        if [ -z "$containers" ]; then
            docker image rm "$ref"
        fi
    done
done
