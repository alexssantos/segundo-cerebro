FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY nuget.config ./
COPY src/ObsidianRag.Server/ObsidianRag.Server.csproj src/ObsidianRag.Server/
RUN dotnet restore src/ObsidianRag.Server/ObsidianRag.Server.csproj
COPY src/ src/
RUN dotnet publish src/ObsidianRag.Server/ObsidianRag.Server.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends git ca-certificates \
    && rm -rf /var/lib/apt/lists/* \
    && git config --system --add safe.directory '*'
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Vault__LocalPath=/data/vault
EXPOSE 8080
# Runs as root so it can write to the Railway volume mounted at /data.
ENTRYPOINT ["dotnet", "ObsidianRag.Server.dll"]
