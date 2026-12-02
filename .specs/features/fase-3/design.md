# Fase 3 — Nuvem Design

**Spec**: `.specs/features/fase-3/spec.md`
**Status**: Approved

---

## Architecture Overview

Duas raízes Terraform. `bootstrap` é aplicada uma vez pelo dono com credencial de admin e cria o que o CD não pode
criar para si mesmo (bucket do state, ECR, papel OIDC, budget). `env` descreve o ambiente `demo` e é aplicada pelo CD a
cada push na `main`.

```mermaid
graph LR
    subgraph GitHub
        PR[PR / push main] --> CI[ci.yml: verify full + infra + vulneráveis]
        CI -->|main + AWS_DEPLOY_ROLE_ARN| CD[deploy.yml]
    end
    CD -->|OIDC| ROLE[IAM role gateway-deploy]
    CD -->|push :sha| ECR[(ECR)]
    CD -->|terraform apply| ENV
    subgraph ENV[VPC demo, us-east-1, sem NAT]
        ALB[ALB :80 público] --> HOST[ECS Host :8080]
        HOST -->|simulator.gateway.local| SIM[ECS Simulator]
        HOST -->|kafka.gateway.local:9092| KAFKA[ECS Kafka KRaft]
        HOST -->|redis.gateway.local:6379| REDIS[ECS Redis]
        HOST --> RDS[(RDS Postgres 17, subnet privada)]
        MIG[task gateway-migrate] --> RDS
        MIG --> KAFKA
    end
    SM[Secrets Manager] -.secrets.-> HOST
    SM -.secrets.-> MIG
```

Ordem do deploy: build/push das imagens → `terraform apply -var image_tag=<sha>` → `scripts/aws-migrate.sh` (run-task,
espera, confere exit code) → `aws ecs wait services-stable` → smoke `GET /health` no ALB.

Rede: subnets públicas em `us-east-1a`/`us-east-1b` com rota para o IGW, onde ficam ALB e todas as tasks Fargate (IP
público para puxar imagem e falar com Secrets Manager/CloudWatch). Subnets privadas sem rota para fora, só para o RDS.
Toda entrada é por security group: um SG por componente, regras referenciando o SG de origem.

Todas as tasks rodam em **ARM64 (Graviton)**: ~20% mais barato no Fargate. As imagens .NET, `apache/kafka` e `redis`
são multi-arch; o CD constrói no runner `ubuntu-24.04-arm` (gratuito para repositório público).

---

## Code Reuse Analysis

### Existing Components to Leverage

| Component | Location | How to Use |
| --------- | -------- | ---------- |
| `MigrateOnStartupService<TDbContext>` | `src/BuildingBlocks/BuildingBlocks.Persistence/MigrateOnStartup.cs:24` | `AddMigrateOnStartup<T>` passa a registrar também um `IDatabaseMigrator` para o mesmo DbContext; o modo `migrate` reusa a mesma chamada `MigrateAsync` |
| `FailureTopics.All(module)` | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/FailureTopics.cs:15` | Fonte dos tópicos de retry/DLQ de cada módulo para o provisionamento |
| Registro de workers por módulo | `src/BuildingBlocks/BuildingBlocks.Messaging/MessagingServiceCollectionExtensions.cs:59` | O mesmo ponto que registra os consumers registra os tópicos assinados + `FailureTopics.All` |
| `PaymentsTopics` / `ProcessingTopics` | `*.Contracts` | Os módulos registram os tópicos que publicam |
| `IntegrationFixture` (Postgres, Kafka, Redis) | `tests/IntegrationTests/Infrastructure/IntegrationFixture.cs:43` | Padrão de container; o teste do `migrate` usa um Kafka próprio, porque o fixture já cria todos os tópicos |
| `scripts/verify.sh` (`step`/`fail`) | `scripts/verify.sh:16` | Novo modo `infra` com o mesmo formato `FAIL [infra:<passo>]` |
| `docker-compose.yml` | raiz | O smoke das imagens roda o container do Host na rede `gateway_default`, apontando para `postgres`, `kafka:29092`, `redis` |
| Versões de Kafka e Redis | `docker-compose.yml` (`apache/kafka:4.4.0`, `redis:7.4.8`) | As task definitions usam as mesmas tags |

### Integration Points

| System | Integration Method |
| ------ | ------------------ |
| Host | Variáveis de ambiente (`Modules__Enabled__0`, `Kafka__BootstrapServers`...) e `secrets` (connection string, admin key) da task definition |
| Postgres | Connection string `Host=<rds>;Port=5432;Database=gateway;Username=gateway;Password=<random>;SSL Mode=Require` (RDS 17 força TLS) |
| GitHub → AWS | OIDC: `aws-actions/configure-aws-credentials` com `role-to-assume = vars.AWS_DEPLOY_ROLE_ARN`; job com `environment: demo` |
| Terraform state | Backend S3 parcial: `-backend-config=bucket=$TF_STATE_BUCKET` (variável do repositório), key `env/demo.tfstate`, `use_lockfile = true` |

---

## Components

### Host: modo `migrate`

- **Purpose**: Aplicar migrations e criar tópicos num processo que sai, sem abrir HTTP nem iniciar consumers.
- **Location**: `src/Gateway.Host/Program.cs` (despacho) e `src/Gateway.Host/MigrateCommand.cs`
- **Interfaces**:
  - `Program`: `args[0] == "migrate"` → `return await MigrateCommand.RunAsync(app.Services, ct)`; primeiro argumento que não começa com `--` e não é `migrate` → loga `modos aceitos: (nenhum) | migrate` e `return 2`; caso normal `app.Run(); return 0`. O builder recebe `args` sem o `migrate`.
  - `MigrateCommand.RunAsync(IServiceProvider, CancellationToken): Task<int>` — roda cada `IDatabaseMigrator`, depois `IKafkaTopicProvisioner.EnsureTopicsAsync`; qualquer exceção → loga e retorna 1.
- **Dependencies**: `IDatabaseMigrator` (Persistence), `IKafkaTopicProvisioner` (Messaging).
- **Reuses**: o mesmo registro de módulos do `Program`; o host é construído mas nunca iniciado, então nenhum hosted service roda.

### `IDatabaseMigrator`

- **Purpose**: Expor "migre este DbContext" sem depender de `MigrateOnStartup`.
- **Location**: `src/BuildingBlocks/BuildingBlocks.Persistence/DatabaseMigrator.cs`
- **Interfaces**: `Task MigrateAsync(CancellationToken)`; registrado por `AddMigrateOnStartup<TDbContext>` (renomeado por clareza só se não quebrar chamadores; o nome atual pode ficar).
- **Reuses**: corpo de `MigrateOnStartupService.StartAsync`.

### `KafkaTopicProvisioner`

- **Purpose**: Criar os tópicos que faltam a partir da lista registrada pelos módulos.
- **Location**: `src/BuildingBlocks/BuildingBlocks.Messaging/Topics/KafkaTopicProvisioner.cs` + `KafkaTopicOptions.cs`
- **Interfaces**:
  - `services.AddKafkaTopics(params string[] topics)` — acumula em `KafkaTopicOptions.Topics` (conjunto).
  - `EnsureTopicsAsync(CancellationToken)` — `AdminClient.GetMetadata` → `CreateTopicsAsync` só dos ausentes, `NumPartitions = Kafka:Topics:Partitions` (padrão 3), `ReplicationFactor = Kafka:Topics:ReplicationFactor` (padrão 1); `CreateTopicsException` onde todo erro é `TopicAlreadyExists` conta como sucesso (corrida); tópico existente com outro nº de partições → warning, sem alterar.
  - Timeout do admin: `Kafka:AdminTimeout` (padrão 30 s), para o MIG-04 falhar rápido em teste.
- **Reuses**: `Kafka:BootstrapServers` já configurado por `AddKafkaMessaging`.

### Sensor de appsettings

- **Purpose**: Falhar o gate `quick` se um `appsettings*.json` versionado tiver valor de conexão/segredo.
- **Location**: `tests/ArchitectureTests/AppSettingsTests.cs`
- **Interfaces**: acha a raiz pelo `Gateway.slnx`, lista `git ls-files '*appsettings*.json'`, percorre o JSON e afirma vazio em `ConnectionStrings:*` e nas chaves com sufixo `BootstrapServers|ConnectionString|ApiKey|BaseUrl|Password|Secret`. Mensagem: `<arquivo>: <Caminho:Da:Chave> precisa ser "" (use git stash para valores locais)`.
- **Reuses**: projeto `ArchitectureTests` (já roda no `quick`).

### Dockerfiles

- **Location**: `src/Gateway.Host/Dockerfile`, `src/Acquirer.Simulator/Dockerfile`, `.dockerignore` na raiz (contexto = raiz do repo).
- **Shape**: `FROM mcr.microsoft.com/dotnet/sdk:10.0.402 AS build` (igual ao `global.json`) → copia `global.json`, `Directory.*.props`, `*.csproj` primeiro (cache de restore) → `dotnet publish -c Release -o /app --no-restore` → `FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled` → `COPY --from=build /app .` → `USER app` explícito → `ENTRYPOINT ["dotnet", "Gateway.Host.dll"]`. Porta 8080 é o padrão da imagem (`ASPNETCORE_HTTP_PORTS`).

### Terraform `bootstrap`

- **Location**: `infra/terraform/bootstrap/` — `versions.tf`, `variables.tf`, `state.tf`, `ecr.tf`, `github_oidc.tf`, `budget.tf`, `outputs.tf`, `tests/bootstrap.tftest.hcl`.
- **Variables**: `region` (`us-east-1`), `github_repository` (`portillodev1/payments`), `alert_email` (validação por regex), `monthly_budget_usd` (30).
- **Outputs**: `state_bucket`, `deploy_role_arn`, `ecr_repository_urls`.
- **Notes**: bucket `gateway-tfstate-<account_id>` (`data.aws_caller_identity`, sobrescrito no teste com `override_data`). Políticas IAM com `jsonencode`, não `aws_iam_policy_document`, para o `terraform test` conseguir decodificar e afirmar.

### Terraform `env`

- **Location**: `infra/terraform/env/` — `versions.tf` (backend s3), `variables.tf`, `network.tf`, `security_groups.tf`, `discovery.tf` (namespace `gateway.local`), `rds.tf`, `secrets.tf`, `ecs_cluster.tf` (cluster, roles, log groups), `kafka.tf`, `redis.tf`, `simulator.tf`, `host.tf`, `migrate.tf`, `alb.tf`, `outputs.tf`, `tests/*.tftest.hcl` (um por área: network, data, compute).
- **Variables**: `region`, `environment` (`demo`), `availability_zones` (`["us-east-1a","us-east-1b"]`, variável em vez de data source para o mock), `image_tag`, `ecr_registry`, `allowed_cidrs` (`["0.0.0.0/0"]`), `desired_count` (1).
- **Outputs**: `alb_url`, `cluster_name`, `migrate_task_definition`, `task_subnet_ids`, `migrate_security_group_id`, `db_instance_id`, `service_names`.
- **Sizes (ARM64)**: Host 0,5 vCPU/1 GB; Kafka 0,5 vCPU/1 GB (`KAFKA_HEAP_OPTS=-Xmx512m -Xms512m`); Simulator, Redis e migrate 0,25 vCPU/0,5 GB.
- **Kafka**: env igual ao compose, com um listener `PLAINTEXT://:9092` + `CONTROLLER://:9093`, `KAFKA_ADVERTISED_LISTENERS=PLAINTEXT://kafka.gateway.local:9092`, `KAFKA_CONTROLLER_QUORUM_VOTERS=1@localhost:9093`, auto-create desligado.

### Scripts

- `scripts/aws-migrate.sh` — lê os outputs do Terraform (`terraform -chdir=infra/terraform/env output -json`), `aws ecs run-task` com a task de migrate, `aws ecs wait tasks-stopped`, confere `containers[0].exitCode == 0`. Usado pelo CD e pelo `aws-env.sh up`.
- `scripts/aws-env.sh up|down|status` — OPS-01..05.
- `scripts/verify.sh infra` — GATE-01..03.

### Workflows

- `.github/workflows/ci.yml` — `pull_request` e `push` na `main`; `permissions: contents: read`; `concurrency: ci-${{ github.ref }}` com `cancel-in-progress: ${{ github.event_name == 'pull_request' }}`. Jobs: `verify` (setup-dotnet pelo `global.json`, `scripts/verify.sh full`, `dotnet list package --vulnerable --include-transitive` com falha se houver achado), `infra` (`scripts/verify.sh infra`), `deploy` (`needs: [verify, infra]`, `if: github.event_name == 'push' && github.ref == 'refs/heads/main' && vars.AWS_DEPLOY_ROLE_ARN != ''`, `uses: ./.github/workflows/deploy.yml`).
- `.github/workflows/deploy.yml` — `workflow_call`; `concurrency: deploy-demo` com `cancel-in-progress: false`; `environment: demo`; `permissions: id-token: write, contents: read`; runner `ubuntu-24.04-arm`.

Actions fixadas por SHA (consultado em 2026-12-02):

| Action | Versão | SHA |
| ------ | ------ | --- |
| `actions/checkout` | v7.0.1 | `3d3c42e5aac5ba805825da76410c181273ba90b1` |
| `actions/setup-dotnet` | v6.1.0 | `0f4a354dd5547a28c70b7853dbd95d5b67886e73` |
| `aws-actions/configure-aws-credentials` | v6.3.2 | `dc15517bef6b1d2dbba9c6871a971c61ecfbc08e` |
| `aws-actions/amazon-ecr-login` | v2.2.0 | `7290e214a610b32bc0eef81748948b6d466a8783` |
| `hashicorp/setup-terraform` | v4.0.1 | `dfe3c3f87815947d99a8997f908cb6525fc44e9e` |
| `docker/setup-buildx-action` | v4.4.1 | `f87e5991a6d7451dcb8d9637bfbc97413f497069` |
| `docker/build-push-action` | v7.4.0 | `c3c9e263c25d99ce0380d002d59b67737d91b0dc` |

Ferramentas fixadas (imagens Docker no gate `infra` e no CI): `hashicorp/terraform:1.17.3`, `ghcr.io/terraform-linters/tflint:v0.66.0`, `rhysd/actionlint:1.7.12`, `hadolint/hadolint:v2.15.1`, `koalaman/shellcheck:v0.11.0`. Providers: `hashicorp/aws ~> 6.74`, `hashicorp/random ~> 3.9`; `required_version = "~> 1.17"`.

---

## Error Handling Strategy

| Error Scenario | Handling | User Impact |
| -------------- | -------- | ----------- |
| Banco inacessível no `migrate` | Exceção do Npgsql → log de erro → exit 1 | Task de migrate falha; CD para (CD-05) |
| Kafka inacessível no `migrate` | Timeout do admin (`Kafka:AdminTimeout`) → log → exit 1 | Idem |
| Argumento desconhecido no Host | Log `modos aceitos` → exit 2 | Container sai na hora; ECS mostra o motivo |
| Corrida criando tópico | `TopicAlreadyExists` tratado como sucesso | Nenhum |
| CD sem `AWS_DEPLOY_ROLE_ARN` | Job `deploy` pulado (`if`) | Workflow verde |
| Smoke `/health` falha | 5 tentativas com 10 s; depois `exit 1` | Deploy vermelho; versão anterior já foi substituída (sem rollback automático, aceito) |
| `aws-env.sh` com subcomando inválido | Uso + exit 2 | — |
| RDS parado durante deploy | Migrate falha (CD-05) | Rodar `aws-env.sh up` e re-executar o workflow |

---

## Risks & Concerns

| Concern | Location (file:line) | Impact | Mitigation |
| ------- | -------------------- | ------ | ---------- |
| Config local commitada com valores | `src/Gateway.Host/appsettings.Development.json:8-14` | Viola a regra do dono; valores ficam no histórico | T1 esvazia e cria o sensor; reescrever histórico fica fora (exige force-push) |
| Sem Redis configurado, o Host cai em `localhost:6379` | `src/Modules/Payments/Payments.Infrastructure/Redis/RedisServiceCollectionExtensions.cs:20` | Com o `Development.json` vazio, `dotnet run` sem stash tenta localhost (funciona sem Redis por AD-006) | Aceito; README documenta o stash |
| Política do papel de deploy ampla por serviço (`ecs:*`, `ec2:*`...) | `infra/terraform/bootstrap/github_oidc.tf` (novo) | Quem controla a `main` controla a conta | Trust restrito à `main`/environment `demo`; IAM limitado a roles com path `/gateway/` e `iam:PassRole` só para elas; sem `*`/`*` (TFB-06) |
| Kafka efêmero | `infra/terraform/env/kafka.tf` (novo) | Reinício perde tópicos e offsets | `migrate` recria; inbox absorve reentrega; documentado no ADR |
| `terraform test` com provider mockado não pega erro de API real | `infra/terraform/*/tests` | Plano válido pode falhar no apply | Primeiro apply é do dono, com `docs/aws-setup.md`; sensor cobre invariantes de segurança e custo |
| Imagem chiseled sem ICU | `Dockerfile` (novo) | Cultura/fuso viram invariantes | O código usa `DateTimeOffset.UtcNow` e não formata por cultura; sem ação |
| Tasks com IP público | `infra/terraform/env/network.tf` | Superfície de ataque | SGs só aceitam do SG de origem; só o ALB tem entrada de fora |
| Custo do IPv4 público (US$ 0,005/h por IP) | `network.tf` | ~US$ 3,60/mês por task ligada | Ainda menor que NAT (~US$ 32/mês); entra no ADR |

---

## Tech Decisions (only non-obvious ones)

| Decision | Choice | Rationale |
| -------- | ------ | --------- |
| Layout Terraform | Duas raízes, arquivos planos, sem módulos próprios | Um ambiente só; módulos seriam indireção sem reuso |
| Policies IAM | `jsonencode` em vez de `aws_iam_policy_document` | O mock do `terraform test` gera texto aleatório para data sources; com `jsonencode` o teste afirma a policy |
| AZs | Variável, não `data.aws_availability_zones` | Mesmo motivo do mock |
| Arquitetura das tasks | ARM64 | ~20% mais barato; runner ARM gratuito no repo público |
| Descoberta interna | Cloud Map (DNS privado `gateway.local`) | Mais simples que Service Connect; custo de uma hosted zone |
| CD | Workflow reutilizável chamado pelo CI | Deploy só depois de CI verde no mesmo SHA, sem `workflow_run` |
| Smoke das imagens | Container do Host na rede do compose local | Prova IMG-04 com dependências reais sem AWS |
| Teste do `migrate` | Processo real (`dotnet Gateway.Host.dll migrate`) contra containers | Afirma exit code e "não abre HTTP" de verdade |

Decisões de projeto que vão para o `STATE.md`: **AD-008** (Kafka no ECS, ver ADR) e **AD-009** (`appsettings*.json` versionados sem valores; locais via `git stash`; configuração de nuvem por Secrets Manager/variáveis de ambiente).
