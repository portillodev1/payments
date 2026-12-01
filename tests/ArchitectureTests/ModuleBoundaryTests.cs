using System.Reflection;
using NetArchTest.Rules;

namespace ArchitectureTests;

// Cada teste verifica um invariante 🧪 de rules/architecture.md.
public class ModuleBoundaryTests
{
    private static readonly string[] Layers = ["Contracts", "Domain", "Application", "Infrastructure", "Module"];
    private static readonly string[] InternalLayers = ["Domain", "Application", "Infrastructure", "Module"];
    private static readonly string[] Modules = ["Payments", "Processing"];

    public static TheoryData<string, string> CrossModulePairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var source in Modules)
            foreach (var target in Modules.Where(m => m != source))
                foreach (var layer in Layers)
                    data.Add($"{source}.{layer}", target);
        return data;
    }

    [Theory]
    [MemberData(nameof(CrossModulePairs))]
    public void Modulo_so_conhece_Contracts_de_outro_modulo(string sourceAssembly, string otherModule)
    {
        var forbidden = InternalLayers.Select(l => $"{otherModule}.{l}").ToArray();

        var result = Types.InAssembly(Load(sourceAssembly))
            .ShouldNot().HaveDependencyOnAny(forbidden)
            .GetResult();

        AssertSuccess(result, $"{sourceAssembly} não pode depender de {string.Join(", ", forbidden)}");
    }

    [Theory]
    [InlineData("Payments.Domain")]
    [InlineData("Processing.Domain")]
    public void Domain_nao_depende_de_infraestrutura(string domainAssembly)
    {
        var result = Types.InAssembly(Load(domainAssembly))
            .ShouldNot().HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore", "Confluent.Kafka", "Microsoft.AspNetCore",
                "Npgsql", "BuildingBlocks", "System.Net.Http")
            .GetResult();

        AssertSuccess(result, $"{domainAssembly} deve ser puro (sem EF, Kafka, ASP.NET, HTTP ou BuildingBlocks)");
    }

    [Theory]
    [InlineData("Payments.Contracts")]
    [InlineData("Processing.Contracts")]
    public void Contracts_so_dependem_de_Abstractions(string contractsAssembly)
    {
        var result = Types.InAssembly(Load(contractsAssembly))
            .ShouldNot().HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore", "Confluent.Kafka", "Microsoft.AspNetCore",
                "BuildingBlocks.Messaging", "BuildingBlocks.Persistence",
                "Payments.Domain", "Payments.Application", "Processing.Domain", "Processing.Application")
            .GetResult();

        AssertSuccess(result, $"{contractsAssembly} só pode depender de BuildingBlocks.Abstractions");
    }

    [Theory]
    [InlineData("BuildingBlocks.Abstractions")]
    [InlineData("BuildingBlocks.Messaging")]
    [InlineData("BuildingBlocks.Persistence")]
    public void BuildingBlocks_nao_dependem_de_modulos(string buildingBlock)
    {
        var result = Types.InAssembly(Load(buildingBlock))
            .ShouldNot().HaveDependencyOnAny(Modules)
            .GetResult();

        AssertSuccess(result, $"{buildingBlock} não pode depender de nenhum módulo");
    }

    private static Assembly Load(string name) => Assembly.Load(name);

    private static void AssertSuccess(TestResult result, string rule)
    {
        var offenders = result.FailingTypeNames ?? [];
        Assert.True(result.IsSuccessful, $"{rule}. Tipos que violam: {string.Join(", ", offenders)}");
    }
}
