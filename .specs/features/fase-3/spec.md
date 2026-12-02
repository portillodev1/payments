# Fase 3 — Nuvem Specification

## Problem Statement

O gateway só roda na máquina do dono. Não há imagem de container, infraestrutura como código, CI nem deploy: cada PR
depende de alguém rodar `scripts/verify.sh full` à mão, e não existe URL para mostrar numa entrevista. A fase 3 empacota
os dois deployables, descreve a AWS inteira em Terraform barato (sem NAT, sem MSK) e automatiza CI e CD com login por
OIDC. Fonte: `~/career-ops/projects/gateway-de-pagamentos/docs/TASKS.md` (F3-01..F3-10).

## Goals

- [ ] Todo PR roda build, testes (com Testcontainers) e lint de infraestrutura no GitHub Actions, sem ninguém rodar nada à mão.
- [ ] Um `terraform apply` a partir de uma conta vazia (depois do bootstrap) produz uma URL pública onde `GET /health` responde `200` e um `POST /payments` chega a `Authorized`.
- [ ] Um push na `main` publica a nova versão no ECS sem access key de longa duração.
- [ ] Com o ambiente desligado pelo script, o custo de compute e banco cai a zero (só sobram ALB e armazenamento).

## Out of Scope

| Feature | Reason |
| ------- | ------ |
| Executar `terraform apply` ou criar qualquer recurso na AWS nesta branch | Decisão do dono: a branch entrega código validado localmente; o primeiro apply é dele |
| Domínio próprio e HTTPS (ACM) | Exige domínio registrado; a demo usa o DNS do ALB em HTTP |
| Autenticação do lojista, WAF e rate limit | Não estão no roadmap da fase 3; a entrada pode ser restrita por CIDR |
| Alta disponibilidade (RDS Multi-AZ, Kafka com 3 brokers, autoscaling) | Custo incompatível com conta pessoal (ROADMAP §8) |
| Persistência do Kafka entre reinícios do container | Volume efêmero; a outbox está no Postgres e a inbox absorve reentrega (ver Assumptions) |
| Métricas, tracing e dashboards na AWS | Fase 4 |
| Ambientes múltiplos (staging/prod) | Um ambiente `demo` basta para portfólio |
| Modo caos e Swagger público | Fase 5 |

---

## Assumptions & Open Questions

| Assumption / decision | Chosen default | Rationale | Confirmed? |
| --------------------- | -------------- | --------- | ---------- |
| Até onde a branch vai | Código + validação local (`terraform validate`, `terraform test` com provider mockado, `docker build`); nenhum apply | Escolha do dono; nada é cobrado sem ele | y |
| Kafka na AWS | Um broker KRaft (`apache/kafka`, mesma versão do compose) num serviço ECS Fargate, descoberto por Cloud Map | Escolha do dono; MSK Serverless passa de US$ 500/mês | y |
| Postgres e Redis na AWS | RDS PostgreSQL `db.t4g.micro` em subnet privada; Redis como serviço ECS Fargate | Escolha do dono; AD-006 garante que a API funciona sem Redis | y |
| Região | `us-east-1` | Escolha do dono; menor preço | y |
| Ferramenta de IaC | Terraform (não CDK) | É o que o `TASKS.md` fixa | y |
| Modo de execução | Branch `feat/fase-3`, um commit por task, Verifier no fim, PR único; commits sem atribuição a IA | AD-004/AD-007 repetidos | y |
| Organização do Terraform | Duas raízes: `infra/terraform/bootstrap` (state, ECR, OIDC, budget; aplicada uma vez com credencial de admin) e `infra/terraform/env` (rede, dados, compute; aplicada pelo CD) | O CD não pode criar o próprio papel nem o bucket do próprio state | y |
| Lock do state remoto | Lock nativo do S3 (`use_lockfile = true`), sem DynamoDB | Recurso a menos; suportado desde o Terraform 1.10 | y |
| Rede sem NAT | Tasks Fargate em subnets públicas com IP público (para puxar imagem e falar com AWS APIs); RDS em subnets privadas sem rota para a internet; entrada controlada só por security group | NAT Gateway custa ~US$ 32/mês fixo | y |
| Entrada pública | Só o ALB (porta 80) aceita tráfego de fora, de `var.allowed_cidrs` (padrão `0.0.0.0/0`); Host, Simulator, Kafka e Redis aceitam só dos security groups de quem os usa | Superfície mínima sem custo extra | y |
| Segredos | Connection string do Postgres e `Admin:ApiKey` gerados pelo Terraform (`random_password`) e guardados no Secrets Manager; injetados no container pelo campo `secrets` da task definition | Nenhum segredo em variável de ambiente em texto, no repositório ou no GitHub; o state (S3 criptografado, acesso restrito) contém as senhas, aceito | y |
| Migrations em produção | O Host ganha o modo `migrate` (argumento de linha de comando): aplica as migrations dos módulos habilitados, cria os tópicos Kafka que faltam e sai; roda como task ECS avulsa antes do deploy dos serviços | Regra F3-07: nada de migration no startup; mesma imagem, sem artefato extra | y |
| Tópicos Kafka | A lista sai do código (tópicos de contrato + `FailureTopics.All` de cada módulo), 3 partições, fator de replicação 1 | Uma fonte da verdade; o broker é único | y |
| Kafka efêmero | Se o container do Kafka reiniciar, os tópicos somem; o CD recria rodando o `migrate` a cada deploy, e o `up` do script também | Persistir exigiria EFS; o custo e a complexidade não pagam numa demo | y |
| Imagem base | `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` (sem shell, usuário `app` não-root) e `sdk:10.0` no estágio de build, ambas com tag de versão fixa | Imagem enxuta e não-root por padrão | y |
| Limite de tamanho da imagem | ≤ 250 MB descomprimida, medido pelo sensor | Margem sobre o runtime chiseled; o sensor pega regressão (ex.: imagem SDK no runtime) | y |
| Health check | Só o target group do ALB checa o Host (`GET /health`); os containers chiseled não têm shell para `HEALTHCHECK` | Sem binário extra na imagem | y |
| Orçamento | `aws_budgets_budget` mensal de `var.monthly_budget_usd` (padrão US$ 30) com alertas por e-mail em 50%, 80% e 100% do real e 100% do previsto | F3-01; valor cobre a demo ligada algumas horas por dia | y |
| MFA e usuário não-root | Passos manuais documentados em `docs/aws-setup.md`; Terraform não gerencia o root | Não dá para automatizar sem já estar logado como root | y |
| OIDC do GitHub | Papel `gateway-deploy` com trust só para `repo:portillodev1/payments:ref:refs/heads/main` (e environment `demo`); permissões restritas aos recursos do projeto | Sem access key; PR de fork não assume o papel | y |
| CD sem AWS configurada | O job de deploy é pulado quando a variável `AWS_DEPLOY_ROLE_ARN` do repositório não existe | Merge na `main` não pode falhar antes do primeiro bootstrap | y |
| Tag da imagem | SHA do commit; ECR imutável; lifecycle mantém as 10 últimas | Rastreia o deploy até o commit; rollback = redeploy de SHA antigo | y |
| Desligar o ambiente | `scripts/aws-env.sh down` zera o `desired_count` de todos os serviços ECS e para o RDS; `up` faz o inverso e roda o `migrate`; `status` mostra o estado | O ALB continua cobrando (~US$ 0,55/dia), aceito; a AWS religa o RDS sozinha após 7 dias, documentado | y |
| Logs | CloudWatch Logs, um log group por serviço, retenção 7 dias | Custo baixo; observabilidade real é a fase 4 | y |
| Valores de configuração no git | `appsettings*.json` versionados só com chaves de conexão/segredo vazias; valores locais num `git stash`; um teste no gate `quick` garante | Regra do dono (2026-12-02); os testes já passam toda a config por `UseSetting` | y |
| Ferramentas de lint locais | Terraform, tflint, actionlint, hadolint e shellcheck rodam via imagem Docker com tag fixa no gate `infra`; nada é instalado na máquina | O repo não depende de instalar CLI; o CI usa as mesmas imagens | y |

**Dimensions sweep:** validação de entrada → MIG-05 (argumento desconhecido), OPS-05 (subcomando inválido); falha parcial → MIG-04, CD-05, CD-06; idempotência → MIG-03, OPS-03, TFB-03 (state com lock); auth → TFB-05, TFB-06, CD-02, TFC-04, TFC-05, TFD-02; concorrência/ordem → CD-07 (um deploy por vez), CD-04 (migrate antes dos serviços); ciclo de vida/expiração → TFB-04 (lifecycle do ECR), TFC-07 (retenção de logs), OPS-04 (RDS religa em 7 dias); observabilidade → TFC-07, CD-06; falha de dependência externa → CD-05, CD-06, CI-04; integridade de transições → N/A because a fase não altera nenhuma máquina de estados de domínio.

**Open questions:** none - all resolved or logged above.

---

## User Stories

### P1: Conta e orçamento seguros ⭐ MVP

**User Story**: Como dono do projeto, quero um alerta de custo e um guia de conta segura antes de qualquer recurso, para que um erro de configuração não vire uma fatura surpresa.

**Why P1**: F3-01 vem antes de tudo por regra do roadmap (§9).

**Acceptance Criteria**:

1. ACC-01: The bootstrap SHALL declarar um `aws_budgets_budget` mensal de custo com limite `var.monthly_budget_usd` (padrão 30).
2. ACC-02: The budget SHALL notificar `var.alert_email` em 50%, 80% e 100% do gasto real e em 100% do gasto previsto.
3. ACC-03: The repositório SHALL ter `docs/aws-setup.md` com, nesta ordem: ativar MFA no root, criar um usuário IAM Identity Center (ou IAM) administrador com MFA, aplicar `infra/terraform/bootstrap` com esse usuário, e configurar `AWS_DEPLOY_ROLE_ARN` no GitHub.
4. ACC-04: IF `var.alert_email` não for um e-mail válido THEN o `terraform validate`/`plan` do bootstrap SHALL falhar com mensagem de validação.

**Independent Test**: `terraform test` do bootstrap com provider mockado afirma o budget, os 4 avisos e a validação do e-mail.

---

### P1: Imagens de container ⭐ MVP

**User Story**: Como operador, quero imagens enxutas e não-root do Host e do Simulator, para rodar o gateway igual em qualquer lugar.

**Why P1**: Tudo na AWS roda a partir delas (F3-02).

**Acceptance Criteria**:

1. IMG-01: The repositório SHALL ter um Dockerfile multi-stage para `Gateway.Host` e outro para `Acquirer.Simulator`, com estágio de build no SDK 10 e runtime `aspnet` chiseled, ambos com tag de versão fixa.
2. IMG-02: The imagem final SHALL rodar com usuário não-root (o `Config.User` da imagem não é vazio, `root` nem `0`).
3. IMG-03: The imagem final SHALL ter no máximo 250 MB descomprimida.
4. IMG-04: WHEN o container do Host sobe com Postgres, Kafka e Redis acessíveis THEN `GET /health` na porta 8080 SHALL responder `200`.
5. IMG-05: WHEN o container do Simulator sobe THEN `POST /authorizations` com `tok_approved` na porta 8080 SHALL responder `200` com status aprovado.
6. IMG-06: The build context SHALL excluir `bin/`, `obj/`, `.git/`, `.specs/` e `tests/` via `.dockerignore`.

**Independent Test**: o gate `scripts/verify.sh infra` constrói as duas imagens e afirma usuário, tamanho e as respostas IMG-04/IMG-05.

---

### P1: Decisão do Kafka registrada ⭐ MVP

**User Story**: Como revisor do portfólio, quero ler por que o Kafka roda num container e não no MSK, para entender o trade-off de custo.

**Why P1**: F3-03 decide a forma da camada de dados.

**Acceptance Criteria**:

1. ADR-01: The repositório SHALL ter `docs/adr/0001-kafka-na-aws.md` com contexto, opções (MSK Serverless, MSK provisionado, Kafka no ECS), custo mensal estimado de cada uma com a fonte e a data da consulta, decisão e consequências.
2. ADR-02: The `.specs/STATE.md` SHALL registrar a decisão como `AD-008` apontando para o ADR.

**Independent Test**: leitura do ADR; os valores citados têm fonte e data.

---

### P1: Terraform base (state, ECR, OIDC, rede) ⭐ MVP

**User Story**: Como operador, quero o state remoto, os repositórios de imagem, o papel de deploy e a rede descritos em código, para recriar o ambiente do zero.

**Why P1**: F3-04 é a fundação dos outros módulos.

**Acceptance Criteria**:

1. TFB-01: The bootstrap SHALL criar um bucket S3 de state com versionamento, criptografia SSE e bloqueio total de acesso público.
2. TFB-02: The raiz `env` SHALL usar backend S3 nesse bucket com `use_lockfile = true`.
3. TFB-03: The bootstrap SHALL criar os repositórios ECR `gateway-host` e `acquirer-simulator` com tags imutáveis e scan on push.
4. TFB-04: The ECR SHALL ter lifecycle policy que mantém só as 10 imagens mais recentes.
5. TFB-05: The bootstrap SHALL criar o OIDC provider `token.actions.githubusercontent.com` e o papel `gateway-deploy`, cuja trust policy só aceita `sub` igual a `repo:portillodev1/payments:ref:refs/heads/main` ou `repo:portillodev1/payments:environment:demo` e `aud` igual a `sts.amazonaws.com`.
6. TFB-06: The papel `gateway-deploy` SHALL NOT ter `AdministratorAccess` nem política com `"Action": "*"` e `"Resource": "*"` juntos.
7. TFB-07: The raiz `env` SHALL criar uma VPC com 2 subnets públicas e 2 privadas em 2 AZs distintas e um Internet Gateway.
8. TFB-08: The raiz `env` SHALL NOT declarar nenhum `aws_nat_gateway`.
9. TFB-09: The subnets privadas SHALL NOT ter rota para o Internet Gateway.

**Independent Test**: `terraform test` com provider mockado nas duas raízes afirma cada critério; `terraform validate` passa.

---

### P1: Terraform dados ⭐ MVP

**User Story**: Como operador, quero Postgres, Redis e Kafka provisionados de forma barata e fechada, para o gateway ter suas dependências na nuvem.

**Why P1**: F3-05; sem dados o Host não sobe.

**Acceptance Criteria**:

1. TFD-01: The raiz `env` SHALL criar um RDS PostgreSQL 17 `db.t4g.micro`, 20 GB gp3, com armazenamento criptografado, nas subnets privadas.
2. TFD-02: The RDS SHALL ter `publicly_accessible = false` e aceitar a porta 5432 só dos security groups do Host e da task de migrate.
3. TFD-03: The raiz `env` SHALL criar um serviço ECS Fargate de Kafka (um broker KRaft, `apache/kafka` com a mesma versão do `docker-compose.yml`) registrado no Cloud Map como `kafka.<namespace>`.
4. TFD-04: The Kafka SHALL aceitar a porta 9092 só dos security groups do Host e da task de migrate.
5. TFD-05: The raiz `env` SHALL criar um serviço ECS Fargate de Redis (mesma versão do compose) registrado como `redis.<namespace>`, aceitando a porta 6379 só do security group do Host.
6. TFD-06: The Kafka SHALL anunciar o listener pelo nome do Cloud Map, para que clientes de outras tasks consigam conectar.

**Independent Test**: `terraform test` afirma tipo, versão, acesso público e regras de entrada; o apply real fica com o dono.

---

### P1: Terraform compute ⭐ MVP

**User Story**: Como lojista, quero uma URL pública da API, para usar o gateway sem rodar nada na minha máquina.

**Why P1**: É o marco da fase (F3-06).

**Acceptance Criteria**:

1. TFC-01: The raiz `env` SHALL criar um cluster ECS e serviços Fargate para o Host e o Simulator, usando as imagens do ECR na tag `var.image_tag`.
2. TFC-02: The raiz `env` SHALL criar um ALB público com listener HTTP 80 encaminhando para o Host na porta 8080, com health check em `/health`.
3. TFC-03: The ALB SHALL aceitar a porta 80 só de `var.allowed_cidrs`.
4. TFC-04: The Host SHALL receber `ConnectionStrings__Gateway` e `Admin__ApiKey` do Secrets Manager pelo campo `secrets` da task definition, nunca pelo campo `environment`.
5. TFC-05: The execution role das tasks SHALL ter `secretsmanager:GetSecretValue` só nos ARNs desses segredos.
6. TFC-06: The Host SHALL rodar com `Database__MigrateOnStartup` igual a `false` e `Modules__Enabled` com `Payments` e `Processing`.
7. TFC-07: Cada serviço SHALL enviar logs para um log group próprio no CloudWatch com retenção de 7 dias.
8. TFC-08: The Simulator SHALL ser alcançável pelo Host em `http://simulator.<namespace>:8080` e SHALL NOT ter entrada pública.
9. TFC-09: The raiz `env` SHALL expor como output a URL do ALB.

**Independent Test**: `terraform test` afirma listener, health check, origem dos segredos, política da execution role, variáveis do Host e retenção de logs.

---

### P1: Migrations como task separada ⭐ MVP

**User Story**: Como operador, quero aplicar migrations e criar tópicos num passo explícito antes do deploy, para que várias réplicas nunca migrem o banco ao mesmo tempo.

**Why P1**: F3-07.

**Acceptance Criteria**:

1. MIG-01: WHEN o Host é iniciado com o argumento `migrate` THEN ele SHALL aplicar as migrations pendentes de cada módulo habilitado e sair com código 0, sem abrir porta HTTP nem iniciar consumers.
2. MIG-02: WHEN o Host é iniciado com o argumento `migrate` THEN ele SHALL criar, com 3 partições e fator de replicação 1, cada tópico de contrato e cada tópico de `FailureTopics.All` dos módulos habilitados que ainda não existir.
3. MIG-03: WHEN o `migrate` roda de novo sem mudanças THEN ele SHALL sair com código 0 sem alterar banco nem tópicos.
4. MIG-04: IF o banco ou o Kafka estiver inacessível durante o `migrate` THEN o Host SHALL sair com código diferente de 0 e logar o erro.
5. MIG-05: IF o Host receber um primeiro argumento que não seja `migrate` nem uma opção de configuração (`--chave=valor`) THEN ele SHALL sair com código 2 e logar os modos aceitos.
6. MIG-06: The raiz `env` SHALL declarar a task definition `gateway-migrate` com a imagem do Host e o comando `migrate`.

**Independent Test**: teste de integração com Testcontainers roda o modo `migrate` contra Postgres e Kafka vazios e afirma tabelas, tópicos e código de saída; repete e afirma idempotência; aponta para Kafka inexistente e afirma saída ≠ 0.

---

### P1: CI no GitHub Actions ⭐ MVP

**User Story**: Como dono do projeto, quero que todo PR rode os mesmos gates que eu rodo localmente, para não depender de disciplina manual.

**Why P1**: F3-08.

**Acceptance Criteria**:

1. CI-01: WHEN um PR é aberto ou atualizado contra a `main`, ou há push na `main`, THEN o workflow de CI SHALL rodar `scripts/verify.sh full` e `scripts/verify.sh infra`.
2. CI-02: The workflow de CI SHALL falhar se `dotnet list package --vulnerable --include-transitive` encontrar pacote vulnerável.
3. CI-03: The workflow SHALL fixar cada action de terceiros por SHA de commit e declarar `permissions: contents: read` no nível do workflow.
4. CI-04: IF qualquer passo falhar THEN o workflow SHALL terminar com falha e o check do PR SHALL ficar vermelho.
5. CI-05: WHEN um novo push chega no mesmo PR THEN a execução anterior do CI desse PR SHALL ser cancelada.

**Independent Test**: `actionlint` passa no gate `infra`; o primeiro PR da branch mostra o check rodando.

---

### P1: CD com OIDC ⭐ MVP

**User Story**: Como dono do projeto, quero que um merge na `main` publique a versão nova sozinho e sem chave de acesso guardada, para o ambiente sempre refletir a `main`.

**Why P1**: F3-09.

**Acceptance Criteria**:

1. CD-01: WHEN o CI passa num push na `main` e a variável `AWS_DEPLOY_ROLE_ARN` existe THEN o workflow de CD SHALL construir e publicar as duas imagens no ECR com a tag igual ao SHA do commit.
2. CD-02: The CD SHALL autenticar na AWS só por OIDC (`id-token: write` + `aws-actions/configure-aws-credentials` com `role-to-assume`), sem secret de access key.
3. CD-03: WHEN as imagens são publicadas THEN o CD SHALL rodar `terraform apply` na raiz `env` com `image_tag` = SHA.
4. CD-04: WHEN o apply termina THEN o CD SHALL rodar a task `gateway-migrate` e esperar ela terminar antes de aguardar os serviços ficarem estáveis.
5. CD-05: IF a task de migrate terminar com código diferente de 0 THEN o CD SHALL falhar sem marcar o deploy como concluído.
6. CD-06: WHEN os serviços estão estáveis THEN o CD SHALL chamar `GET /health` na URL do ALB e falhar se não receber `200` em até 5 tentativas com 10 s de intervalo.
7. CD-07: The CD SHALL rodar no máximo uma execução por vez (`concurrency` sem cancelamento da execução em andamento).
8. CD-08: WHERE `AWS_DEPLOY_ROLE_ARN` não está configurada the CD SHALL pular o deploy sem falhar o workflow.

**Independent Test**: `actionlint` passa; a lógica de skip e a ordem dos passos são conferidas no arquivo; a execução real acontece no primeiro merge após o bootstrap.

---

### P2: Ligar e desligar o ambiente

**User Story**: Como dono do projeto, quero desligar o ambiente fora das demos com um comando, para pagar só o que uso.

**Why P2**: Economia importante, mas o ambiente funciona sem isso (F3-10).

**Acceptance Criteria**:

1. OPS-01: WHEN `scripts/aws-env.sh down` roda THEN o script SHALL definir `desired_count = 0` em todos os serviços ECS do cluster e parar a instância RDS.
2. OPS-02: WHEN `scripts/aws-env.sh up` roda THEN o script SHALL iniciar o RDS, esperar `available`, subir Kafka e Redis, rodar a task `gateway-migrate`, e então subir Simulator e Host com `desired_count = 1`.
3. OPS-03: WHEN `up` ou `down` roda com o ambiente já no estado pedido THEN o script SHALL sair com código 0 sem erro.
4. OPS-04: WHEN `scripts/aws-env.sh status` roda THEN o script SHALL imprimir o `desired_count`/`running_count` de cada serviço, o estado do RDS e a URL do ALB.
5. OPS-05: IF o subcomando for diferente de `up`, `down` ou `status` THEN o script SHALL imprimir o uso e sair com código 2.
6. OPS-06: The script SHALL passar no `shellcheck` do gate `infra`.

**Independent Test**: `shellcheck` + teste do caminho de uso inválido sem AWS; o caminho real é exercitado pelo dono após o apply.

---

### P1: Gate de infraestrutura e documentação ⭐ MVP

**User Story**: Como agente ou dev, quero um sensor local que valide Terraform, workflows, Dockerfiles e scripts, para errar cedo e sem credenciais.

**Why P1**: Sem ele, nada desta fase tem sensor computacional (AGENTS.md: o sensor decide).

**Acceptance Criteria**:

1. GATE-01: WHEN `scripts/verify.sh infra` roda com Docker ativo THEN ele SHALL executar, via imagens Docker com tag fixa, `terraform fmt -check`, `terraform validate` e `terraform test` nas duas raízes, `tflint`, `actionlint`, `hadolint` nos Dockerfiles e `shellcheck` em `scripts/*.sh`, e as checagens IMG-02..IMG-05.
2. GATE-02: IF algum desses passos falhar THEN o gate SHALL sair com código ≠ 0 e uma linha `FAIL [infra:<passo>] <o que fazer>`.
3. GATE-03: IF o Docker não estiver rodando THEN o gate `infra` SHALL falhar com a mesma mensagem do gate `full`.
4. GATE-04: The `AGENTS.md`, o `HARNESS.md` e o `README.md` SHALL documentar o gate `infra`, a estrutura `infra/terraform` e como fazer o primeiro deploy.

**Independent Test**: rodar `scripts/verify.sh infra` com uma violação plantada em cada ferramenta e ver o `FAIL` correspondente.

---

### P1: Configuração sem valores no repositório ⭐ MVP

**User Story**: Como dono do projeto, quero que nenhum `appsettings*.json` commitado carregue endereço, credencial ou chave, para que configuração de ambiente nunca entre no histórico do git.

**Why P1**: Regra do dono (2026-12-02); o `appsettings.Development.json` do Host hoje viola a regra.

**Acceptance Criteria**:

1. CFG-01: The `appsettings*.json` versionados SHALL ter valor vazio (`""`) em toda chave sob `ConnectionStrings` e em toda chave cujo nome termine em `BootstrapServers`, `ConnectionString`, `ApiKey`, `BaseUrl`, `Password` ou `Secret`.
2. CFG-02: IF um `appsettings*.json` versionado tiver valor não vazio numa dessas chaves THEN o gate `quick` SHALL falhar citando o arquivo e o caminho da chave.
3. CFG-03: The `README.md` SHALL documentar como rodar localmente com os valores num `git stash` aplicado só na árvore de trabalho, sem commitar.

**Independent Test**: plantar um valor em `ConnectionStrings:Gateway` e ver o teste do gate `quick` falhar com arquivo e chave; limpar e ver passar.

---

## Edge Cases

- IF o `migrate` rodar com o tópico já existente com outro número de partições THEN o Host SHALL manter o tópico como está e logar warning (MIG-03 cobre a idempotência; não reparticionamos).
- IF o CD rodar enquanto o ambiente está desligado (`down`) THEN o apply reaplica o `desired_count` do Terraform (1), religando os serviços; o RDS parado faz o migrate falhar (CD-05). Documentado em `docs/aws-setup.md`.
- IF o PR vier de um fork THEN o CI SHALL rodar sem acesso a nenhum secret e o CD não roda (trust só para a `main`, TFB-05).

---

## Requirement Traceability

| Requirement ID | Story | Phase | Status |
| -------------- | ----- | ----- | ------ |
| ACC-01 | P1: Conta e orçamento | - | Pending |
| ACC-02 | P1: Conta e orçamento | - | Pending |
| ACC-03 | P1: Conta e orçamento | - | Pending |
| ACC-04 | P1: Conta e orçamento | - | Pending |
| IMG-01 | P1: Imagens | - | Pending |
| IMG-02 | P1: Imagens | - | Pending |
| IMG-03 | P1: Imagens | - | Pending |
| IMG-04 | P1: Imagens | - | Pending |
| IMG-05 | P1: Imagens | - | Pending |
| IMG-06 | P1: Imagens | - | Pending |
| ADR-01 | P1: Decisão do Kafka | - | Pending |
| ADR-02 | P1: Decisão do Kafka | - | Pending |
| TFB-01 | P1: Terraform base | - | Pending |
| TFB-02 | P1: Terraform base | - | Pending |
| TFB-03 | P1: Terraform base | - | Pending |
| TFB-04 | P1: Terraform base | - | Pending |
| TFB-05 | P1: Terraform base | - | Pending |
| TFB-06 | P1: Terraform base | - | Pending |
| TFB-07 | P1: Terraform base | - | Pending |
| TFB-08 | P1: Terraform base | - | Pending |
| TFB-09 | P1: Terraform base | - | Pending |
| TFD-01 | P1: Terraform dados | - | Pending |
| TFD-02 | P1: Terraform dados | - | Pending |
| TFD-03 | P1: Terraform dados | - | Pending |
| TFD-04 | P1: Terraform dados | - | Pending |
| TFD-05 | P1: Terraform dados | - | Pending |
| TFD-06 | P1: Terraform dados | - | Pending |
| TFC-01 | P1: Terraform compute | - | Pending |
| TFC-02 | P1: Terraform compute | - | Pending |
| TFC-03 | P1: Terraform compute | - | Pending |
| TFC-04 | P1: Terraform compute | - | Pending |
| TFC-05 | P1: Terraform compute | - | Pending |
| TFC-06 | P1: Terraform compute | - | Pending |
| TFC-07 | P1: Terraform compute | - | Pending |
| TFC-08 | P1: Terraform compute | - | Pending |
| TFC-09 | P1: Terraform compute | - | Pending |
| MIG-01 | P1: Migrations | - | Pending |
| MIG-02 | P1: Migrations | - | Pending |
| MIG-03 | P1: Migrations | - | Pending |
| MIG-04 | P1: Migrations | - | Pending |
| MIG-05 | P1: Migrations | - | Pending |
| MIG-06 | P1: Migrations | - | Pending |
| CI-01 | P1: CI | - | Pending |
| CI-02 | P1: CI | - | Pending |
| CI-03 | P1: CI | - | Pending |
| CI-04 | P1: CI | - | Pending |
| CI-05 | P1: CI | - | Pending |
| CD-01 | P1: CD | - | Pending |
| CD-02 | P1: CD | - | Pending |
| CD-03 | P1: CD | - | Pending |
| CD-04 | P1: CD | - | Pending |
| CD-05 | P1: CD | - | Pending |
| CD-06 | P1: CD | - | Pending |
| CD-07 | P1: CD | - | Pending |
| CD-08 | P1: CD | - | Pending |
| OPS-01 | P2: Ligar/desligar | - | Pending |
| OPS-02 | P2: Ligar/desligar | - | Pending |
| OPS-03 | P2: Ligar/desligar | - | Pending |
| OPS-04 | P2: Ligar/desligar | - | Pending |
| OPS-05 | P2: Ligar/desligar | - | Pending |
| OPS-06 | P2: Ligar/desligar | - | Pending |
| GATE-01 | P1: Gate e docs | - | Pending |
| GATE-02 | P1: Gate e docs | - | Pending |
| GATE-03 | P1: Gate e docs | - | Pending |
| GATE-04 | P1: Gate e docs | - | Pending |
| CFG-01 | P1: Configuração sem valores | - | Pending |
| CFG-02 | P1: Configuração sem valores | - | Pending |
| CFG-03 | P1: Configuração sem valores | - | Pending |

**Coverage:** 68 total, 0 mapped to tasks, 68 unmapped ⚠️ (mapeamento na fase Tasks).

---

## Success Criteria

- [ ] `scripts/verify.sh quick`, `full` e `infra` saem com 0 a partir de um clone limpo com Docker rodando.
- [ ] O primeiro PR da `feat/fase-3` mostra o check de CI verde no GitHub.
- [ ] `terraform test` passa nas duas raízes sem credenciais da AWS.
- [ ] Seguindo `docs/aws-setup.md`, o dono consegue fazer o primeiro deploy sem editar nenhum arquivo do repositório.
