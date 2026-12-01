using IntegrationTests.Infrastructure;
using Npgsql;

namespace IntegrationTests.Payments;

[Collection(IntegrationCollection.Name)]
public sealed class PaymentsPersistenceTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Host_cria_as_tabelas_e_o_historico_de_migrations_no_schema_payments()
    {
        _ = fixture.Gateway.Services;   // sobe o Host: migrations aplicadas no startup

        var tables = await TablesAsync("gateway");

        Assert.Contains("payments.payments", tables);
        Assert.Contains("payments.outbox_messages", tables);
        Assert.Contains("payments.__EFMigrationsHistory", tables);
        Assert.DoesNotContain("public.__EFMigrationsHistory", tables);
    }

    private async Task<List<string>> TablesAsync(string database)
    {
        await using var conn = new NpgsqlConnection(fixture.ConnectionString(database));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE'", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var tables = new List<string>();
        while (await reader.ReadAsync())
            tables.Add(reader.GetString(0));
        return tables;
    }
}
