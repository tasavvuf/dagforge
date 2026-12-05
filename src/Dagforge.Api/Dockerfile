# syntax=docker/dockerfile:1

# ---- web build --------------------------------------------------------------
# Build the React dashboard into the API's wwwroot so dotnet publish ships it.
FROM node:22-alpine AS web
WORKDIR /src
COPY frontend/package.json frontend/package-lock.json ./frontend/
RUN cd frontend && npm ci
COPY frontend/ ./frontend/
RUN cd frontend && npm run build

# ---- build -----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

# Restore against the project files only so a source edit does not invalidate
# the NuGet layer.
COPY global.json Directory.Build.props ./
COPY src/Dagforge.Domain/Dagforge.Domain.csproj src/Dagforge.Domain/
COPY src/Dagforge.Application/Dagforge.Application.csproj src/Dagforge.Application/
COPY src/Dagforge.Infrastructure/Dagforge.Infrastructure.csproj src/Dagforge.Infrastructure/
COPY src/Dagforge.Contracts/Dagforge.Contracts.csproj src/Dagforge.Contracts/
COPY src/Dagforge.Api/Dagforge.Api.csproj src/Dagforge.Api/
RUN dotnet restore src/Dagforge.Api/Dagforge.Api.csproj

COPY src/ src/
COPY --from=web /src/src/Dagforge.Api/wwwroot src/Dagforge.Api/wwwroot
RUN dotnet publish src/Dagforge.Api/Dagforge.Api.csproj \
    --configuration Release \
    --output /app/publish \
    --no-restore \
    /p:UseAppHost=false

# ---- runtime ---------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

# Kestrel binds 5050 (HTTP/1 SignalR + REST + static UI) and 5051 (HTTP/2 gRPC).
EXPOSE 5050 5051
ENV ASPNETCORE_ENVIRONMENT=Production

# The .NET 8+ base images define APP_UID for the non-root app user.
USER $APP_UID
ENTRYPOINT ["dotnet", "Dagforge.Api.dll"]
