using System.Diagnostics;
using System.Text.Json;

namespace ArchitectureTests;

// CFG-01/CFG-02 (AD-009): appsettings*.json versionados não carregam endereço, credencial nem chave.
public class AppSettingsTests
{
    [Theory]
    [InlineData("""{ "ConnectionStrings": { "Gateway": "Host=db" } }""", "ConnectionStrings:Gateway")]
    [InlineData("""{ "ConnectionStrings": { "Outra": "x" } }""", "ConnectionStrings:Outra")]
    [InlineData("""{ "Kafka": { "BootstrapServers": "kafka:9092" } }""", "Kafka:BootstrapServers")]
    [InlineData("""{ "Redis": { "ConnectionString": "redis:6379" } }""", "Redis:ConnectionString")]
    [InlineData("""{ "Admin": { "ApiKey": "dev-admin-key" } }""", "Admin:ApiKey")]
    [InlineData("""{ "Acquirer": { "BaseUrl": "http://localhost:5100" } }""", "Acquirer:BaseUrl")]
    [InlineData("""{ "Smtp": { "Password": "p" } }""", "Smtp:Password")]
    [InlineData("""{ "Jwt": { "ClientSecret": "s" } }""", "Jwt:ClientSecret")]
    public void Chave_de_conexao_ou_segredo_com_valor_e_violacao(string json, string keyPath)
    {
        var violations = AppSettingsScanner.FindViolations("src/X/appsettings.json", json);

        var violation = Assert.Single(violations);
        Assert.Equal($"src/X/appsettings.json: {keyPath} precisa ser \"\" (use git stash para valores locais)", violation);
    }

    [Fact]
    public void Chaves_vazias_e_chaves_fora_da_regra_nao_sao_violacao()
    {
        const string json = """
            {
              "Logging": { "LogLevel": { "Default": "Information" } },
              "AllowedHosts": "*",
              "Modules": { "Enabled": [ "Payments", "Processing" ] },
              "Database": { "MigrateOnStartup": true },
              "ConnectionStrings": { "Gateway": "" },
              "Kafka": { "BootstrapServers": "" },
              "Admin": { "ApiKey": "" }
            }
            """;

        Assert.Empty(AppSettingsScanner.FindViolations("src/X/appsettings.Development.json", json));
    }

    [Fact]
    public void Appsettings_versionados_nao_tem_valores_de_conexao()
    {
        var root = RepositoryRoot();
        var files = TrackedAppSettings(root);
        Assert.NotEmpty(files);

        var violations = files
            .SelectMany(f => AppSettingsScanner.FindViolations(f, File.ReadAllText(Path.Combine(root, f))))
            .ToArray();

        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Gateway.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Gateway.slnx não encontrado acima da saída do teste.");
    }

    private static string[] TrackedAppSettings(string root)
    {
        var psi = new ProcessStartInfo("git", "ls-files *appsettings*.json")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var git = Process.Start(psi) ?? throw new InvalidOperationException("git não iniciou.");
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

internal static class AppSettingsScanner
{
    private static readonly string[] ForbiddenSuffixes =
        ["BootstrapServers", "ConnectionString", "ApiKey", "BaseUrl", "Password", "Secret"];

    public static IReadOnlyList<string> FindViolations(string file, string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var violations = new List<string>();
        Walk(doc.RootElement, path: "", underConnectionStrings: false, file, violations);
        return violations;
    }

    private static void Walk(JsonElement element, string path, bool underConnectionStrings, string file, List<string> violations)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var childPath = path.Length == 0 ? property.Name : $"{path}:{property.Name}";
                    var forbidden = underConnectionStrings
                        || ForbiddenSuffixes.Any(s => property.Name.EndsWith(s, StringComparison.OrdinalIgnoreCase));
                    if (forbidden && HasValue(property.Value))
                        violations.Add($"{file}: {childPath} precisa ser \"\" (use git stash para valores locais)");
                    else
                        Walk(property.Value, childPath,
                            underConnectionStrings || property.Name.Equals("ConnectionStrings", StringComparison.OrdinalIgnoreCase),
                            file, violations);
                }
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                    Walk(item, $"{path}:{index++}", underConnectionStrings, file, violations);
                break;
        }
    }

    private static bool HasValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.Length > 0,
        JsonValueKind.Null => false,
        JsonValueKind.Object or JsonValueKind.Array => false,
        _ => true,
    };
}
