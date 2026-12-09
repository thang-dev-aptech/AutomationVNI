#!/usr/bin/env sh
set -eu
set +x

compose() {
    docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file "$SECRETS_FILE" "$@"
}

# Credentials Binding supplies the password as data, without parsing an env value as shell.
newline='
'
carriage_return=$(printf '\r')
case "${PREVIEW_POSTGRES_PASSWORD:-}" in
    ''|*"$newline"*|*"$carriage_return"*)
        echo 'Jenkins Secret text cần chứa mật khẩu PostgreSQL khác rỗng trên một dòng.' >&2
        exit 1
        ;;
esac
if ! compose config --quiet 2>/dev/null; then
    echo 'Không đọc được cấu hình Compose và Jenkins Secret file.' >&2
    exit 1
fi
VNI_PREVIEW_POSTGRES_PASSWORD=$PREVIEW_POSTGRES_PASSWORD

postgres=$(docker ps -q --filter "label=com.docker.compose.project=$SHARED_PG_PROJECT" \
    --filter label=com.docker.compose.service=postgres --filter "network=$SHARED_DB_NETWORK")
if [ -z "$postgres" ] || [ "$(printf '%s\n' "$postgres" | wc -l)" -ne 1 ]; then
    echo 'Cần đúng một PostgreSQL service của VNI IELTS đang chạy trên network dùng chung.' >&2
    exit 1
fi
postgres_name=$(docker inspect --format '{{.Name}}' "$postgres")
VNI_PREVIEW_POSTGRES_HOST=${postgres_name#/}
postgres_address=$(docker inspect --format "{{with index .NetworkSettings.Networks \"$SHARED_DB_NETWORK\"}}{{if .IPAddress}}{{.IPAddress}}{{else}}{{.GlobalIPv6Address}}{{end}}{{end}}" "$postgres")
if ! printf '%s\n' "$VNI_PREVIEW_POSTGRES_HOST" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]*$' ||
    ! printf '%s\n' "$postgres_address" | grep -Eq '^[0-9A-Fa-f:.]+$'; then
    echo 'Không xác định được hostname hoặc địa chỉ PostgreSQL đã chọn.' >&2
    exit 1
fi

# Quote passwords for Npgsql, including semicolons and double quotes.
quoted_password=$(printf '%s' "$VNI_PREVIEW_POSTGRES_PASSWORD" | sed 's/"/""/g')
VNI_PREVIEW_CONNECTION_STRING="Host=$VNI_PREVIEW_POSTGRES_HOST;Port=5432;Database=vni_automation_preview;Username=vni_automation_preview;Password=\"$quoted_password\""
export VNI_PREVIEW_POSTGRES_HOST VNI_PREVIEW_POSTGRES_PASSWORD VNI_PREVIEW_CONNECTION_STRING
unset quoted_password

# Reuse an existing preview only when it already points to this database.
# The SQLite cutover and recovery from orphaned app volumes are separate.
current_app=$(compose ps -a -q app)
if [ -n "$current_app" ]; then
    if [ "$(printf '%s\n' "$current_app" | wc -l)" -ne 1 ]; then
        echo 'Tìm thấy nhiều container app trong Compose project. Dừng trước khi deploy.' >&2
        exit 1
    fi
    current_setting=$(docker inspect --type container --format '{{range .Config.Env}}{{if eq (index (split . "=") 0) "ConnectionStrings__Default"}}{{println .}}{{end}}{{end}}' "$current_app")
    if [ "$current_setting" != "ConnectionStrings__Default=$VNI_PREVIEW_CONNECTION_STRING" ]; then
        echo 'App hiện tại dùng cấu hình database khác. Cần giữ database cũ hoặc thực hiện cutover riêng.' >&2
        exit 1
    fi
    unset current_setting
else
    project_containers=$(compose ps -a -q)
    container_names=$(docker ps -a --format '{{.Names}}')
    project_volumes=$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME")
    volume_names=$(docker volume ls -q)

    if [ -n "$project_containers" ] || [ -n "$project_volumes" ] ||
        printf '%s\n' "$container_names" | grep -Eq '^vni-automation(-crm)?$' ||
        printf '%s\n' "$volume_names" | grep -Eq '^(vni-automation_)?vni-(data|storage)$'; then
        echo 'Tìm thấy container hoặc volume AutomationVNI cũ. Dừng trước khi cài mới.' >&2
        exit 1
    fi
fi

case "$1" in
    provision)
        admin() {
            docker exec -i "$postgres" sh -ec '
                export PGCONNECT_TIMEOUT=5
                export PGOPTIONS="-c statement_timeout=10000"
                if [ -n "${POSTGRES_PASSWORD_FILE:-}" ]; then
                    PGPASSWORD=$(cat "$POSTGRES_PASSWORD_FILE")
                else
                    PGPASSWORD=${POSTGRES_PASSWORD:-}
                fi
                export PGPASSWORD
                exec psql -X -qAt -v ON_ERROR_STOP=1 -U "${POSTGRES_USER:-postgres}" -d postgres "$@"
            ' sh "$@"
        }
        admin <<'SQL'
DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM pg_roles WHERE rolname = 'vni_automation_preview'
        AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls OR NOT rolcanlogin)
    ) OR EXISTS (
        SELECT 1 FROM pg_auth_members
        WHERE member IN (SELECT oid FROM pg_roles WHERE rolname = 'vni_automation_preview')
    ) THEN
        RAISE EXCEPTION 'Preview role is not a dedicated login role';
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_database
        WHERE datname <> 'vni_automation_preview' AND pg_get_userbyid(datdba) = 'vni_automation_preview'
    ) OR EXISTS (
        SELECT 1 FROM pg_authid AS role
        WHERE role.rolname = 'vni_automation_preview' AND role.rolpassword IS NULL
        AND EXISTS (
            SELECT 1 FROM pg_shdepend
            WHERE refclassid = 'pg_authid'::regclass AND refobjid = role.oid
        )
    ) THEN
        RAISE EXCEPTION 'Preview role owns another database or cannot be initialized safely';
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_database
        WHERE datname = 'vni_automation_preview' AND pg_get_userbyid(datdba) <> 'vni_automation_preview'
    ) THEN
        RAISE EXCEPTION 'Preview database is owned by a different role';
    END IF;
END $$;
SELECT 'CREATE ROLE vni_automation_preview LOGIN'
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'vni_automation_preview')
\gexec
SQL
        password_unset=$(admin -c "SELECT rolpassword IS NULL FROM pg_authid WHERE rolname = 'vni_automation_preview'")
        if [ "$password_unset" = t ]; then
            printf '%s\n%s\n' "$VNI_PREVIEW_POSTGRES_PASSWORD" "$VNI_PREVIEW_POSTGRES_PASSWORD" |
                admin -c '\password vni_automation_preview'
        fi
        admin <<'SQL'
SELECT NOT EXISTS (
    SELECT 1 FROM pg_database WHERE datname = 'vni_automation_preview'
) AS create_preview_db
\gset
\if :create_preview_db
CREATE DATABASE vni_automation_preview OWNER vni_automation_preview
    TEMPLATE template0 LOCALE_PROVIDER icu ICU_LOCALE 'vi-VN';
\endif
REVOKE CONNECT ON DATABASE vni_automation_preview FROM PUBLIC;
SQL
        echo 'PostgreSQL preview đã sẵn sàng.'
        ;;
    deploy)
        query="SELECT inet_server_addr() = '$postgres_address'::inet AND current_setting('transaction_read_only') = 'off'"
        if [ -z "$current_app" ]; then
            query="$query AND current_schema() = 'public' AND has_schema_privilege('public', 'CREATE')
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_namespace
                    WHERE nspname NOT IN ('public', 'information_schema') AND left(nspname, 3) <> 'pg_')
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class
                    WHERE relnamespace = 'public'::regnamespace)
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_proc
                    WHERE pronamespace = 'public'::regnamespace)
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_type
                    WHERE typnamespace = 'public'::regnamespace)"
        fi
        if ! checked=$(compose --profile deploy-probe run --rm --no-deps --pull never -T --interactive=false \
            --entrypoint sh db-probe -ec '
                case "${Jwt__SecretKey:-}" in
                    *[![:space:]]*) ;;
                    *) echo AV_MISSING_JWT >&2; exit 1 ;;
                esac
                exec psql "$@"
            ' sh -X -qAt -v ON_ERROR_STOP=1 -c "$query" 2>&1); then
            case "$checked" in
                *AV_MISSING_JWT*) reason=MISSING_JWT ;;
                *'password authentication failed'*) reason=AUTH_FAILED ;;
                *'does not exist'*) reason=DATABASE_OR_ROLE_MISSING ;;
                *'could not translate host name'*) reason=DNS_FAILED ;;
                *'Connection refused'*) reason=TCP_REFUSED ;;
                *'timeout expired'*) reason=TIMEOUT ;;
                *'no pg_hba.conf entry'*) reason=PG_HBA_REJECTED ;;
                *) reason=CONNECTION_OR_SQL_FAILED ;;
            esac
            printf 'PostgreSQL preflight: %s\n' "$reason" >&2
            exit 1
        fi
        if ! printf '%s\n' "$checked" | grep -qx t; then
            echo 'Probe phải đến đúng PostgreSQL đã chọn và database phải ghi được. Lần cài mới cần schema public và database rỗng.' >&2
            exit 1
        fi
        compose images
        compose up -d --no-build --pull never --wait --wait-timeout 180 app crm
        compose exec -T --interactive=false app curl -fsS http://127.0.0.1:8080/ -o /dev/null
        compose exec -T --interactive=false crm wget -q -O /dev/null http://127.0.0.1/inbox
        status=$(compose exec -T --interactive=false app curl -sS -o /dev/null -w '%{http_code}' http://vni-automation-crm/api/auth/me)
        test "$status" = 401
        ;;
    *)
        exit 2
        ;;
esac
