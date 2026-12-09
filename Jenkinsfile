pipeline {
    agent { label 'docker-host' }

    options {
        timestamps()
        timeout(time: 45, unit: 'MINUTES')
        buildDiscarder(logRotator(numToKeepStr: '5'))
        disableConcurrentBuilds()
        skipDefaultCheckout(true)
    }

    parameters {
        booleanParam(name: 'RUN_CHECKS', defaultValue: true, description: 'Run the backend and both frontend test suites before building.')
        booleanParam(name: 'DEPLOY', defaultValue: false, description: 'Update the existing preview after its PostgreSQL cutover has been verified.')
        string(name: 'CRM_URL', defaultValue: 'https://crm.northstarhq.dpdns.org/inbox', trim: true, description: 'Public URL of the CRM inbox.')
        string(name: 'SECRETS_CREDENTIAL_ID', defaultValue: 'vni-automation-env', trim: true, description: 'Jenkins Secret file with the existing PostgreSQL preview configuration.')
    }

    stages {
        stage('Checkout and validate') {
            steps {
                deleteDir()
                checkout scm
                script {
                    env.VNI_REVISION = sh(script: 'git rev-parse HEAD', returnStdout: true).trim()
                    env.VNI_IMAGE_TAG = "build-${env.BUILD_NUMBER}-${env.VNI_REVISION.take(12)}"
                }
                sh '''#!/bin/sh
set -eu
printf '%s\\n' "$CRM_URL" | grep -Eq '^https://[A-Za-z0-9][A-Za-z0-9.-]*/inbox/?$'
docker version
docker compose version
'''
            }
        }

        stage('Checks') {
            when { expression { params.RUN_CHECKS } }
            steps {
                sh '''#!/bin/sh
set -eu
source_archive=$(mktemp)
trap 'rm -f "$source_archive"' EXIT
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
                sh '''#!/bin/sh
set -eu
docker build --label "org.opencontainers.image.revision=$VNI_REVISION" \\
    --build-arg "VITE_CRM_URL=$CRM_URL" -t "vni-automation:$VNI_IMAGE_TAG" .
docker build --label "org.opencontainers.image.revision=$VNI_REVISION" \\
    -f deploy/crm.Dockerfile -t "vni-automation-crm:$VNI_IMAGE_TAG" .
docker image inspect --format '{{index .RepoTags 0}} {{.Id}}' \\
    "vni-automation:$VNI_IMAGE_TAG" "vni-automation-crm:$VNI_IMAGE_TAG"
'''
            }
        }

        stage('Deploy existing PostgreSQL preview') {
            when { expression { params.DEPLOY } }
            steps {
                withCredentials([file(credentialsId: params.SECRETS_CREDENTIAL_ID, variable: 'VNI_SECRETS_FILE')]) {
                    sh '''#!/bin/sh
set -eu
compose() {
    docker compose -p vni-automation --env-file "$VNI_SECRETS_FILE" \\
        -f docker-compose.yml -f deploy/compose.jenkins.yml "$@"
}

# A rebuild is not the SQLite data cutover. Check the running service before changing it.
current_app=$(compose ps -q app)
if [ -z "$current_app" ]; then
    echo 'Deploy requires the existing vni-automation app to be running on PostgreSQL.' >&2
    exit 1
fi
if ! docker exec "$current_app" sh -ec 'printf "%s\\n" "${ConnectionStrings__Default:-}" | grep -Eiq "(^|;)[[:space:]]*host[[:space:]]*=[[:space:]]*[^;[:space:]]"'; then
    echo 'The running app has no PostgreSQL connection configured. Complete the SQLite cutover first.' >&2
    exit 1
fi

# Let Compose parse the secret file, including quoted values, without printing it.
compose config --quiet

# Refuse a different connection string, including one that would point to an empty database.
# Compare in the containers and only return a digest to the pipeline.
connection_digest='test -n "${ConnectionStrings__Default:-}" && printf "%s" "$ConnectionStrings__Default" | sha256sum'
current_digest=$(docker exec "$current_app" sh -ec "$connection_digest")
if ! compose run --rm --no-deps -T --interactive=false -e "EXPECTED_CONNECTION_DIGEST=$current_digest" \\
    --entrypoint sh app -ec 'test -n "${Jwt__SecretKey:-}" && test -n "${ConnectionStrings__Default:-}" && test "$(printf "%s" "$ConnectionStrings__Default" | sha256sum)" = "$EXPECTED_CONNECTION_DIGEST"'; then
    echo 'The preview credential needs a JWT key and the running PostgreSQL connection string.' >&2
    exit 1
fi

# Keep the previous image IDs available for the operator. The app applies EF migrations on startup.
compose images
compose up -d --no-build --pull never --wait --wait-timeout 180 app crm
compose exec -T --interactive=false app curl -fsS http://127.0.0.1:8080/ -o /dev/null
compose exec -T --interactive=false crm wget -q -O /dev/null http://127.0.0.1/inbox
status=$(compose exec -T --interactive=false app curl -sS -o /dev/null -w '%{http_code}' http://crm/api/auth/me)
test "$status" = 401
compose ps
'''
                }
            }
        }
    }

    post {
        failure {
            echo 'Review the failed stage. The pipeline never removes volumes or prunes shared Docker images.'
        }
    }
}
