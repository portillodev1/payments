# ADR 0001 — Kafka na AWS: um broker KRaft no ECS Fargate

- **Status:** aceito
- **Data:** 2026-12-02
- **Decisão no STATE:** AD-008
- **Fase:** 3 (nuvem), F3-03

## Contexto

O gateway depende do Kafka: outbox, consumers, retry topics e DLQ (AD-005). Na AWS, o ambiente `demo` roda numa conta
pessoal, com orçamento de US$ 30/mês (ACC-01), e fica desligado fora das demos (`scripts/aws-env.sh down`). O
volume é de demo: 12 tópicos com 3 partições (36 partições), poucos MB por dia. Não há requisito de alta
disponibilidade (spec, Out of Scope).

Premissas do cálculo: região `us-east-1`, 730 h/mês ligado 24/7, preços on-demand sem free tier e sem impostos.
Tráfego de dados da demo é desprezível e fica de fora.

## Opções

### 1. Amazon MSK Serverless

| Item | Preço | Mês (24/7) |
|---|---|---|
| Cluster-hora | US$ 0,75/h | US$ 547,50 |
| Partição-hora | US$ 0,0015/h × 36 partições | US$ 39,42 |
| Entrada / saída / armazenamento | US$ 0,10/GB, US$ 0,05/GB, US$ 0,10/GB-mês | ~US$ 0 |
| **Total** | | **~US$ 587** |

Fonte: <https://aws.amazon.com/msk/pricing/> (consultado em 2026-12-02).

Zero operação e autenticação IAM, mas a cobrança por cluster-hora sozinha passa 18 vezes o orçamento. Não há como
"pausar" um cluster serverless; só apagando.

### 2. Amazon MSK provisionado (brokers Standard)

| Item | Preço | Mês (24/7) |
|---|---|---|
| Broker `kafka.m7g.large` | US$ 0,204/h × 2 brokers (mínimo de 2 AZs) | US$ 297,84 |
| Armazenamento | US$ 0,10/GB-mês × 2 × 10 GB | US$ 2,00 |
| **Total** | | **~US$ 300** |

Fonte: <https://aws.amazon.com/msk/pricing/> (consultado em 2026-12-02). A página atual não lista o
`kafka.t3.small`; mesmo um broker pequeno exige 2 brokers e cobra armazenamento provisionado com o cluster parado.

Kafka gerenciado com HA real, mas 10 vezes o orçamento, e o cluster não desliga: só apagando e recriando.

### 3. Kafka num container no ECS Fargate (escolhida)

Um broker KRaft (`apache/kafka:4.4.0`, a mesma imagem do `docker-compose.yml`), 0,5 vCPU / 1 GB, ARM64 (Graviton),
numa subnet pública com IP público (sem NAT), descoberto por Cloud Map em `kafka.gateway.local:9092`.

| Item | Preço | Mês (24/7) |
|---|---|---|
| Fargate Linux/ARM vCPU | US$ 0,03237984/vCPU-h × 0,5 | US$ 11,82 |
| Fargate Linux/ARM memória | US$ 0,00356004/GB-h × 1 GB | US$ 2,60 |
| IPv4 público da task | US$ 0,005/h | US$ 3,65 |
| Cloud Map (registro + hosted zone privada, dividida com os outros serviços) | US$ 0,10/recurso-mês + US$ 0,50/zona-mês | US$ 0,60 |
| **Total** | | **~US$ 18,67** |

Ligado 4 h/dia (~120 h/mês), o compute + IP cai para ~US$ 3. Desligado (`desired_count = 0`), custa zero.

Fontes (consultadas em 2026-12-02):
- Fargate: <https://aws.amazon.com/fargate/pricing/> (US$ 0,0000089944 por vCPU-segundo e US$ 0,0000009889 por
  GB-segundo em ARM, `us-east-1`, × 3.600)
- IPv4 público: <https://aws.amazon.com/vpc/pricing/>
- Cloud Map: <https://aws.amazon.com/cloud-map/pricing/>

Para comparação, o NAT Gateway que a rede evita custa US$ 0,045/h (~US$ 32,85/mês) só de hora fixa, segundo o exemplo
da mesma página de preços da VPC.

## Decisão

Rodamos o Kafka como um serviço ECS Fargate com uma task: um broker KRaft (broker + controller no mesmo processo),
fator de replicação 1, auto-criação de tópicos desligada e listener anunciado pelo nome do Cloud Map
(`PLAINTEXT://kafka.gateway.local:9092`). Os tópicos são criados pelo modo `migrate` do Host, que roda a cada deploy
e a cada `scripts/aws-env.sh up`.

## Consequências

- **Custo:** ~US$ 19/mês ligado 24/7, contra ~US$ 300 (MSK provisionado) e ~US$ 587 (MSK Serverless). Cabe no
  orçamento de US$ 30 junto com o resto do ambiente quando ligado só nas demos.
- **Efêmero:** sem volume persistente (EFS custaria e complicaria). Se a task reiniciar, tópicos, mensagens e offsets
  somem. Mitigações: o `migrate` recria os tópicos; a outbox está no Postgres, então eventos ainda não publicados
  não se perdem; a inbox absorve reentrega. Mensagens já publicadas e ainda não consumidas no momento do reinício se
  perdem; aceito para uma demo, nunca para produção.
- **Sem alta disponibilidade:** um broker, uma AZ. Queda da task para o fluxo assíncrono até o ECS subir outra.
- **IPv4 público:** a task tem IP público (para puxar a imagem sem NAT), mas o security group só aceita a porta 9092
  dos security groups do Host e da task de migrate.
- **Operação nossa:** versão, configuração e upgrades do Kafka ficam conosco (mesma imagem do compose local).
- **Caminho de saída:** os clientes só conhecem `Kafka:BootstrapServers`. Trocar por MSK é mudar a variável e
  ativar TLS/IAM no cliente; nenhuma regra de negócio muda.
