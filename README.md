# payments
Gateway de pagamentos orientado a eventos

## Como rodar

Pré-requisitos: .NET SDK 10 e Docker (no macOS, `colima start`).

1. **Infra** (Postgres em `localhost:5433`, Kafka em `localhost:9092`, tópicos e Kafka UI):
   ```bash
   scripts/infra-up.sh
   ```
2. **Adquirente simulado** (`http://localhost:5100`), num terminal:
   ```bash
   dotnet run --project src/Acquirer.Simulator
   ```
3. **Gateway** (`http://localhost:5167`, ambiente Development, aplica as migrations no startup), em outro terminal:
   ```bash
   dotnet run --project src/Gateway.Host
   ```
4. **Testar o fluxo:** abra `requests.http` (VS Code REST Client ou Rider) e rode os cenários aprovado,
   recusado, valor inválido e id inexistente. Ou pelo terminal:
   ```bash
   curl -si http://localhost:5167/payments -H 'Content-Type: application/json' \
     -d '{"merchantId":"loja-123","amountInCents":15990,"currency":"BRL","cardToken":"tok_approved"}'
   curl -s http://localhost:5167/payments/<id>   # Pending → Authorized em poucos segundos
   ```
5. **OpenAPI:** http://localhost:5167/openapi/v1.json
6. **Kafka UI:** http://localhost:8080 (tópicos `payments.payment-requested.v1`,
   `processing.payment-authorized.v1` e `processing.payment-declined.v1`).

Tokens do adquirente: `tok_approved` (aprova), `tok_declined` (recusa por `insufficient_funds`),
`tok_slow` (aprova depois de 8 s), `tok_error` (503) e qualquer outro (recusa por `invalid_card`).

Para parar a infra: `docker compose down` (acrescente `-v` para apagar os dados).

## Verificação

```bash
scripts/verify.sh quick   # build, formatação, testes de domínio, arquitetura e simulador
scripts/verify.sh full    # + testes de integração com Testcontainers (exige Docker)
```
