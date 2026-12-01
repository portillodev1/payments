using System.Text.Json;

namespace BuildingBlocks.Messaging;

/// <summary>Serialização única dos eventos de integração: JSON camelCase (padrão Web do System.Text.Json).</summary>
public static class IntegrationEventJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
