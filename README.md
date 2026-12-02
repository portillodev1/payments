# payments
Gateway de pagamentos orientado a eventos

## Como rodar

Pré-requisitos: .NET SDK 10 e Docker (no macOS, `colima start`).

1. **Infra** (Postgres em `localhost:5433`, Redis em `localhost:6379`, Kafka em `localhost:9092`, tópicos e
   Kafka UI):
   ```bash
   scripts/infra-up.sh
   ```
2. **Adquirente simulado** (`http://localhost:5100`), num terminal:
   ```bash
   dotnet run --project src/Acquirer.Simulator
   ```
3. **Gateway** (`http://localhost:5167`, ambiente Development, aplica as migrations no startup), em outro terminal,
   com os valores locais aplicados (ver [Rodando localmente](#rodando-localmente-valores-via-git-stash)):
   ```bash
   git stash apply stash^{/appsettings-local}
   dotnet run --project src/Gateway.Host
   ```
4. **Testar o fluxo:** abra `requests.http` (VS Code REST Client ou Rider) e rode os cenários aprovado,
   linha do tempo, replay, chave com outro corpo, recusado, `tok_flaky`, valor inválido, id inexistente e admin
   da DLQ. Ou pelo terminal:
   ```bash
   curl -si http://localhost:5167/payments -H 'Content-Type: application/json' -H 'Idempotency-Key: demo-1' \
     -d '{"merchantId":"loja-123","amountInCents":15990,"currency":"BRL","cardToken":"tok_approved"}'
   curl -s http://localhost:5167/payments/<id>          # Pending → Authorized em poucos segundos
   curl -s http://localhost:5167/payments/<id>/events   # linha do tempo
   ```
5. **OpenAPI:** http://localhost:5167/openapi/v1.json
6. **Kafka UI:** http://localhost:8080 (tópicos `payments.payment-requested.v1`,
   `payments.payment-status-check-requested.v1`, `processing.payment-authorized.v1`,
   `processing.payment-declined.v1` e os de retry/DLQ de cada módulo).

Tokens do adquirente: `tok_approved` (aprova), `tok_declined` (recusa por `insufficient_funds`),
`tok_slow` (aprova depois de 8 s), `tok_error` (503 sempre), `tok_flaky` (503 nas 2 primeiras chamadas do
pagamento, `Simulator:FlakyFailures`, e aprova na seguinte) e qualquer outro (recusa por `invalid_card`). O
simulador é idempotente por `Idempotency-Key` (= `PaymentId`): repetir a autorização devolve o mesmo resultado, e
`GET /authorizations/{paymentId}` devolve o resultado guardado (em memória; reiniciar o simulador o apaga).

Para parar a infra: `docker compose down` (acrescente `-v` para apagar os dados).

### Rodando localmente (valores via git stash)

Os `appsettings*.json` versionados não guardam endereço, credencial nem chave (AD-009): `ConnectionStrings:*` e as
chaves terminadas em `BootstrapServers`, `ConnectionString`, `ApiKey`, `BaseUrl`, `Password` ou `Secret` ficam com
`""`. Um teste do gate `quick` (`tests/ArchitectureTests/AppSettingsTests.cs`) falha citando o arquivo e a chave
se algum valor for commitado. Os valores locais vivem num `git stash`, aplicado só na árvore de trabalho.

1. **Uma vez:** preencha `src/Gateway.Host/appsettings.Development.json` e guarde num stash com nome:
   ```json
   "ConnectionStrings": { "Gateway": "Host=localhost;Port=5433;Database=gateway;Username=gateway;Password=gateway" },
   "Kafka": { "BootstrapServers": "localhost:9092" },
   "Redis": { "ConnectionString": "localhost:6379" },
   "Acquirer": { "BaseUrl": "http://localhost:5100" },
   "Admin": { "ApiKey": "dev-admin-key" }
   ```
   ```bash
   git stash push -m appsettings-local src/Gateway.Host/appsettings.Development.json
   ```
2. **Antes de `dotnet run`:** `git stash apply stash^{/appsettings-local}` (o `apply` mantém o stash para a
   próxima vez).
3. **Antes de commitar:** `git checkout -- src/Gateway.Host/appsettings.Development.json`.

Alternativa sem stash: variáveis de ambiente (`ConnectionStrings__Gateway`, `Kafka__BootstrapServers`,
`Admin__ApiKey`...) ou `dotnet user-secrets`. Na nuvem, os valores vêm do Secrets Manager e de variáveis de ambiente
da task definition.

## Confiabilidade (fase 2)

### `Idempotency-Key` no `POST /payments`

O header é obrigatório: 1 a 64 caracteres de `[A-Za-z0-9_.:-]`, única por `merchantId`. Sem ele, ou fora do
formato, a API responde `400`.

| Situação | Resposta |
|---|---|
| Chave nova | `202`, cria o pagamento |
| Mesma chave e mesmo corpo | Mesmo `202`, mesmo `id` e `Location`, header `Idempotent-Replayed: true`; nada é criado |
| Mesma chave e corpo diferente | `422` `ProblemDetails` |
| Mesma chave com outra requisição em andamento | `409` com `Retry-After: 1`; repita para receber o replay |

O corpo é comparado pela forma canônica (`merchantId`, `amountInCents`, `currency`, `cardToken`), então
espaçamento e ordem dos campos não contam. Erros `400`/`422` de validação não gravam a chave.

**Redis:** guarda o lock da requisição (`idem:lock:<merchantId>:<chave>`, 10 s) e a resposta
(`idem:resp:<merchantId>:<chave>`, 24 h). A fonte da verdade é a tabela `payments.idempotency_keys` no Postgres:
com o Redis fora (`Redis:ConnectionString`, padrão `localhost:6379`), a API segue funcionando só com o Postgres e
continua criando no máximo 1 pagamento por chave.

### Retry topics e DLQ

Cada módulo consome com inbox (`<schema>.inbox_messages`): um `event-id` já processado não executa o handler de
novo. Quando o handler falha, a mensagem sai da partição e segue por tópicos do próprio módulo, sem travar as
mensagens seguintes:

```
tópico original → <módulo>.retry.1 (5 s) → <módulo>.retry.2 (30 s) → <módulo>.retry.3 (120 s) → <módulo>.dlq
```

Os atrasos ficam em `Messaging:Retry:Delays`. Os módulos são `payments` e `processing`. Uma mensagem sem header
`event-id` válido vai direto para a DLQ. A DLQ é gravada em `<schema>.dead_letters`. Se a publicação no retry ou na
DLQ falhar, o consumer não confirma o offset e tenta de novo a mesma mensagem.

O `AcquirerClient` também retenta sozinho (até 3 retentativas com backoff exponencial, timeout por tentativa de
2 s e circuit breaker), configurável em `Acquirer:Resilience`.

### Admin da DLQ (`X-Admin-Key`)

```bash
curl -s http://localhost:5167/admin/processing/dead-letters -H 'X-Admin-Key: dev-admin-key'
curl -si -X POST http://localhost:5167/admin/processing/dead-letters/<id>/reprocess -H 'X-Admin-Key: dev-admin-key'
```

- `GET /admin/{module}/dead-letters`: até 100 mensagens mortas, mais recentes primeiro.
- `POST /admin/{module}/dead-letters/{id}/reprocess`: republica em `<módulo>.retry.1` e responde `202`; `404`
  para id ou módulo inexistente, `409` se já foi reprocessada.
- Toda rota `/admin/*` exige o header `X-Admin-Key` igual a `Admin:ApiKey`; sem ele, ou com outro valor, `401`.
  Sem `Admin:ApiKey` configurada, tudo responde `401`. Localmente a chave vem do stash
  (`dev-admin-key` no exemplo acima), de variável de ambiente (`Admin__ApiKey`) ou de user-secrets.

### Linha do tempo

`GET /payments/{id}/events` devolve `[{ type, occurredAt, data }]` em ordem crescente: `PaymentRequested`,
`PaymentStatusCheckRequested`, `PaymentAuthorized` (com `acquirerTransactionId`) ou `PaymentDeclined` (com
`reason`). Resultado repetido não grava entrada nova. Pagamento inexistente: `404`.

### Reconsulta de pagamentos presos

A cada `Payments:StuckCheck:Interval` (30 s), o Payments procura até `BatchSize` (100) pagamentos em `Pending` há
mais de `Threshold` (60 s) e sem reconsulta nesse período. Para cada um, publica `PaymentStatusCheckRequested`; o
Processing pergunta ao adquirente (`GET /authorizations/{paymentId}`) e republica o resultado guardado como
`PaymentAuthorized`/`PaymentDeclined`. Se o adquirente não conhece o pagamento, nada é publicado (só um warning no
log) e ele segue `Pending`.

## Na AWS (fase 3)

Ambiente `demo` em `us-east-1`, descrito em Terraform e publicado pelo GitHub Actions. Sem NAT e sem MSK, para caber
numa conta pessoal.

```
internet → ALB :80 → ECS Fargate (ARM64)
                       Host :8080 ──→ RDS PostgreSQL 17 (db.t4g.micro, subnet privada)
                         ├──→ simulator.gateway.local:8080 (Acquirer.Simulator)
                         ├──→ kafka.gateway.local:9092 (um broker KRaft, efêmero)
                         └──→ redis.gateway.local:6379
                     task avulsa gateway-migrate (migrations + tópicos) antes de cada deploy
```

- **Rede:** VPC com 2 subnets públicas (ALB e tasks, com IP público) e 2 privadas (só o RDS, sem rota para fora). Só o
  ALB aceita tráfego de fora; cada componente aceita só o security group de quem o usa.
- **Segredos:** connection string e `Admin:ApiKey` gerados pelo Terraform no Secrets Manager e injetados pelo campo
  `secrets` da task definition.
- **Terraform:** `infra/terraform/bootstrap` (bucket do state, ECR, papel OIDC `gateway-deploy`, orçamento de
  US$ 30), aplicada uma vez pelo dono; `infra/terraform/env` (rede, RDS, ECS, ALB), aplicada pelo CD.
- **CI/CD:** `.github/workflows/ci.yml` roda `verify.sh full` e `verify.sh infra` e procura pacotes vulneráveis em todo
  PR. Num push na `main`, `deploy.yml` assume o papel por OIDC, publica as imagens com a tag do SHA, aplica o
  Terraform, roda o migrate e confere `GET /health` no ALB.
- **Custo:** `scripts/aws-env.sh down` desliga serviços e RDS fora das demos; `up` religa; `status` mostra o estado.
- **Decisões:** [`docs/adr/`](docs/adr/) (por que o Kafka roda no ECS e não no MSK).

Primeiro deploy, passo a passo (MFA, admin, bootstrap, variáveis do GitHub, custos): [`docs/aws-setup.md`](docs/aws-setup.md).

## Verificação

```bash
scripts/verify.sh quick   # build, formatação, testes de domínio, arquitetura e simulador
scripts/verify.sh full    # + testes de integração com Testcontainers (exige Docker)
scripts/verify.sh infra   # Terraform (fmt, validate, test, tflint), Dockerfiles e imagens, workflows e scripts (exige Docker)
```
