# Fase 4 — Observabilidade Specification

## Problem Statement

Hoje um pagamento atravessa API, outbox, Kafka, Processing, adquirente e volta, e a única pista do caminho são logs de
texto sem correlação. Não dá para responder "onde esse pagamento demorou?", "qual a taxa de aprovação agora?" ou
"quantas mensagens estão em retry?". A fase 4 instrumenta o gateway com OpenTelemetry (traces, métricas e logs
correlacionados), propaga o contexto pelo Kafka, entrega a stack local com dashboards versionados, leva a telemetria da
AWS para o Grafana Cloud e mede o sistema com k6. Fonte: `~/career-ops/projects/gateway-de-pagamentos/docs/TASKS.md`
(F4-01..F4-08).

## Goals

- [ ] Um `POST /payments` aprovado gera **um único trace** no Grafana que vai do request HTTP até o Payments gravar o status final, passando por outbox, Kafka, Processing e adquirente.
- [ ] O dashboard "Gateway — Visão geral" mostra pagamentos por minuto, taxa de aprovação, latência p50/p95/p99, mensagens em retry e na DLQ, a partir do provisioning versionado, sem clique manual.
- [ ] De um log de erro no Grafana se chega ao trace (e do trace aos logs) em um clique.
- [ ] Um relatório versionado do k6 registra latência p50/p95/p99, throughput sustentado e taxa de duplicidade medidos no ambiente local.

## Out of Scope

| Feature | Reason |
| ------- | ------ |
| Alertas, SLOs e on-call | Não estão no roadmap da fase 4 |
| Provisionar o Grafana Cloud (stack, dashboards) por Terraform | O dono cria a stack gratuita uma vez; dashboards são importados do mesmo JSON (documentado) |
| Tail sampling, exemplars e métricas de cardinalidade alta (ex.: por `PaymentId`) | Volume de demo não justifica; `PaymentId` vai em span/log, nunca em label de métrica |
| Rodar o k6 contra a AWS nesta fase | Escolha do dono: local agora; o script aceita a URL da AWS depois |
| Coletar as métricas finais do README | F5-05 (fase 5); a fase 4 gera o relatório de carga local |
| SonarQube | ADR 0002, proposto e fora desta fase |
| Instrumentar o Kafka UI ou os containers de infraestrutura | Só os dois deployables (.NET) emitem telemetria |

---

## Assumptions & Open Questions

| Assumption / decision | Chosen default | Rationale | Confirmed? |
| --------------------- | -------------- | --------- | ---------- |
| Destino na AWS (F4-07) | Grafana Cloud no plano gratuito, recebendo OTLP | Escolha do dono; custo zero e o mesmo Grafana do local | y |
| Stack local (F4-05) | Containers separados no compose: OTel Collector (contrib), Prometheus, Tempo, Loki e Grafana, versões fixadas | Escolha do dono; arquitetura explícita | y |
| Teste de carga (F4-08) | k6 contra o compose local; o script aceita `BASE_URL` para rodar contra a AWS depois | Escolha do dono | y |
| Modo de execução | AD-010: uma branch e um PR por task; task dependente espera a aprovação do dono, independentes em paralelo. Este PR contém só spec, design e tasks | Regra do dono (2026-12-03) | y |
| SDK | OpenTelemetry .NET (`OpenTelemetry.Extensions.Hosting`, instrumentações ASP.NET Core, HttpClient, EF Core/Npgsql, Runtime, exporter OTLP), versões fixadas no `Directory.Packages.props` | Padrão aberto; um exporter para os três sinais | y |
| Configuração do exporter | Variáveis padrão do OTel (`OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_EXPORTER_OTLP_PROTOCOL`); sem endpoint configurado, nada é exportado | Funciona igual local, no CI e na AWS sem chave própria; segue AD-009 (nada de valor no appsettings) | y |
| Nome dos serviços | `service.name` = `gateway-host` e `acquirer-simulator`; `deployment.environment.name` = `local` ou `demo` | Filtros estáveis nos dashboards | y |
| Logs | `Microsoft.Extensions.Logging` + provider de logs do OTel (exporta OTLP) + console JSON com `TraceId`/`SpanId`; sem Serilog | Menos dependências; o OTel já correlaciona | y |
| Contexto pelo Kafka | W3C Trace Context: o `traceparent` (e `tracestate`) do momento em que o evento é gravado na outbox vai numa coluna nova da outbox e sai como header Kafka `traceparent`; o consumer abre um span filho dele | A outbox publica em outro momento e outra thread; sem gravar o contexto, o trace quebra na outbox | y |
| Retry e DLQ | O roteamento de falha já copia os headers originais; o `traceparent` segue junto, e o span do retry é filho do mesmo trace | Um pagamento com retry continua num trace só | y |
| Métricas de negócio | `Meter` `Gateway.Payments` e `Gateway.Messaging` com nomes em snake_case no Prometheus (ver MET-*); labels só de baixa cardinalidade (`status`, `module`, `level`, `currency`) | Cardinalidade controlada no plano gratuito | y |
| Latência | API: `http.server.request.duration` (instrumentação do ASP.NET Core). Ponta a ponta: histograma novo do pedido criado até o status final | p50/p95/p99 calculados por `histogram_quantile` no Grafana | y |
| Ruído do health check | Requests para `/health` não geram span nem entram nas métricas de negócio | O ALB chama a cada 30 s | y |
| Amostragem | `parentbased_always_on` por padrão; configurável por `OTEL_TRACES_SAMPLER`/`OTEL_TRACES_SAMPLER_ARG` | Volume de demo cabe nas cotas gratuitas | y |
| Grafana Cloud na AWS | Export direto do app para o endpoint OTLP do Grafana Cloud; o header de autenticação fica num segredo do Secrets Manager criado pelo Terraform e preenchido pelo dono; desligado por padrão (`var.grafana_cloud_enabled = false`) | Sem collector extra no ECS (custo); deploy não quebra antes do dono criar a stack | y |
| Dashboards | JSON versionado em `observability/grafana/dashboards/`, provisionado localmente; no Grafana Cloud, importado do mesmo JSON (passo documentado) | Dashboards como código (F4-06) | y |
| Correlação no Grafana | Datasources provisionados: Tempo → Loki (logs do trace por `trace_id`) e Loki → Tempo (campo derivado `TraceId`) | Um clique entre trace e log | y |
| k6 | Imagem `grafana/k6` fixada, via `scripts/load-test.sh`; cada request com `Idempotency-Key` única, mais um cenário de repetição de chave para medir duplicidade | Sem instalar nada; mede o que a seção 7 do ROADMAP pede | y |
| Onde ficam os resultados | `docs/metrics/k6-local-<data>.md` com hardware, versões, cenário e números | Números citáveis com contexto honesto | y |
| Custo no CI | A stack de observabilidade fica num profile `observability` do compose; o gate `full` não a sobe | O CI não fica mais lento | y |

**Dimensions sweep:** validação de entrada → LOAD-05 (URL inválida/sem servidor); falha parcial → OTL-06 (collector fora), PRP-05 (header ausente/inválido); idempotência/duplicidade → LOAD-03 (taxa de duplicidade), PRP-04 (retry mantém o trace); auth → CLD-02, CLD-03 (token no Secrets Manager, nunca no repo ou em `environment`); concorrência/ordem → N/A because a telemetria não altera ordem nem concorrência do fluxo; ciclo de vida/expiração → STK-06 (retenção local), retenção do Grafana Cloud é a do plano gratuito (documentada em CLD-05); observabilidade → toda a fase; falha de dependência externa → OTL-06, CLD-04; integridade de transições → MET-02/MET-03 contam só transições reais para status final.

**Open questions:** none - all resolved or logged above.

---

## User Stories

### P1: Instrumentação OpenTelemetry ⭐ MVP

**User Story**: Como operador, quero traces e métricas de runtime dos dois serviços, para ver onde cada requisição gasta tempo.

**Why P1**: Base de todas as outras histórias (F4-01).

**Acceptance Criteria**:

1. OTL-01: WHEN o Host recebe uma requisição HTTP (exceto `/health`) THEN ele SHALL gerar um span `SERVER` com rota, método e status HTTP.
2. OTL-02: WHEN o Host chama o adquirente por HTTP THEN ele SHALL gerar um span `CLIENT` filho do span corrente.
3. OTL-03: WHEN o Host executa um comando no Postgres pelo EF Core/Npgsql THEN ele SHALL gerar um span de banco filho do span corrente.
4. OTL-04: The Host e o Simulator SHALL exportar métricas de runtime .NET e de ASP.NET Core (`http.server.request.duration`).
5. OTL-05: The recurso de telemetria SHALL ter `service.name` igual a `gateway-host` (Host) ou `acquirer-simulator` (Simulator) e `deployment.environment.name` vindo de configuração.
6. OTL-06: IF o endpoint OTLP estiver configurado mas inacessível THEN as requisições SHALL continuar respondendo com o mesmo status, sem exceção propagada para o fluxo de negócio.
7. OTL-07: WHERE nenhum endpoint OTLP está configurado the serviços SHALL subir e funcionar sem exportar telemetria.
8. OTL-08: WHEN chega uma requisição para `/health` THEN nenhum span SHALL ser registrado para ela.

**Independent Test**: teste de integração com exporter em memória afirma os spans e atributos de um `POST /payments`.

---

### P1: Contexto do trace pelo Kafka ⭐ MVP

**User Story**: Como operador, quero que um pagamento seja um trace só do request até o status final, para seguir o pagamento por todos os módulos.

**Why P1**: É o marco da fase (F4-02).

**Acceptance Criteria**:

1. PRP-01: WHEN um evento é gravado na outbox dentro de um span ativo THEN a linha da outbox SHALL guardar o `traceparent` (e o `tracestate`, se houver) desse span.
2. PRP-02: WHEN o outbox publisher publica uma mensagem com `traceparent` guardado THEN ele SHALL gerar um span `PRODUCER` filho desse contexto e enviar o header Kafka `traceparent` do span `PRODUCER`.
3. PRP-03: WHEN um consumer recebe uma mensagem com header `traceparent` válido THEN ele SHALL processar o handler dentro de um span `CONSUMER` filho desse contexto, com atributos `messaging.system=kafka`, `messaging.destination.name` e `messaging.message.id` (= `event-id`).
4. PRP-04: WHEN uma mensagem vai para retry ou DLQ e é consumida de novo THEN o span do novo consumo SHALL pertencer ao mesmo `TraceId` da mensagem original.
5. PRP-05: IF a mensagem não tiver `traceparent` ou ele for inválido THEN o consumer SHALL processar normalmente num trace novo, sem erro.
6. PRP-06: WHEN um `POST /payments` com `tok_approved` chega a `Authorized` THEN o span do `POST`, os spans `PRODUCER`/`CONSUMER` dos dois sentidos, o span `CLIENT` da chamada ao adquirente e o span do consumo que grava o status final SHALL ter o mesmo `TraceId`.

**Independent Test**: teste ponta a ponta com Testcontainers e exporter em memória afirma o `TraceId` comum e as relações pai-filho de PRP-06.

---

### P1: Métricas de negócio ⭐ MVP

**User Story**: Como dono do produto, quero ver volume, aprovação, latência e falhas de mensageria, para saber se o gateway está saudável.

**Why P1**: F4-03; alimenta o dashboard.

**Acceptance Criteria**:

1. MET-01: WHEN um pagamento é criado pelo `POST /payments` (não em replay idempotente) THEN o contador `gateway_payments_created_total` SHALL somar 1 com label `currency`.
2. MET-02: WHEN o Payments grava o status final `Authorized` ou `Declined` THEN o contador `gateway_payments_completed_total` SHALL somar 1 com label `status` igual a `authorized` ou `declined`.
3. MET-03: WHEN o Payments grava o status final THEN o histograma `gateway_payment_duration_seconds` SHALL registrar o tempo entre a criação do pagamento e o status final, com label `status`.
4. MET-04: IF um evento de resultado repetido (já na inbox) chegar THEN MET-02 e MET-03 SHALL NOT contar de novo.
5. MET-05: WHEN uma mensagem é roteada para `<módulo>.retry.<n>` THEN o contador `gateway_messages_retried_total` SHALL somar 1 com labels `module` e `level`.
6. MET-06: WHEN uma mensagem é roteada para `<módulo>.dlq` THEN o contador `gateway_messages_dead_lettered_total` SHALL somar 1 com label `module`.
7. MET-07: The Host SHALL expor o gauge `gateway_dead_letters_pending` com label `module`, igual ao número de linhas `Pending` em `<schema>.dead_letters` daquele módulo.
8. MET-08: The métricas de negócio SHALL NOT ter label com `PaymentId`, `merchantId`, `event-id` ou outro identificador de alta cardinalidade.

**Independent Test**: testes de integração com `MeterListener`/exporter em memória afirmam cada instrumento, valor e labels.

---

### P1: Logs correlacionados ⭐ MVP

**User Story**: Como operador, quero logs estruturados com `TraceId` e `PaymentId`, para ir do erro ao trace e ao pagamento.

**Why P1**: F4-04.

**Acceptance Criteria**:

1. LOG-01: The logs do Host e do Simulator SHALL sair no console em JSON com `Timestamp`, `LogLevel`, `Category`, `Message`, `TraceId` e `SpanId` quando houver span ativo.
2. LOG-02: WHEN o Host processa um `POST /payments`, `GET /payments/{id}` ou um handler de evento de um pagamento THEN os logs desse processamento SHALL ter `PaymentId` como atributo estruturado.
3. LOG-03: WHEN um log é emitido dentro de um span THEN o `TraceId` do log SHALL ser igual ao `TraceId` do span.
4. LOG-04: WHERE o endpoint OTLP está configurado the logs SHALL também ser exportados por OTLP, com os mesmos atributos.
5. LOG-05: The logs SHALL NOT conter o `cardToken`, a connection string nem o `Admin:ApiKey`.

**Independent Test**: teste de integração com o `CapturingLoggerProvider` e exporter em memória afirma JSON, `TraceId` igual ao do span e `PaymentId`.

---

### P1: Stack local ⭐ MVP

**User Story**: Como dev, quero subir Grafana, Prometheus, Tempo e Loki com um comando, para ver a telemetria localmente.

**Why P1**: F4-05; sem ela não há demo da fase.

**Acceptance Criteria**:

1. STK-01: The `docker-compose.yml` SHALL ter, no profile `observability`, os serviços `otel-collector` (contrib), `prometheus`, `tempo`, `loki` e `grafana`, cada um com tag de versão fixa.
2. STK-02: The collector SHALL receber OTLP em gRPC (4317) e HTTP (4318) e encaminhar métricas ao Prometheus, traces ao Tempo e logs ao Loki.
3. STK-03: WHEN `scripts/observability-up.sh` roda THEN a stack SHALL subir e o script SHALL sair com 0 só depois de Grafana, Prometheus, Tempo e Loki responderem prontos, imprimindo a URL do Grafana.
4. STK-04: The Grafana local SHALL ter os datasources Prometheus, Tempo e Loki provisionados por arquivo, com Tempo → Loki por `trace_id` e Loki → Tempo pelo campo derivado `TraceId`.
5. STK-05: The gate `infra` SHALL validar as configurações (collector `validate`, `promtool check config`, verificação de config do Loki e do Tempo, `docker compose --profile observability config`).
6. STK-06: The Prometheus, o Tempo e o Loki locais SHALL reter dados por no máximo 72 h.
7. STK-07: The gate `full` SHALL NOT subir o profile `observability`.

**Independent Test**: `scripts/observability-up.sh` + um pagamento pelo `requests.http` → o trace aparece no Tempo e a métrica no Prometheus (roteiro manual registrado no PR) e o gate `infra` valida as configs.

---

### P1: Dashboards como código ⭐ MVP

**User Story**: Como revisor, quero um dashboard pronto ao abrir o Grafana, para ver o gateway sem montar nada.

**Why P1**: F4-06; é o que se mostra na entrevista.

**Acceptance Criteria**:

1. DSH-01: The repositório SHALL ter `observability/grafana/dashboards/gateway-overview.json`, provisionado no Grafana local na pasta "Gateway".
2. DSH-02: The dashboard SHALL ter os painéis "Pagamentos por minuto" (`rate(gateway_payments_created_total[1m])` × 60), "Taxa de aprovação" (autorizados ÷ concluídos), "Latência da API p50/p95/p99" (`http_server_request_duration_seconds`), "Latência ponta a ponta p50/p95/p99" (`gateway_payment_duration_seconds`), "Mensagens em retry" (`gateway_messages_retried_total`) e "Dead letters pendentes" (`gateway_dead_letters_pending`).
3. DSH-03: The dashboard SHALL ter variáveis `environment` e `service` aplicadas a todas as queries.
4. DSH-04: IF um painel listado em DSH-02 sumir ou deixar de referenciar sua métrica THEN o gate `quick` SHALL falhar citando o painel.
5. DSH-05: The datasources do dashboard SHALL ser referenciados por UID de variável, para o mesmo JSON funcionar no Grafana Cloud.

**Independent Test**: teste do gate `quick` que lê o JSON e afirma painéis, queries e variáveis.

---

### P2: Telemetria da AWS no Grafana Cloud

**User Story**: Como dono do projeto, quero ver a telemetria do ambiente `demo` no Grafana Cloud, para demonstrar a observabilidade na nuvem.

**Why P2**: Depende do primeiro deploy e de uma conta no Grafana Cloud; a stack local já entrega o marco.

**Acceptance Criteria**:

1. CLD-01: The repositório SHALL ter `docs/adr/0003-observabilidade-na-aws.md` comparando Grafana Cloud (plano gratuito) e AWS gerenciado (Managed Prometheus, Managed Grafana, X-Ray), com custo e fonte com data, decisão e consequências.
2. CLD-02: WHERE `var.grafana_cloud_enabled = true` the task definitions do Host e do Simulator SHALL receber `OTEL_EXPORTER_OTLP_ENDPOINT` por `environment` e `OTEL_EXPORTER_OTLP_HEADERS` pelo campo `secrets` (segredo `gateway/demo/grafana-cloud-otlp-headers`).
3. CLD-03: The execution role SHALL ter `secretsmanager:GetSecretValue` nesse segredo só quando `var.grafana_cloud_enabled = true`.
4. CLD-04: WHERE `var.grafana_cloud_enabled = false` (padrão) the task definitions SHALL NOT ter variáveis `OTEL_EXPORTER_OTLP_*`.
5. CLD-05: The `docs/aws-setup.md` SHALL ter a seção "Grafana Cloud": criar a stack gratuita, gerar o token, gravar o header no segredo, ligar `grafana_cloud_enabled`, importar o dashboard, e as cotas/retenção do plano gratuito com fonte e data.
6. CLD-06: The `deployment.environment.name` na AWS SHALL ser `demo`.

**Independent Test**: `terraform test` com as duas variações da variável; leitura do ADR e do guia.

---

### P2: Teste de carga com k6

**User Story**: Como dono do projeto, quero números medidos de latência, throughput e duplicidade, para citá-los com honestidade.

**Why P2**: F4-08; alimenta a fase 5.

**Acceptance Criteria**:

1. LOAD-01: The repositório SHALL ter `load/k6/payments.js` com o cenário `steady` (taxa de chegada constante configurável por `RATE` e `DURATION`, cada request com `Idempotency-Key` única).
2. LOAD-02: The script SHALL ter thresholds `http_req_failed < 1%` e `http_req_duration p(95) < 500 ms`, e SHALL sair com código ≠ 0 se algum falhar.
3. LOAD-03: The script SHALL ter o cenário `duplicates`: N chaves, cada uma enviada M vezes em paralelo; ao fim, consulta os pagamentos e reporta a taxa de duplicidade (pagamentos extras ÷ chaves), com threshold de 0%.
4. LOAD-04: WHEN `scripts/load-test.sh [BASE_URL]` roda THEN ele SHALL executar o k6 pela imagem Docker fixada contra `BASE_URL` (padrão `http://host.docker.internal:5167`, a porta do profile `http` do Host no `launchSettings.json`) e salvar o resumo em JSON.
5. LOAD-05: IF `BASE_URL` não responder `200` em `/health` THEN o script SHALL sair com código 2 antes de iniciar a carga.
6. LOAD-06: The repositório SHALL ter `docs/metrics/k6-local-<data>.md` com hardware, versões, parâmetros e os resultados p50/p95/p99, requisições por segundo sustentadas e taxa de duplicidade de uma execução real.
7. LOAD-07: The gate `infra` SHALL validar o script com `k6 inspect`.

**Independent Test**: `k6 inspect` no gate; execução real local registrada no relatório.

---

### P1: Documentação e harness ⭐ MVP

**User Story**: Como agente ou dev, quero saber como subir e usar a observabilidade, para não redescobrir.

**Why P1**: Toda fase atualiza o harness.

**Acceptance Criteria**:

1. DOC-01: The `README.md` SHALL ter a seção "Observabilidade" com o comando para subir, as URLs locais, o roteiro "seguir um pagamento" e um print ou descrição do dashboard.
2. DOC-02: The `AGENTS.md` e o `HARNESS.md` SHALL listar `scripts/observability-up.sh`, `scripts/load-test.sh` e os sensores novos.

**Independent Test**: leitura.

---

## Edge Cases

- IF o collector cair no meio da carga THEN o Host SHALL continuar processando pagamentos (OTL-06); a telemetria do intervalo se perde, aceito.
- IF uma mensagem antiga, gravada na outbox antes desta fase (sem `traceparent`), for publicada THEN o publisher SHALL publicar sem o header e o consumer SHALL abrir um trace novo (PRP-05).
- WHEN um replay idempotente do `POST /payments` acontece THEN MET-01 SHALL NOT contar, mas o request SHALL gerar seu próprio span `SERVER`.

---

## Requirement Traceability

| Requirement ID | Story | Phase | Status |
| -------------- | ----- | ----- | ------ |
| OTL-01 | P1: Instrumentação | - | Pending |
| OTL-02 | P1: Instrumentação | - | Pending |
| OTL-03 | P1: Instrumentação | - | Pending |
| OTL-04 | P1: Instrumentação | - | Pending |
| OTL-05 | P1: Instrumentação | - | Pending |
| OTL-06 | P1: Instrumentação | - | Pending |
| OTL-07 | P1: Instrumentação | - | Pending |
| OTL-08 | P1: Instrumentação | - | Pending |
| PRP-01 | P1: Contexto pelo Kafka | - | Pending |
| PRP-02 | P1: Contexto pelo Kafka | - | Pending |
| PRP-03 | P1: Contexto pelo Kafka | - | Pending |
| PRP-04 | P1: Contexto pelo Kafka | - | Pending |
| PRP-05 | P1: Contexto pelo Kafka | - | Pending |
| PRP-06 | P1: Contexto pelo Kafka | - | Pending |
| MET-01 | P1: Métricas de negócio | - | Pending |
| MET-02 | P1: Métricas de negócio | - | Pending |
| MET-03 | P1: Métricas de negócio | - | Pending |
| MET-04 | P1: Métricas de negócio | - | Pending |
| MET-05 | P1: Métricas de negócio | - | Pending |
| MET-06 | P1: Métricas de negócio | - | Pending |
| MET-07 | P1: Métricas de negócio | - | Pending |
| MET-08 | P1: Métricas de negócio | - | Pending |
| LOG-01 | P1: Logs correlacionados | - | Pending |
| LOG-02 | P1: Logs correlacionados | - | Pending |
| LOG-03 | P1: Logs correlacionados | - | Pending |
| LOG-04 | P1: Logs correlacionados | - | Pending |
| LOG-05 | P1: Logs correlacionados | - | Pending |
| STK-01 | P1: Stack local | - | Pending |
| STK-02 | P1: Stack local | - | Pending |
| STK-03 | P1: Stack local | - | Pending |
| STK-04 | P1: Stack local | - | Pending |
| STK-05 | P1: Stack local | - | Pending |
| STK-06 | P1: Stack local | - | Pending |
| STK-07 | P1: Stack local | - | Pending |
| DSH-01 | P1: Dashboards | - | Pending |
| DSH-02 | P1: Dashboards | - | Pending |
| DSH-03 | P1: Dashboards | - | Pending |
| DSH-04 | P1: Dashboards | - | Pending |
| DSH-05 | P1: Dashboards | - | Pending |
| CLD-01 | P2: Grafana Cloud | - | Pending |
| CLD-02 | P2: Grafana Cloud | - | Pending |
| CLD-03 | P2: Grafana Cloud | - | Pending |
| CLD-04 | P2: Grafana Cloud | - | Pending |
| CLD-05 | P2: Grafana Cloud | - | Pending |
| CLD-06 | P2: Grafana Cloud | - | Pending |
| LOAD-01 | P2: k6 | - | Pending |
| LOAD-02 | P2: k6 | - | Pending |
| LOAD-03 | P2: k6 | - | Pending |
| LOAD-04 | P2: k6 | - | Pending |
| LOAD-05 | P2: k6 | - | Pending |
| LOAD-06 | P2: k6 | - | Pending |
| LOAD-07 | P2: k6 | - | Pending |
| DOC-01 | P1: Docs e harness | - | Pending |
| DOC-02 | P1: Docs e harness | - | Pending |

**Coverage:** 54 total, 0 mapped to tasks, 54 unmapped ⚠️ (mapeamento na fase Tasks).

---

## Success Criteria

- [ ] `scripts/verify.sh quick`, `full` e `infra` saem com 0 a partir de um clone limpo com Docker rodando.
- [ ] Com `scripts/infra-up.sh` + `scripts/observability-up.sh` + Host e Simulator rodando, um pagamento do `requests.http` aparece como um trace só no Tempo e o dashboard "Gateway — Visão geral" mostra o pagamento em até 1 minuto.
- [ ] O relatório `docs/metrics/k6-local-<data>.md` existe com números de uma execução real e taxa de duplicidade 0%.
- [ ] Cada task chegou à `main` no seu próprio PR (AD-010).
