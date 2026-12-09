// AutomationVNI: triển khai bản preview lên Docker host bằng Jenkins.
// Hai image: AutomationVNI (API + SPA) và CRM (Nginx phục vụ SPA, chuyển tiếp API).
// Nginx bên ngoài phải join NGINX_NETWORK và trỏ PUBLIC_HOST/CRM_HOST vào hai container.
pipeline {
    agent { label 'docker-host' }

    options {
        timestamps()
        timeout(time: 45, unit: 'MINUTES')
        buildDiscarder(logRotator(numToKeepStr: '3'))
        disableConcurrentBuilds()
        skipDefaultCheckout(true)
    }

    parameters {
        string(name: 'BRANCH', defaultValue: 'main', description: 'Nhánh Git cần build và triển khai.')
        string(name: 'PUBLIC_HOST', defaultValue: 'auto.vni.edu.vn', description: 'Domain AutomationVNI, không kèm https://.')
        string(name: 'CRM_HOST', defaultValue: 'crm.vni.edu.vn', description: 'Domain CRM, không kèm https://.')
        string(name: 'NGINX_NETWORK', defaultValue: 'vni-ielts-edge', description: 'Docker network dùng chung với Nginx của VNI IELTS.')
        string(name: 'SHARED_DB_NETWORK', defaultValue: 'vni-ielts_default', description: 'Docker network của PostgreSQL dùng chung với VNI IELTS.')
        string(name: 'SECRETS_CREDENTIAL_ID', defaultValue: 'vni-automation-env', description: 'Jenkins Secret file chứa cấu hình preview PostgreSQL.')
        booleanParam(name: 'RUN_CHECKS', defaultValue: true, description: 'Chạy lint và test trước khi build image.')
        booleanParam(name: 'DEPLOY', defaultValue: false, description: 'Triển khai preview trên PostgreSQL.')
        booleanParam(name: 'INITIAL_DEPLOY', defaultValue: false, description: 'Cài preview lần đầu trên host chưa có stack hoặc volume AutomationVNI.')
        string(name: 'INITIAL_DATABASE_NAME', defaultValue: 'vni_automation', description: 'Tên database PostgreSQL rỗng dành riêng cho lần cài preview đầu tiên.')
        string(name: 'KEEP_IMAGE_BUILDS', defaultValue: '3', description: 'Số bản build Jenkins giữ lại cho mỗi image. Luôn giữ image đang được container sử dụng.')
    }

    environment {
        COMPOSE_FILE_PATH = 'deploy/compose.jenkins.yml'
        COMPOSE_PROJECT_NAME = 'vni-automation'
    }

    stages {
        stage('Checkout') {
            steps {
                deleteDir()
                git branch: params.BRANCH, url: 'https://github.com/thang-dev-aptech/AutomationVNI.git'
            }
        }

        stage('Validate') {
            steps {
                sh '''#!/usr/bin/env sh
set -eu
for host in "$PUBLIC_HOST" "$CRM_HOST"; do
    printf '%s\\n' "$host" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9.-]*$'
done
printf '%s\\n' "$KEEP_IMAGE_BUILDS" | grep -Eq '^[1-9][0-9]*$'
for network in "$NGINX_NETWORK" "$SHARED_DB_NETWORK"; do
    printf '%s\\n' "$network" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]*$'
    if [ "$DEPLOY" = "true" ] && ! docker network inspect "$network" >/dev/null 2>&1; then
        printf 'Thiếu Docker network dùng chung: %s\\n' "$network" >&2
        exit 1
    fi
done
if [ "$NGINX_NETWORK" = "$SHARED_DB_NETWORK" ]; then
    echo 'NGINX_NETWORK và SHARED_DB_NETWORK phải là hai network riêng.' >&2
    exit 1
fi
docker version
docker compose version
'''
            }
        }

        stage('Checks') {
            when { expression { params.RUN_CHECKS } }
            steps {
                sh '''#!/usr/bin/env sh
set -eu
source_archive=$(mktemp)
trap 'unlink "$source_archive"' EXIT
git archive HEAD > "$source_archive"
docker run --rm -i --network host \\
    -v /var/run/docker.sock:/var/run/docker.sock \\
    -e TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1 mcr.microsoft.com/dotnet/sdk:10.0 \\
    sh -ec 'mkdir /workspace; cd /workspace; tar -xf -; dotnet test tests/Backend.Tests/Backend.Tests.csproj' < "$source_archive"
docker run --rm -i node:24-bookworm-slim sh -ec '
    mkdir /workspace
    cd /workspace
    tar -xf -
    for app in ClientApp CrmApp; do
        (cd "$app"; npm ci --no-audit --no-fund; npm run lint; npm test -- --maxWorkers=2)
    done
' < "$source_archive"
'''
            }
        }

        stage('Build images') {
            steps {
                sh '''#!/usr/bin/env sh
set -eu
export VNI_REVISION="$(git rev-parse HEAD)"
export VNI_IMAGE_TAG="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
export VNI_CRM_URL="https://${CRM_HOST}/inbox"
export VNI_SECRETS_FILE=/dev/null
docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file /dev/null config --quiet
docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file /dev/null build app crm
'''
            }
        }

        stage('Database and migrate') {
            when { expression { params.DEPLOY } }
            steps {
                withCredentials([file(credentialsId: params.SECRETS_CREDENTIAL_ID, variable: 'SECRETS_FILE')]) {
                    sh '''#!/usr/bin/env sh
set -eu
export VNI_IMAGE_TAG="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
export VNI_SECRETS_FILE="$SECRETS_FILE"
sh deploy/check-jenkins-database.sh
'''
                }
            }
        }

        stage('Deploy app') {
            when { expression { params.DEPLOY } }
            steps {
                withCredentials([file(credentialsId: params.SECRETS_CREDENTIAL_ID, variable: 'SECRETS_FILE')]) {
                    sh '''#!/usr/bin/env sh
set -eu
export VNI_IMAGE_TAG="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
export VNI_SECRETS_FILE="$SECRETS_FILE"
compose() {
    docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file "$SECRETS_FILE" "$@"
}
# Kiểm tra lại dưới cùng credential binding dùng cho deploy.
sh deploy/check-jenkins-database.sh
compose images
compose up -d --no-build --pull never --wait --wait-timeout 180 app crm
compose exec -T --interactive=false app curl -fsS http://127.0.0.1:8080/ -o /dev/null
compose exec -T --interactive=false crm wget -q -O /dev/null http://127.0.0.1/inbox
status=$(compose exec -T --interactive=false app curl -sS -o /dev/null -w '%{http_code}' http://vni-automation-crm/api/auth/me)
test "$status" = 401
'''
                }
            }
        }

        stage('Cleanup old images') {
            steps {
                catchError(buildResult: 'SUCCESS', stageResult: 'UNSTABLE') {
                    sh 'sh deploy/cleanup-jenkins-images.sh'
                }
            }
        }

        stage('Show URLs') {
            steps {
                sh '''#!/usr/bin/env sh
set -eu
tag="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
printf 'Image AutomationVNI: vni-automation:%s\\nImage CRM: vni-automation-crm:%s\\n' "$tag" "$tag"
if [ "$DEPLOY" = "true" ]; then
    docker ps --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME" --format '{{.Names}} {{.Status}}'
fi
printf 'AutomationVNI: https://%s/\\nCRM: https://%s/inbox\\n' "$PUBLIC_HOST" "$CRM_HOST"
printf 'Nginx trên network %s proxy đến vni-automation:8080 và vni-automation-crm:80\\n' "$NGINX_NETWORK"
'''
            }
        }
    }

    post {
        failure {
            sh '''#!/usr/bin/env sh
docker ps -a --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME" --format '{{.Names}} {{.Status}}' || true
'''
        }
    }
}
