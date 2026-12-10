pipeline {
    agent any

    options {
        timestamps()
        timeout(time: 45, unit: 'MINUTES')
        disableConcurrentBuilds()
    }

    environment {
        KREVU_DEEPSEEK_API_KEY = ''
        KREVU_GROQ_API_KEY = ''
        GROQ_API_KEY = ''
        KREVU_MODEL = 'scripted'
        KREVU_TEST_ALL = '1'
        DOTNET_NOLOGO = '1'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        REPORT_DIR = "${WORKSPACE}/reports"
    }

    stages {
        stage('Prepare') {
            steps {
                sh '''
                    if [ -f /workspace/Jenkinsfile ]; then
                        tar -C /workspace \
                          --exclude='**/node_modules' \
                          --exclude='**/bin' \
                          --exclude='**/obj' \
                          --exclude='**/.venv' \
                          --exclude='reports' \
                          --exclude='scripts/.env' \
                          --exclude='.env' \
                          -cf - . | tar -xf -
                    fi
                    mkdir -p "${REPORT_DIR}/trivy"
                    if [ ! -d worker/.venv ]; then
                        python3 -m venv worker/.venv
                        worker/.venv/bin/pip install -q -r worker/requirements-dev.txt
                    fi
                '''
            }
        }

        stage('Fast Checks') {
            parallel {
                stage('Encoding Check') {
                    steps {
                        sh 'python3 scripts/check-encoding.py'
                    }
                }

                stage('Vault Tests') {
                    steps {
                        dir('vault-tools') {
                            sh '''
                                python3 -m venv .venv
                                .venv/bin/pip install -q -r requirements.txt
                                if [ -n "${KREVU_VAULT_DIR:-}" ] && [ -d "${KREVU_VAULT_DIR}" ]; then
                                    .venv/bin/python -m pytest -q -p no:cacheprovider --junitxml="${REPORT_DIR}/vault.xml"
                                else
                                    .venv/bin/python -m pytest -q -p no:cacheprovider \
                                      --ignore=tests/test_mcp_catalog.py \
                                      --ignore=tests/test_mcp_loader_and_config.py \
                                      --ignore=tests/test_provenance_and_consistency.py \
                                      --ignore=tests/test_workspace_safety.py \
                                      -k "not live" \
                                      --junitxml="${REPORT_DIR}/vault.xml"
                                fi
                            '''
                        }
                    }
                }

                stage('Web Lint, Typecheck & Vitest') {
                    steps {
                        dir('web') {
                            sh '''
                                npm ci --no-audit --no-fund
                                npm run lint
                                npm run typecheck
                                npx vitest run --reporter=junit --outputFile="${REPORT_DIR}/vitest.xml"
                            '''
                        }
                    }
                }
            }
        }

        stage('Worker & Contracts Tests') {
            steps {
                sh '''
                    worker/.venv/bin/python -m pytest contracts/tests -q -p no:cacheprovider \
                      -k "not test_generated_code_matches_the_schema" \
                      --junitxml="${REPORT_DIR}/contracts.xml"
                    cd worker && .venv/bin/python -m pytest -q -p no:cacheprovider --junitxml="${REPORT_DIR}/worker.xml"
                '''
            }
        }

        stage('C# Build & Tests') {
            steps {
                sh '''
                    dotnet test api/Krevu.slnx --nologo -v q \
                      --filter "Category!=Docker&FullyQualifiedName!~GuardedScriptsTests&FullyQualifiedName!~TheLiveTestRefusesWithoutConfirm&FullyQualifiedName!~ScanImageAgeTests" \
                      --logger "trx;LogFileName=csharp.trx" \
                      --results-directory "${REPORT_DIR}"
                '''
            }
        }

        stage('Docker Build') {
            steps {
                sh '''
                    docker build -f api/Dockerfile -t krevu-api:${BUILD_NUMBER} -t krevu-api:latest .
                    docker build -f web/Dockerfile -t krevu-web:${BUILD_NUMBER} -t krevu-web:latest .
                '''
            }
        }

        stage('Trivy Security Scan') {
            steps {
                sh '''
                    trivy fs --config trivy.yaml --format json --output "${REPORT_DIR}/trivy/trivy-fs.json" .
                    trivy fs --config trivy.yaml --format table .
                    for target in deploy/k8s api/Dockerfile web/Dockerfile docker-compose.yml; do
                        trivy config --severity HIGH,CRITICAL --format table "$target"
                    done
                    trivy image --severity HIGH,CRITICAL --ignore-unfixed --format json --output "${REPORT_DIR}/trivy/trivy-api.json" krevu-api:latest
                    trivy image --severity HIGH,CRITICAL --ignore-unfixed --format json --output "${REPORT_DIR}/trivy/trivy-web.json" krevu-web:latest
                '''
            }
        }

        stage('Compose Smoke Test') {
            steps {
                sh '''
                    cp -n .env.example .env || true
                    export KREVU_MODEL=scripted
                    export KREVU_API_HOST_PORT=15317
                    export KREVU_WEB_PORT=18080
                    docker compose -p krevu-smoke up -d krevu-api krevu-web
                    trap 'docker compose -p krevu-smoke down -v' EXIT
                    for i in $(seq 1 30); do
                        if docker compose -p krevu-smoke exec -T krevu-api curl -fsS http://127.0.0.1:5317/health >/dev/null 2>&1; then
                            break
                        fi
                        sleep 2
                    done
                    docker compose -p krevu-smoke exec -T krevu-api curl -fsS http://127.0.0.1:5317/health
                    docker compose -p krevu-smoke exec -T krevu-api curl -fsS http://127.0.0.1:5317/metrics | grep -q "krevu_up 1"
                    docker compose -p krevu-smoke exec -T krevu-web wget -qO- http://127.0.0.1/nginx-health
                '''
            }
        }
    }

    post {
        always {
            junit allowEmptyResults: true, testResults: 'reports/*.xml'
            archiveArtifacts artifacts: 'reports/**/*', allowEmptyArchive: true
        }
    }
}
