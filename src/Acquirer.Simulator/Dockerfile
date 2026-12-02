# Build: docker build -f src/Acquirer.Simulator/Dockerfile -t acquirer-simulator .   (contexto = raiz do repositório)
FROM mcr.microsoft.com/dotnet/sdk:10.0.402 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Acquirer.Simulator/Acquirer.Simulator.csproj src/Acquirer.Simulator/
RUN dotnet restore src/Acquirer.Simulator/Acquirer.Simulator.csproj

COPY src/Acquirer.Simulator/ src/Acquirer.Simulator/
RUN dotnet publish src/Acquirer.Simulator/Acquirer.Simulator.csproj -c Release -o /app --no-restore

# Runtime chiseled: sem shell nem gerenciador de pacotes; porta 8080 (ASPNETCORE_HTTP_PORTS da imagem).
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled
WORKDIR /app
COPY --from=build /app .
# SPEC_DEVIATION: o design pede "USER app"; usamos o UID numérico do mesmo usuário.
# Reason: o hadolint (DL3066) rejeita usuário não numérico; 1654 é o "app" (APP_UID) da imagem base.
USER 1654
ENTRYPOINT ["dotnet", "Acquirer.Simulator.dll"]
