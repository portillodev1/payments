using IntegrationTests.Infrastructure;
using Npgsql;

namespace IntegrationTests.Processing;

[Collection(IntegrationCollection.Name)]
public sealed class ProcessingPersistenceTests(IntegrationFixture fixture)
{
    // PRC-05
    [Fact]
    public async Task Host_cria_as_tabelas_e_o_historico_de_migrations_no_schema_processing()
    {
        _ = fixture.Gateway.Services;   // sobe o Host: migrations aplicadas no startup

        var tables = await TablesAsync("gateway");

        Assert.Contains("processing.payment_attempts", tables);
        Assert.Contains("processing.outbox_messages", tables);
        Assert.Contains("processing.__EFMigrationsHistory", tables);
        Assert.DoesNotContain("public.__EFMigrationsHistory", tables);
    }

    // FIX-01: tentativa concluída (Approved/Declined com completed_at) é aceita.
    [Theory]
    [InlineData("Approved")]
    [InlineData("Declined")]
    public async Task Banco_aceita_tentativa_concluida(string status)
    {
        _ = fixture.Gateway.Services;

        var error = await InsertAttemptAsync(status, completedAt: DateTimeOffset.UtcNow);

        Assert.Null(error);
    }

    // FIX-01
    [Fact]
    public async Task Banco_rejeita_tentativa_sem_completed_at()
    {
        _ = fixture.Gateway.Services;

        var error = await InsertAttemptAsync("Approved", completedAt: null);

        Assert.Equal(PostgresErrorCodes.NotNullViolation, error?.SqlState);
        Assert.Equal("completed_at", error?.ColumnName);
    }

    // FIX-01
    [Fact]
    public async Task Banco_rejeita_tentativa_com_status_Started()
    {
        _ = fixture.Gateway.Services;

        var error = await InsertAttemptAsync("Started", completedAt: DateTimeOffset.UtcNow);

        Assert.Equal(PostgresErrorCodes.CheckViolation, error?.SqlState);
        Assert.Equal("ck_payment_attempts_status", error?.ConstraintName);
    }

    /// <summary>Insere uma tentativa numa transação desfeita no fim; devolve o erro do Postgres ou null.</summary>
    private async Task<PostgresException?> InsertAttemptAsync(string status, DateTimeOffset? completedAt)
    {
        await using var conn = new NpgsqlConnection(fixture.ConnectionString("gateway"));
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO processing.payment_attempts (id, payment_id, status, started_at, completed_at)
            VALUES (@id, @paymentId, @status, @startedAt, @completedAt)
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("paymentId", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("status", status);
        cmd.Parameters.AddWithValue("startedAt", DateTimeOffset.UtcNow);
        cmd.Parameters.Add(new NpgsqlParameter("completedAt", NpgsqlTypes.NpgsqlDbType.TimestampTz)
        {
            Value = (object?)completedAt ?? DBNull.Value,
        });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
        finally
        {
            await tx.RollbackAsync();
        }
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
