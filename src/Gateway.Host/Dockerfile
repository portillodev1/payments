# Build: docker build -f src/Gateway.Host/Dockerfile -t gateway-host .   (contexto = raiz do repositório)
FROM mcr.microsoft.com/dotnet/sdk:10.0.402 AS build
WORKDIR /src

# Só os arquivos de projeto primeiro: o restore fica em cache enquanto as dependências não mudam.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/BuildingBlocks/BuildingBlocks.Abstractions/BuildingBlocks.Abstractions.csproj src/BuildingBlocks/BuildingBlocks.Abstractions/
COPY src/BuildingBlocks/BuildingBlocks.Messaging/BuildingBlocks.Messaging.csproj src/BuildingBlocks/BuildingBlocks.Messaging/
COPY src/BuildingBlocks/BuildingBlocks.Persistence/BuildingBlocks.Persistence.csproj src/BuildingBlocks/BuildingBlocks.Persistence/
COPY src/Modules/Payments/Payments.Contracts/Payments.Contracts.csproj src/Modules/Payments/Payments.Contracts/
COPY src/Modules/Payments/Payments.Domain/Payments.Domain.csproj src/Modules/Payments/Payments.Domain/
COPY src/Modules/Payments/Payments.Application/Payments.Application.csproj src/Modules/Payments/Payments.Application/
COPY src/Modules/Payments/Payments.Infrastructure/Payments.Infrastructure.csproj src/Modules/Payments/Payments.Infrastructure/
COPY src/Modules/Payments/Payments.Module/Payments.Module.csproj src/Modules/Payments/Payments.Module/
COPY src/Modules/Processing/Processing.Contracts/Processing.Contracts.csproj src/Modules/Processing/Processing.Contracts/
COPY src/Modules/Processing/Processing.Domain/Processing.Domain.csproj src/Modules/Processing/Processing.Domain/
COPY src/Modules/Processing/Processing.Application/Processing.Application.csproj src/Modules/Processing/Processing.Application/
COPY src/Modules/Processing/Processing.Infrastructure/Processing.Infrastructure.csproj src/Modules/Processing/Processing.Infrastructure/
COPY src/Modules/Processing/Processing.Module/Processing.Module.csproj src/Modules/Processing/Processing.Module/
COPY src/Gateway.Host/Gateway.Host.csproj src/Gateway.Host/
RUN dotnet restore src/Gateway.Host/Gateway.Host.csproj

COPY src/ src/
RUN dotnet publish src/Gateway.Host/Gateway.Host.csproj -c Release -o /app --no-restore

# Runtime chiseled: sem shell nem gerenciador de pacotes; porta 8080 (ASPNETCORE_HTTP_PORTS da imagem).
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled
WORKDIR /app
COPY --from=build /app .
# SPEC_DEVIATION: o design pede "USER app"; usamos o UID numérico do mesmo usuário.
# Reason: o hadolint (DL3066) rejeita usuário não numérico; 1654 é o "app" (APP_UID) da imagem base.
USER 1654
ENTRYPOINT ["dotnet", "Gateway.Host.dll"]
