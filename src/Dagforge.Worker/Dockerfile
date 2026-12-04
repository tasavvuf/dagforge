# syntax=docker/dockerfile:1

# ---- build -----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props ./
COPY src/Dagforge.Contracts/Dagforge.Contracts.csproj src/Dagforge.Contracts/
COPY src/Dagforge.Worker/Dagforge.Worker.csproj src/Dagforge.Worker/
RUN dotnet restore src/Dagforge.Worker/Dagforge.Worker.csproj

COPY src/ src/
RUN dotnet publish src/Dagforge.Worker/Dagforge.Worker.csproj \
    --configuration Release \
    --output /app/publish \
    --no-restore \
    /p:UseAppHost=false

# ---- runtime ---------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/runtime:9.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

ENV DOTNET_ENVIRONMENT=Production

USER $APP_UID
ENTRYPOINT ["dotnet", "Dagforge.Worker.dll"]
