# syntax=docker/dockerfile:1

# Single Render image: the API and one worker run side by side so a free web
# service can host the whole control plane. Render routes public traffic to
# $PORT; the worker talks to the API over loopback on 5051 (h2c gRPC).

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
COPY src/Dagforge.Worker/Dagforge.Worker.csproj src/Dagforge.Worker/
RUN dotnet restore src/Dagforge.Api/Dagforge.Api.csproj \
    && dotnet restore src/Dagforge.Worker/Dagforge.Worker.csproj

COPY src/ src/
RUN dotnet publish src/Dagforge.Api/Dagforge.Api.csproj \
        --configuration Release \
        --output /app/api \
        --no-restore \
        /p:UseAppHost=false \
    && dotnet publish src/Dagforge.Worker/Dagforge.Worker.csproj \
        --configuration Release \
        --output /app/worker \
        --no-restore \
        /p:UseAppHost=false

# ---- runtime ---------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app

COPY --from=build /app/api ./api
COPY --from=build /app/worker ./worker
COPY deploy/render/run.sh ./run.sh
RUN chmod +x ./run.sh

# API listens on $PORT (set by Render); gRPC stays on 5051.
EXPOSE 10000
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_ENVIRONMENT=Production \
    DAGFORGE_AUTO_MIGRATE=true

# The .NET 8+ base images define APP_UID for the non-root app user.
USER $APP_UID
ENTRYPOINT ["./run.sh"]
