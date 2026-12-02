# Regras de arquitetura

Cada regra é um invariante. As marcadas com 🧪 são verificadas por `tests/ArchitectureTests`.

1. 🧪 Um módulo nunca referencia `Domain`, `Application`, `Infrastructure` ou `Module` de outro módulo. Só `<Outro>.Contracts`.
2. 🧪 `*.Domain` não depende de EF Core, Kafka (Confluent), ASP.NET nem de outro projeto.
3. 🧪 `*.Contracts` só depende de `BuildingBlocks.Abstractions` (para `IIntegrationEvent`). Contém apenas records públicos.
4. 🧪 `BuildingBlocks.*` não depende de nenhum módulo.
5. Tipos de `Application` e `Infrastructure` são `internal` quando não precisam ser vistos fora do módulo (`InternalsVisibleTo` só para testes).
6. Um schema Postgres por módulo (`payments`, `processing`), com a própria `__EFMigrationsHistory`. Sem JOIN entre schemas.
7. Nada é publicado no Kafka fora de uma transação: o evento entra na outbox do módulo no mesmo `SaveChangesAsync` do agregado. Exceção (AD-005): o roteamento de falha do consumer (retry/DLQ) e o reprocess do admin republicam direto no Kafka uma mensagem que já existe, com o mesmo `event-id`; a inbox absorve a duplicata.
8. A chave da mensagem Kafka é sempre o `PaymentId`.
9. Tópicos: `<módulo-dono>.<evento>.v<N>`, criados explicitamente (`auto.create.topics.enable=false`). Falhas de consumo usam os tópicos do módulo consumidor (= consumer group): `<módulo>.retry.1`, `<módulo>.retry.2`, `<módulo>.retry.3` e `<módulo>.dlq`, criados pelo `kafka-init` e pelo fixture de integração.
10. O consumer só confirma o offset depois de processar (com a inbox na mesma transação do handler) ou de rotear a falha: em erro, publica a mensagem no próximo `<módulo>.retry.N` (ou na `<módulo>.dlq` depois do `retry.3`) e confirma. `Seek` + nova tentativa só quando essa publicação falha.
11. Hora vem de `TimeProvider`, nunca de `DateTime.UtcNow`/`DateTimeOffset.UtcNow`.
12. Valores monetários em centavos (`long`). Nunca `double`/`decimal` para dinheiro trafegado.
13. Nunca trafegar dado real de cartão: só tokens simulados (`tok_approved`, `tok_declined`, `tok_slow`, `tok_error`, `tok_flaky`).
