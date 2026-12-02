# Fase 2 — Confiabilidade Specification

## Problem Statement

A fase 1 entrega o fluxo ponta a ponta, mas o gateway ainda não aguenta falhas. Repetir o `POST /payments` cria outro
pagamento. O Kafka entrega a mesma mensagem mais de uma vez, e os handlers não deduplicam. Uma mensagem que sempre
falha trava a partição para sempre (`Seek` sem limite). E um pagamento que se perde fica em `Pending` sem que ninguém
perceba. A fase 2 garante que repetir uma requisição nunca cobre duas vezes e que as falhas se recuperam sozinhas ou
param numa DLQ visível. Fonte: `~/career-ops/projects/gateway-de-pagamentos/docs/TASKS.md` (F2-01..F2-11).

## Goals

- [ ] 20 `POST /payments` concorrentes com a mesma `Idempotency-Key` criam exatamente 1 pagamento (duplicidade 0%).
- [ ] Um adquirente que falha nas 2 primeiras chamadas resulta em `Authorized` sem intervenção manual.
- [ ] Uma mensagem que falha sempre chega à DLQ depois de 4 execuções e não bloqueia as mensagens seguintes da partição.
- [ ] `scripts/verify.sh full` passa do zero com Docker rodando (Postgres, Kafka e Redis via Testcontainers).

## Out of Scope

| Feature | Reason |
| ------- | ------ |
| Autenticação do lojista / rate limit da API pública | Não está no roadmap da fase 2 |
| Reconciliação completa (corrigir divergências, relatório) | F6; a fase 2 entrega só a reconsulta de presos (F2-08) |
| Captura, estorno, webhooks, ledger | Fase 6 |
| Métricas, tracing, dashboards de retentativa/DLQ | Fase 4 (a fase 2 só loga) |
| Expurgo de chaves de idempotência antigas no Postgres | Volume de portfólio não justifica; Redis já expira em 24 h |
| Persistência dos resultados do adquirente simulado | O simulador guarda em memória; reiniciar perde o histórico (aceito para simulador) |
| Tag `v0.2.0` | Criada na `main` depois do merge do PR (operação remota, exige aprovação) |

---

## Assumptions & Open Questions

| Assumption / decision | Chosen default | Rationale | Confirmed? |
| --------------------- | -------------- | --------- | ---------- |
| Redis na fase 2 | Sim: lock distribuído + cache de resposta; a tabela `payments.idempotency_keys` é a fonte da verdade | Escolha do dono; Redis está no roadmap | y |
| Proteção do admin de DLQ | Header `X-Admin-Key` comparado com `Admin:ApiKey` (comparação em tempo constante); sem chave configurada, tudo responde 401 | Escolha do dono; falha fechada | y |
| Modo de execução | Branch `feat/fase-2`, um commit por task, sub-agents por lote, Verifier no fim, PR único | Escolha do dono (AD-004 repetido) | y |
| Escopo da `Idempotency-Key` | Por lojista: chave única por (`merchantId`, `Idempotency-Key`) | Dois lojistas podem gerar a mesma chave | y |
| Formato da `Idempotency-Key` | 1 a 64 caracteres de `[A-Za-z0-9_.:-]` | Cabe um UUID com folga; evita chave usada como vetor de injeção em chave Redis | y |
| Comparação de payload | SHA-256 da forma canônica do corpo desserializado (`merchantId`, `amountInCents`, `currency`, `cardToken`), não dos bytes | Espaço/ordem de campos diferente não é payload diferente | y |
| O que é guardado como resposta idempotente | Só criação bem-sucedida (202). Respostas 400/422 não são guardadas: repetir o mesmo corpo inválido dá o mesmo erro por validação | Nada foi criado; guardar erro não protege contra cobrança | y |
| Requisição concorrente com a mesma chave em andamento | `409` `ProblemDetails` com `Retry-After: 1` | Padrão de mercado (Stripe); o cliente repete e recebe o replay | y |
| TTL do lock Redis | 10 s, liberado só pelo dono (token comparado em script Lua) | Maior que o tempo do `POST`; dono evita liberar lock alheio | y |
| TTL do cache de resposta no Redis | 24 h | Janela típica de retentativa do lojista | y |
| Redis fora do ar | A API segue funcionando só com o Postgres; a PK de `idempotency_keys` garante 1 pagamento | Redis é otimização, não fonte da verdade | y |
| Inbox | Uma tabela `<schema>.inbox_messages` por módulo, PK = `event-id`; gravada na mesma transação do handler | Cada módulo tem um consumer group, então `event-id` basta | y |
| Mensagem sem header `event-id` válido | Vai direto para a DLQ, sem chamar o handler | Todos os produtores do projeto mandam o header; ausência é mensagem envenenada | y |
| Mensagem com `event-type` sem handler | Continua ignorada com warning (comportamento da fase 1) | Um módulo não precisa tratar todos os eventos do tópico | y |
| Chave de idempotência no adquirente | Header `Idempotency-Key: <PaymentId>`; o simulador guarda o resultado em memória por chave | Um `PaymentId` = uma autorização | y |
| Falha técnica no simulador | `tok_error` (503) nunca é guardado; novo `tok_flaky` falha (503) nas primeiras `Simulator:FlakyFailures` chamadas por chave (padrão 2) e depois aprova | Precisamos de uma falha que se recupera para demonstrar retry | y |
| Política de resiliência HTTP | `Microsoft.Extensions.Http.Resilience`: até 3 retentativas (4 tentativas), backoff exponencial com jitter base 200 ms, timeout por tentativa 2 s, timeout total 15 s; circuit breaker 50% de falha, mínimo 10 chamadas em 30 s, aberto 15 s; tudo em `Acquirer:Resilience` | Valores conservadores; testes reduzem pela configuração | y |
| O que é retentado no HTTP | 5xx, 408, 429, timeout e `HttpRequestException`. Outros 4xx não | 4xx é erro do pedido; repetir não resolve | y |
| Nome dos tópicos de retry e DLQ | Por módulo (= consumer group): `<módulo>.retry.1`, `<módulo>.retry.2`, `<módulo>.retry.3`, `<módulo>.dlq`; tópico de origem vai no header | Republicar no tópico original entregaria de novo a todos os grupos; 4 tópicos por módulo em vez de 4 por tópico consumido | y |
| Backoff dos retry topics | 5 s, 30 s, 120 s em `Messaging:Retry:Delays`; o consumer de retry espera até o `not-before` da mensagem | Dá tempo para o adquirente voltar e para o circuit breaker fechar | y |
| Ordem por pagamento durante retry | Pode ser quebrada enquanto uma mensagem está em retry (as seguintes da partição seguem) | Destravar a partição é o objetivo; a máquina de estados e a inbox toleram fora de ordem | y |
| Falha ao publicar no retry/DLQ | Volta ao comportamento da fase 1 (`Seek` + espera de 2 s); o offset não é confirmado | Nunca perder mensagem | y |
| Onde ficam as mensagens mortas | Tabela `<schema>.dead_letters` de cada módulo, gravada por um consumer do `<módulo>.dlq` | Respeita schema por módulo (regra 6) e permite listar sem ler o Kafka | y |
| Rotas do admin | `GET /admin/{module}/dead-letters` e `POST /admin/{module}/dead-letters/{id}/reprocess` | Um módulo por rota, sem JOIN entre schemas | y |
| Reprocessar | Republica a mensagem morta em `<módulo>.retry.1` com `not-before` = agora e contador de tentativas zerado; o registro fica `Reprocessed` | Reentra no fluxo normal só do grupo que falhou | y |
| Pagamento preso | `Pending` há mais de `Payments:StuckCheck:Threshold` (padrão 60 s); varredura a cada `Payments:StuckCheck:Interval` (padrão 30 s), lote de 100; cada pagamento é reconsultado no máximo uma vez por `Threshold` | Base da reconciliação sem martelar o adquirente | y |
| Quem reconsulta o adquirente | Payments publica `PaymentStatusCheckRequested`; Processing (dono do adquirente) consulta `GET /authorizations/{paymentId}` e republica o resultado | Payments não fala com o adquirente (AD-001) | y |
| Adquirente não conhece o pagamento (404) | Processing não publica resultado e loga warning; o pagamento segue `Pending` | Sem o token do cartão não dá para reautorizar; recusar arriscaria conflito com uma mensagem ainda em retry | y |
| Fonte do event log | Tabela `payments.payment_events`, gravada pelo Payments na mesma transação de cada mudança | Linha do tempo do ponto de vista do lojista; sem JOIN entre schemas | y |
| Pendência F1: `completed_at` | Só tentativas concluídas são gravadas, então a coluna vira `NOT NULL` e o status no banco aceita só `Approved`/`Declined` | Lição L-001: constraint do banco igual aos estados realmente gravados | y |
| Pendência F1: timeout real (PRC-04) | Coberto por RSL-02 com `tok_slow` real | Fecha o gap do validation.md da fase 1 | y |
| Ganchos de falha para teste (F2-11) | Só no projeto de testes (decorators/substituição de DI); nenhuma flag de falha no código de produção | Código de produção não carrega modo de teste | y |

**Dimensions sweep:** validação de entrada → IDM-02, IDM-03; falha parcial → CRS-01, CRS-02, RTY-05; idempotência/duplicidade → IDM-*, LCK-*, INB-*, AQI-*, DUP-01; auth → DLQ-01, DLQ-02 (lojista sem auth: fora do escopo); concorrência/ordem → LCK-01, LCK-02, DUP-01, ordem durante retry nas assumptions; ciclo de vida/expiração → LCK-04 (TTL 24 h no Redis), expurgo no Postgres fora do escopo; observabilidade → RTY-07 (logs); métricas na fase 4; falha de dependência externa → RSL-*, LCK-05 (Redis fora), STK-*; integridade de transições → EVT-04, FIX-01, STK-05.

**Open questions:** none - all resolved or logged above.

---

## User Stories

### P1: Idempotência no `POST /payments` ⭐ MVP

**User Story**: Como lojista, quero repetir um `POST /payments` com a mesma `Idempotency-Key` sem medo, para que um timeout do meu lado nunca vire cobrança duplicada.

**Why P1**: É o marco da fase (F2-01).

**Acceptance Criteria**:

1. IDM-01: WHEN o `POST /payments` válido chega com uma `Idempotency-Key` nova para o `merchantId` THEN a API SHALL criar o pagamento, gravar em `payments.idempotency_keys` (merchant, chave, hash do payload, id do pagamento, status e corpo da resposta) na mesma transação do pagamento e da outbox, e responder `202`.
2. IDM-02: IF o header `Idempotency-Key` estiver ausente ou vazio THEN a API SHALL responder `400` `ProblemDetails` sem criar pagamento.
3. IDM-03: IF a `Idempotency-Key` tiver mais de 64 caracteres ou caractere fora de `[A-Za-z0-9_.:-]` THEN a API SHALL responder `400` `ProblemDetails` sem criar pagamento.
4. IDM-04: WHEN chega uma requisição com `merchantId` e chave já usados e o mesmo hash de payload THEN a API SHALL responder com o mesmo status, o mesmo corpo e o mesmo `Location` da primeira resposta, com o header `Idempotent-Replayed: true`, sem criar pagamento nem gravar na outbox.
5. IDM-05: IF chega uma requisição com `merchantId` e chave já usados e hash de payload diferente THEN a API SHALL responder `422` `ProblemDetails` sem criar pagamento.
6. IDM-06: WHEN a mesma chave é usada por outro `merchantId` THEN a API SHALL tratá-la como chave nova.
7. IDM-07: The API SHALL calcular o hash sobre a forma canônica dos campos do corpo, de modo que o mesmo conteúdo com espaçamento ou ordem de campos diferente gere o mesmo hash.
8. IDM-08: IF o corpo for inválido (`400`) ou violar regra de domínio (`422`) THEN a API SHALL não gravar a chave, e repetir a mesma requisição SHALL produzir o mesmo erro.

**Independent Test**: dois `POST` iguais com a mesma chave devolvem o mesmo `id`, o segundo com `Idempotent-Replayed: true`, e `payments.payments` tem 1 linha.

---

### P1: Lock e cache no Redis ⭐ MVP

**User Story**: Como gateway, quero serializar requisições concorrentes com a mesma chave e responder replays sem ir ao banco, para que corridas não criem pagamentos duplicados.

**Why P1**: F2-02; sem lock, duas requisições simultâneas podem passar pela checagem ao mesmo tempo.

**Acceptance Criteria**:

1. LCK-01: WHEN o `POST /payments` com uma chave começa THEN a API SHALL adquirir no Redis o lock `idem:lock:<merchantId>:<chave>` com `SET NX PX 10000` e um token próprio antes de consultar ou gravar a chave.
2. LCK-02: IF o lock da mesma `merchantId`+chave já estiver com outra requisição THEN a API SHALL responder `409` `ProblemDetails` com header `Retry-After: 1`, sem criar pagamento.
3. LCK-03: WHEN a requisição termina (sucesso ou erro) THEN a API SHALL liberar o lock só se o token guardado for o dela.
4. LCK-04: WHEN uma criação termina com `202` THEN a API SHALL guardar a resposta em `idem:resp:<merchantId>:<chave>` com TTL de 24 h.
5. LCK-05: IF o Redis estiver indisponível THEN a API SHALL processar a requisição só com o Postgres, mantendo IDM-01..IDM-05 e no máximo 1 pagamento por chave.
6. LCK-06: WHEN o cache Redis não tem a resposta mas `payments.idempotency_keys` tem THEN a API SHALL responder o replay a partir do Postgres (IDM-04).

**Independent Test**: com o Redis parado no Testcontainers, repetir a mesma chave ainda devolve replay e 1 pagamento.

---

### P1: Consumer idempotente (inbox) ⭐ MVP

**User Story**: Como módulo, quero processar cada evento uma única vez mesmo que o Kafka o entregue de novo, para que efeitos não se repitam.

**Why P1**: F2-03; o Kafka é at-least-once.

**Acceptance Criteria**:

1. INB-01: WHEN um handler processa um evento com sucesso THEN o módulo SHALL gravar o `event-id` em `<schema>.inbox_messages` na mesma transação dos efeitos do handler.
2. INB-02: WHEN chega um evento cujo `event-id` já está em `<schema>.inbox_messages` THEN o consumer SHALL não chamar o handler e SHALL confirmar o offset.
3. INB-03: IF o handler falhar THEN o consumer SHALL não gravar o `event-id` na inbox nem nenhum efeito do handler.
4. INB-04: IF a mensagem não tiver header `event-id` com um GUID válido THEN o consumer SHALL enviá-la à DLQ do módulo sem chamar o handler.
5. INB-05: The consumer SHALL aplicar a inbox aos eventos consumidos pelo Payments (`PaymentAuthorized`, `PaymentDeclined`) e pelo Processing (`PaymentRequested`, `PaymentStatusCheckRequested`).

**Independent Test**: publicar duas vezes a mesma mensagem (mesmo `event-id`) resulta em 1 linha em `processing.payment_attempts`.

---

### P1: Idempotência no adquirente ⭐ MVP

**User Story**: Como Processing, quero que repetir a autorização de um pagamento devolva o resultado já dado, para que um crash depois da aprovação não gere segunda cobrança.

**Why P1**: F2-04; fecha o furo conhecido comentado em `PaymentRequestedHandler`.

**Acceptance Criteria**:

1. AQI-01: The `AcquirerClient` SHALL enviar o header `Idempotency-Key` com o `PaymentId` em todo `POST /authorizations`.
2. AQI-02: WHEN o simulador recebe `POST /authorizations` com uma `Idempotency-Key` já respondida THEN ele SHALL devolver o mesmo corpo (mesmo `status` e mesmo `transactionId` ou `reason`) com header `Idempotent-Replayed: true`.
3. AQI-03: IF a resposta for uma falha técnica (503) THEN o simulador SHALL não guardá-la, e a próxima chamada com a mesma chave SHALL ser processada de novo.
4. AQI-04: WHEN o simulador recebe `tok_flaky` THEN ele SHALL responder `503` nas primeiras `Simulator:FlakyFailures` (padrão 2) chamadas daquela chave e aprovar na seguinte.
5. AQI-05: WHEN o simulador recebe `GET /authorizations/{paymentId}` de uma chave já respondida THEN ele SHALL responder `200` com o resultado guardado.
6. AQI-06: IF o simulador receber `GET /authorizations/{paymentId}` de uma chave desconhecida THEN ele SHALL responder `404`.

**Independent Test**: dois `POST /authorizations` com a mesma chave e `tok_approved` devolvem o mesmo `transactionId`.

---

### P1: Resiliência HTTP no `AcquirerClient` ⭐ MVP

**User Story**: Como Processing, quero que falhas passageiras do adquirente sejam retentadas e que um adquirente fora do ar não seja martelado.

**Why P1**: F2-05; recupera falhas sem reprocessar a mensagem inteira.

**Acceptance Criteria**:

1. RSL-01: WHEN o adquirente responde `503` nas 2 primeiras chamadas (`tok_flaky`) THEN o `AcquirerClient` SHALL retentar e devolver a aprovação na mesma chamada a `AuthorizeAsync`.
2. RSL-02: IF o adquirente não responder dentro do timeout por tentativa (`tok_slow` com atraso maior que o timeout) THEN o `AcquirerClient` SHALL cancelar a tentativa e retentar.
3. RSL-03: IF todas as tentativas falharem THEN `AuthorizeAsync` SHALL lançar exceção, sem devolver resultado.
4. RSL-04: IF o adquirente responder um 4xx que não seja 408 nem 429 THEN o `AcquirerClient` SHALL não retentar.
5. RSL-05: WHILE o circuit breaker estiver aberto THEN o `AcquirerClient` SHALL falhar na hora, sem fazer requisição HTTP.
6. RSL-06: The política de resiliência SHALL ler retentativas, backoff, timeouts e parâmetros do circuit breaker de `Acquirer:Resilience`, com os padrões das assumptions.

**Independent Test**: um `PaymentRequested` com `tok_flaky` chega a `Authorized`, e o simulador registra 3 chamadas.

---

### P1: Retry topics com backoff ⭐ MVP

**User Story**: Como módulo, quero que uma mensagem que falhou seja retentada mais tarde sem travar as mensagens seguintes da partição.

**Why P1**: F2-06; substitui o `Seek` infinito da fase 1.

**Acceptance Criteria**:

1. RTY-01: WHEN o handler falha na execução original THEN o consumer SHALL publicar a mensagem em `<módulo>.retry.1` com headers `original-topic`, `attempt=1`, `error` e `not-before` (agora + 1º atraso) e confirmar o offset original.
2. RTY-02: WHEN o handler falha numa mensagem lida de `<módulo>.retry.N` com N < 3 THEN o consumer SHALL publicá-la em `<módulo>.retry.N+1` com `attempt=N+1` e `not-before` = agora + atraso N+1.
3. RTY-03: WHEN o handler falha numa mensagem lida de `<módulo>.retry.3` THEN o consumer SHALL publicá-la em `<módulo>.dlq` com headers `original-topic`, `attempt=4`, `error` e `failed-at`.
4. RTY-04: WHILE o `not-before` de uma mensagem de retry estiver no futuro THEN o consumer de retry SHALL não chamar o handler.
5. RTY-05: IF a publicação no tópico de retry ou na DLQ falhar THEN o consumer SHALL não confirmar o offset e SHALL tentar de novo a mesma mensagem (comportamento da fase 1).
6. RTY-06: WHEN uma mensagem falha e vai para retry THEN o consumer SHALL processar a próxima mensagem da partição sem esperar o retry.
7. RTY-07: WHEN uma mensagem vai para retry ou DLQ THEN o consumer SHALL logar tópico de origem, `event-id`, tentativa e erro.
8. RTY-08: The mensagem publicada em retry ou DLQ SHALL manter key, payload, `event-id` e `event-type` originais.
9. RTY-09: The tópicos `<módulo>.retry.1..3` e `<módulo>.dlq` dos módulos `payments` e `processing` SHALL ser criados pelo `kafka-init` do compose e pelo fixture de integração.

**Independent Test**: com um handler que sempre falha e atrasos curtos, a mensagem passa por retry.1, .2, .3 e chega à DLQ; uma segunda mensagem na mesma partição é processada antes disso.

---

### P1: DLQ e admin de reprocessamento ⭐ MVP

**User Story**: Como operador, quero listar as mensagens mortas e reprocessá-las depois de corrigir a causa, para que nenhuma transação se perca.

**Why P1**: F2-07; DLQ sem como sair dela é perda silenciosa.

**Acceptance Criteria**:

1. DLQ-01: IF uma requisição a `/admin/*` vier sem `X-Admin-Key` ou com valor diferente de `Admin:ApiKey` THEN a API SHALL responder `401` sem executar a ação.
2. DLQ-02: IF `Admin:ApiKey` não estiver configurada THEN a API SHALL responder `401` a toda requisição `/admin/*`.
3. DLQ-03: WHEN uma mensagem chega em `<módulo>.dlq` THEN o módulo SHALL gravá-la em `<schema>.dead_letters` (id, tópico de origem, key, `event-id`, `event-type`, payload, erro, tentativas, `failed_at`, status `Pending`), uma vez por mensagem da DLQ.
4. DLQ-04: WHEN chega `GET /admin/{module}/dead-letters` autorizado THEN a API SHALL responder `200` com as mensagens mortas daquele módulo em ordem de `failed_at` decrescente, no máximo 100.
5. DLQ-05: WHEN chega `POST /admin/{module}/dead-letters/{id}/reprocess` autorizado para uma mensagem `Pending` THEN a API SHALL publicá-la em `<módulo>.retry.1` com `attempt=0` e `not-before` = agora, marcar `Reprocessed` com `reprocessed_at`, e responder `202`.
6. DLQ-06: IF o `{id}` não existir no módulo THEN a API SHALL responder `404`.
7. DLQ-07: IF a mensagem já estiver `Reprocessed` THEN a API SHALL responder `409` sem republicar.
8. DLQ-08: IF `{module}` não for um módulo habilitado THEN a API SHALL responder `404`.

**Independent Test**: um `PaymentRequested` envenenado aparece no `GET` da DLQ do processing; depois de corrigir o handler fake, o `reprocess` leva o pagamento a `Authorized`.

---

### P2: Reconsulta de pagamentos presos

**User Story**: Como gateway, quero detectar pagamentos em `Pending` há tempo demais e perguntar ao adquirente o que aconteceu, para que eventos perdidos não deixem o lojista sem resposta.

**Why P2**: F2-08; base da reconciliação, mas os mecanismos P1 já evitam a maioria das perdas.

**Acceptance Criteria**:

1. STK-01: WHEN a varredura roda THEN o Payments SHALL selecionar até 100 pagamentos `Pending` com `created_at` anterior a agora − `Threshold` e cuja última reconsulta seja nula ou anterior a agora − `Threshold`.
2. STK-02: WHEN um pagamento é selecionado THEN o Payments SHALL gravar `last_status_check_at` = agora e um `PaymentStatusCheckRequested` (tópico `payments.payment-status-check-requested.v1`, key = `PaymentId`) na outbox na mesma transação.
3. STK-03: WHEN o Processing recebe `PaymentStatusCheckRequested` e o adquirente devolve um resultado em `GET /authorizations/{paymentId}` THEN o Processing SHALL publicar `PaymentAuthorized` ou `PaymentDeclined` com os dados guardados pelo adquirente.
4. STK-04: IF o adquirente responder `404` à reconsulta THEN o Processing SHALL não publicar resultado e SHALL logar warning com o `PaymentId`.
5. STK-05: WHILE o pagamento não estiver `Pending` THEN a varredura SHALL não selecioná-lo.
6. STK-06: The intervalo, o `Threshold` e o lote SHALL vir de `Payments:StuckCheck` (padrões 30 s, 60 s e 100).

**Independent Test**: um pagamento cujo `PaymentAuthorized` foi descartado fica `Pending`; com `Threshold` curto, a varredura o leva a `Authorized`.

---

### P2: Linha do tempo do pagamento

**User Story**: Como lojista, quero ver a linha do tempo de eventos do meu pagamento, para entender o que aconteceu com ele.

**Why P2**: F2-09; rastreabilidade prometida no roadmap.

**Acceptance Criteria**:

1. EVT-01: WHEN chega `GET /payments/{id}/events` de um pagamento existente THEN a API SHALL responder `200` com a lista `{ type, occurredAt, data }` em ordem crescente de `occurredAt`.
2. EVT-02: IF o pagamento não existir THEN a API SHALL responder `404`.
3. EVT-03: WHEN o pagamento é criado, autorizado, recusado ou tem reconsulta pedida THEN o Payments SHALL gravar em `payments.payment_events` uma entrada `PaymentRequested`, `PaymentAuthorized` (com `acquirerTransactionId`), `PaymentDeclined` (com `reason`) ou `PaymentStatusCheckRequested`, na mesma transação da mudança.
4. EVT-04: WHEN um resultado repetido não muda o pagamento (no-op do agregado) THEN o Payments SHALL não gravar nova entrada.

**Independent Test**: um pagamento `tok_approved` devolve `[PaymentRequested, PaymentAuthorized]`.

---

### P1: Provas de não-duplicidade ⭐ MVP

**User Story**: Como dono do projeto, quero testes que provem as garantias, para citar "duplicidade 0%" com honestidade.

**Why P1**: F2-10 e F2-11; são a evidência do marco.

**Acceptance Criteria**:

1. DUP-01: WHEN 20 `POST /payments` concorrentes chegam com o mesmo `merchantId`, chave e payload THEN o sistema SHALL ter exatamente 1 linha em `payments.payments`, exatamente 1 `PaymentRequested` na outbox, e toda resposta SHALL ser `202` com o mesmo `id` ou `409`, com pelo menos um `202`.
2. CRS-01: IF o outbox publicar uma mensagem e o processo falhar antes de gravar `processed_at` THEN a republicação SHALL resultar em 1 linha em `processing.payment_attempts` e 1 transição do pagamento.
3. CRS-02: IF o handler do Processing falhar depois da aprovação do adquirente e antes do `SaveChanges` THEN o reprocessamento SHALL gravar 1 tentativa com o mesmo `transactionId` da primeira aprovação.

**Independent Test**: as três provas rodam no `verify.sh full`.

---

### P1: Pendências da fase 1 e demo ⭐ MVP

**User Story**: Como dono do projeto, quero fechar as pendências da fase 1 e atualizar a demo para o novo contrato da API.

**Why P1**: A `Idempotency-Key` obrigatória quebra o `requests.http`, e L-001 aponta a constraint errada.

**Acceptance Criteria**:

1. FIX-01: The coluna `processing.payment_attempts.completed_at` SHALL ser `NOT NULL`, e o status gravado SHALL aceitar só `Approved` e `Declined`.
2. DEMO-01: The `requests.http` SHALL mandar `Idempotency-Key` em todo `POST /payments` e ter exemplos de replay, chave com payload diferente, `tok_flaky`, linha do tempo e admin de DLQ.
3. DEMO-02: The `README.md` SHALL documentar Redis no ambiente local, a `Idempotency-Key`, os retry topics/DLQ e o `X-Admin-Key`.
4. DEMO-03: The `rules/architecture.md` SHALL refletir os tópicos de retry/DLQ (regra 9), o fim do `Seek` como estratégia principal (regra 10) e o `tok_flaky` (regra 13).

**Independent Test**: com `scripts/infra-up.sh`, Simulator e Host rodando, o cenário `tok_flaky` do `requests.http` chega a `Authorized`.

---

## Edge Cases

- IF o mesmo `event-id` chegar pelo tópico original e por um retry ao mesmo tempo THEN a PK da inbox SHALL deixar só um passar; o outro SHALL ser tratado como duplicado (INB-02) na próxima entrega.
- IF o lock Redis expirar antes de a requisição terminar THEN a PK de `idempotency_keys` SHALL impedir o segundo pagamento (LCK-05 cobre a mesma garantia).
- WHEN o pagamento já foi autorizado e chega `PaymentAuthorized` de uma reconsulta THEN o agregado faz no-op e EVT-04 se aplica.

---

## Requirement Traceability

| Requirement ID | Story | Phase | Status |
| -------------- | ----- | ----- | ------ |
| IDM-01 | P1: Idempotência no POST | T13 | Implementing |
| IDM-02 | P1: Idempotência no POST | T13 | Implementing |
| IDM-03 | P1: Idempotência no POST | T13 | Implementing |
| IDM-04 | P1: Idempotência no POST | T13 | Implementing |
| IDM-05 | P1: Idempotência no POST | T13 | Implementing |
| IDM-06 | P1: Idempotência no POST | T13 | Implementing |
| IDM-07 | P1: Idempotência no POST | T13 | Implementing |
| IDM-08 | P1: Idempotência no POST | T13 | Implementing |
| LCK-01 | P1: Lock e cache no Redis | T14 | Implementing |
| LCK-02 | P1: Lock e cache no Redis | T14 | Implementing |
| LCK-03 | P1: Lock e cache no Redis | T14 | Implementing |
| LCK-04 | P1: Lock e cache no Redis | T14 | Implementing |
| LCK-05 | P1: Lock e cache no Redis | T14 | Implementing |
| LCK-06 | P1: Lock e cache no Redis | T14 | Implementing |
| INB-01 | P1: Inbox | T4 | Implementing |
| INB-02 | P1: Inbox | T4 | Implementing |
| INB-03 | P1: Inbox | T4 | Implementing |
| INB-04 | P1: Inbox | T5 | Implementing |
| INB-05 | P1: Inbox | T4 | Implementing |
| AQI-01 | P1: Idempotência no adquirente | T10 | Implementing |
| AQI-02 | P1: Idempotência no adquirente | T9 | Implementing |
| AQI-03 | P1: Idempotência no adquirente | T9 | Implementing |
| AQI-04 | P1: Idempotência no adquirente | T9 | Implementing |
| AQI-05 | P1: Idempotência no adquirente | T9 | Implementing |
| AQI-06 | P1: Idempotência no adquirente | T9 | Implementing |
| RSL-01 | P1: Resiliência HTTP | T11 | Implementing |
| RSL-02 | P1: Resiliência HTTP | T11 | Implementing |
| RSL-03 | P1: Resiliência HTTP | T11 | Implementing |
| RSL-04 | P1: Resiliência HTTP | T11 | Implementing |
| RSL-05 | P1: Resiliência HTTP | T11 | Implementing |
| RSL-06 | P1: Resiliência HTTP | T11 | Implementing |
| RTY-01 | P1: Retry topics | T5 | Implementing |
| RTY-02 | P1: Retry topics | T6 | Implementing |
| RTY-03 | P1: Retry topics | T6 | Implementing |
| RTY-04 | P1: Retry topics | T6 | Implementing |
| RTY-05 | P1: Retry topics | T5 | Implementing |
| RTY-06 | P1: Retry topics | T5 | Implementing |
| RTY-07 | P1: Retry topics | T5 | Implementing |
| RTY-08 | P1: Retry topics | T5 | Implementing |
| RTY-09 | P1: Retry topics | T2, T3 | Implementing |
| DLQ-01 | P1: DLQ e admin | T8 | Implementing |
| DLQ-02 | P1: DLQ e admin | T8 | Implementing |
| DLQ-03 | P1: DLQ e admin | T7 | Implementing |
| DLQ-04 | P1: DLQ e admin | T8 | Implementing |
| DLQ-05 | P1: DLQ e admin | T8 | Implementing |
| DLQ-06 | P1: DLQ e admin | T8 | Implementing |
| DLQ-07 | P1: DLQ e admin | T8 | Implementing |
| DLQ-08 | P1: DLQ e admin | T8 | Implementing |
| STK-01 | P2: Pagamentos presos | T16 | Implementing |
| STK-02 | P2: Pagamentos presos | T16 | Implementing |
| STK-03 | P2: Pagamentos presos | T17 | Implementing |
| STK-04 | P2: Pagamentos presos | T17 | Implementing |
| STK-05 | P2: Pagamentos presos | T16 | Implementing |
| STK-06 | P2: Pagamentos presos | T16 | Implementing |
| EVT-01 | P2: Linha do tempo | T15 | Implementing |
| EVT-02 | P2: Linha do tempo | T15 | Implementing |
| EVT-03 | P2: Linha do tempo | T15 | Implementing |
| EVT-04 | P2: Linha do tempo | T15 | Implementing |
| DUP-01 | P1: Provas | T18 | Implementing |
| CRS-01 | P1: Provas | T19 | Implementing |
| CRS-02 | P1: Provas | T19 | Implementing |
| FIX-01 | P1: Pendências e demo | T12 | Implementing |
| DEMO-01 | P1: Pendências e demo | T20 | Implementing |
| DEMO-02 | P1: Pendências e demo | T21 | Implementing |
| DEMO-03 | P1: Pendências e demo | T22 | Implementing |

**Coverage:** 65 total, 0 mapped to tasks, 65 unmapped ⚠️ (mapeamento na fase Tasks).

---

## Success Criteria

- [ ] `scripts/verify.sh full` sai com 0 a partir de um clone limpo com Docker rodando.
- [ ] DUP-01 passa: duplicidade 0% sob 20 requisições concorrentes.
- [ ] Com a infra local, o cenário `tok_flaky` do `requests.http` chega a `Authorized`, e uma mensagem envenenada aparece no `GET /admin/processing/dead-letters`.
- [ ] Os testes de arquitetura continuam verdes.
