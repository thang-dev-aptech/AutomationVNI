#!/usr/bin/env sh
set -eu

compose() {
    docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file "$SECRETS_FILE" "$@"
}
compose config --quiet
current_app=$(compose ps -q app)
# EF migration chạy khi app khởi động. Chuyển dữ liệu SQLite là bước riêng theo runbook.
if [ -z "$current_app" ] || ! docker exec "$current_app" sh -ec 'printf "%s\n" "${ConnectionStrings__Default:-}" | grep -Eiq "(^|;)[[:space:]]*host[[:space:]]*=[[:space:]]*[^;[:space:]]"'; then
    echo 'Preview chưa chạy PostgreSQL. Hoàn tất cutover SQLite trước khi deploy.' >&2
    exit 1
fi
current_digest=$(docker exec "$current_app" sh -ec 'printf "%s" "$ConnectionStrings__Default" | sha256sum')
if ! compose run --rm --no-deps -T --interactive=false -e "EXPECTED_CONNECTION_DIGEST=$current_digest" \
    --entrypoint sh app -ec 'test -n "${Jwt__SecretKey:-}" && test -n "${ConnectionStrings__Default:-}" && test "$(printf "%s" "$ConnectionStrings__Default" | sha256sum)" = "$EXPECTED_CONNECTION_DIGEST"'; then
    echo 'Secret file phải có JWT key và cấu hình kết nối khớp PostgreSQL đang chạy.' >&2
    exit 1
fi
