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
        string(name: 'ZALO_EXTENSION_ID', defaultValue: '', description: 'ID tiện ích Zalo trên Chrome Web Store (32 chữ a-p). Để trống thì CRM không bắt tay với tiện ích.')
        string(name: 'ZALO_EXTENSION_STORE_URL', defaultValue: '', description: 'Link trang tiện ích Zalo trên chromewebstore.google.com, dùng cho nút Cài tiện ích.')
        string(name: 'NGINX_NETWORK', defaultValue: 'vni-ielts-edge', description: 'Docker network dùng chung với Nginx của VNI IELTS.')
        string(name: 'SHARED_DB_NETWORK', defaultValue: 'vni-ielts_default', description: 'Docker network của PostgreSQL dùng chung với VNI IELTS.')
        string(name: 'SHARED_PG_PROJECT', defaultValue: 'vni-ielts', description: 'Compose project chạy PostgreSQL dùng chung.')
        string(name: 'SECRETS_CREDENTIAL_ID', defaultValue: 'vni-automation-env', description: 'Jenkins Secret file chứa cấu hình preview PostgreSQL.')
        string(name: 'DB_PASSWORD_CREDENTIAL_ID', defaultValue: 'vni-automation-preview-db-password', description: 'Jenkins Secret text chứa mật khẩu role PostgreSQL preview riêng.')
        booleanParam(name: 'RUN_CHECKS', defaultValue: true, description: 'Chạy lint và test trước khi build image.')
        booleanParam(name: 'DEPLOY', defaultValue: false, description: 'Triển khai preview trên PostgreSQL.')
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

        stage('Prepare deployment') {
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
printf '%s\\n' "$SHARED_PG_PROJECT" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]*$'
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

        stage('Start infrastructure') {
            when { expression { params.DEPLOY } }
            steps {
                withCredentials([
                    file(credentialsId: params.SECRETS_CREDENTIAL_ID, variable: 'SECRETS_FILE'),
                    string(credentialsId: params.DB_PASSWORD_CREDENTIAL_ID, variable: 'PREVIEW_POSTGRES_PASSWORD')
                ]) {
                    sh '''#!/usr/bin/env sh
set -eu
export VNI_IMAGE_TAG="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
export VNI_SECRETS_FILE="$SECRETS_FILE"
sh deploy/jenkins-preview-postgres.sh provision
'''
                }
            }
        }

        stage('Build and deploy application') {
            steps {
                sh '''#!/usr/bin/env sh
set -eu
export VNI_REVISION="$(git rev-parse HEAD)"
export VNI_IMAGE_TAG="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
export VNI_CRM_URL="https://${CRM_HOST}/inbox"
export VNI_AUTO_URL="https://${PUBLIC_HOST}/"
export VNI_ZALO_EXTENSION_ID="${ZALO_EXTENSION_ID}"
export VNI_ZALO_EXTENSION_STORE_URL="${ZALO_EXTENSION_STORE_URL}"
export VNI_SECRETS_FILE=/dev/null
docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file /dev/null config --quiet
docker compose -f docker-compose.yml -f "$COMPOSE_FILE_PATH" --env-file /dev/null build --pull app crm
'''
                script {
                    if (params.DEPLOY) {
                        withCredentials([
                            file(credentialsId: params.SECRETS_CREDENTIAL_ID, variable: 'SECRETS_FILE'),
                            string(credentialsId: params.DB_PASSWORD_CREDENTIAL_ID, variable: 'PREVIEW_POSTGRES_PASSWORD')
                        ]) {
                            sh '''#!/usr/bin/env sh
set -eu
export VNI_IMAGE_TAG="build-${BUILD_NUMBER}-$(git rev-parse --short=12 HEAD)"
export VNI_SECRETS_FILE="$SECRETS_FILE"
sh deploy/jenkins-preview-postgres.sh deploy
'''
                        }
                    }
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
        stage('Cleanup old images') {
            steps {
                catchError(buildResult: 'SUCCESS', stageResult: 'UNSTABLE') {
                    sh 'sh deploy/cleanup-jenkins-images.sh'
                }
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
