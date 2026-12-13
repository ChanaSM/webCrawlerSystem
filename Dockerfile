# Shared by the Crawl API and the Crawl Worker; docker-compose.yml picks the target.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/ src/
RUN dotnet publish src/Crawl.Api/Crawl.Api.csproj -c Release -o /out/api
RUN dotnet publish src/Crawl.Worker/Crawl.Worker.csproj -c Release -o /out/worker

# Debian based: has bash (used by the healthcheck) but no curl or wget. Listens on 8080.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
USER $APP_UID
EXPOSE 8080

FROM runtime AS api
COPY --from=build /out/api .
ENTRYPOINT ["dotnet", "Crawl.Api.dll"]

FROM runtime AS worker
COPY --from=build /out/worker .
ENTRYPOINT ["dotnet", "Crawl.Worker.dll"]
