#!/usr/bin/env sh
set -eu
set +x

compose() {
    docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file "$SECRETS_FILE" "$@"
}
probe() {
    compose --profile deploy-probe run --rm --no-deps --pull never -T --interactive=false \
        "$@" --entrypoint dotnet db-probe Backend.Api.dll --probe-postgres
}

compose config --quiet
if [ "${INITIAL_DEPLOY:-false}" = "true" ]; then
    project_containers=$(compose ps -a -q)
    container_names=$(docker ps -a --format '{{.Names}}')
    project_volumes=$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME")
    volume_names=$(docker volume ls -q)

    if [ -n "$project_containers" ] || [ -n "$project_volumes" ] ||
        printf '%s\n' "$container_names" | grep -Eq '^vni-automation(-crm)?$' ||
        printf '%s\n' "$volume_names" | grep -Eq '^(vni-automation_)?vni-(data|storage)$'; then
        echo 'Đã có container hoặc volume AutomationVNI. INITIAL_DEPLOY chỉ dành cho host preview mới.' >&2
        exit 1
    fi

    probe -e EXPECTED_CONNECTION_DIGEST= -e "EXPECTED_EMPTY_DATABASE=${INITIAL_DATABASE_NAME:?Set INITIAL_DATABASE_NAME}"
    exit
fi

current_app=$(compose ps -a -q app)
if [ -z "$current_app" ]; then
    echo 'Không tìm thấy container app. Với host preview mới, dùng INITIAL_DEPLOY và database PostgreSQL riêng, rỗng.' >&2
    exit 1
fi
if [ "$(printf '%s\n' "$current_app" | wc -l)" -ne 1 ]; then
    echo 'Tìm thấy nhiều container app. Cần xác định container hiện tại trước khi deploy.' >&2
    exit 1
fi

# Inspect also works on a stopped container after a failed first startup.
current_setting=$(docker inspect --type container --format '{{range .Config.Env}}{{if eq (index (split . "=") 0) "ConnectionStrings__Default"}}{{println .}}{{end}}{{end}}' "$current_app")
current_connection=${current_setting#ConnectionStrings__Default=}
if ! printf '%s\n' "$current_connection" | grep -Eiq '(^|;)[[:space:]]*host[[:space:]]*=[[:space:]]*[^;[:space:]]'; then
    echo 'Container app chưa có kết nối PostgreSQL. Hoàn tất cutover trước khi deploy.' >&2
    exit 1
fi
current_digest=$(printf '%s' "$current_connection" | sha256sum)
unset current_setting current_connection
probe -e EXPECTED_EMPTY_DATABASE= -e "EXPECTED_CONNECTION_DIGEST=${current_digest%% *}"
