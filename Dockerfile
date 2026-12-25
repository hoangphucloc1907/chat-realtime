# One image for the api, gateway and worker roles, selected by APP_ROLE (ADR-0002).
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props BannedSymbols.txt .editorconfig ./
COPY src/ src/
COPY migrations/ migrations/
RUN --mount=type=cache,target=/root/.nuget/packages \
    CI=true dotnet publish src/ChatCore.Host --configuration Release --output /app && \
    CI=true dotnet publish src/ChatCore.Migrator --configuration Release --output /migrator && \
    cp -r migrations /migrator/migrations

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb
WORKDIR /app
COPY --from=build /app ./
# Run by the deployment with other credentials (role app_migrator), never by the application.
COPY --from=build /migrator /migrator
# Creates no diagnostic socket, so the file system can be read-only.
ENV DOTNET_EnableDiagnostics=0
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ChatCore.Host.dll"]
