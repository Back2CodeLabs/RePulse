# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP_VERSION=0.0.0
WORKDIR /src
COPY Repulse.Api.csproj ./
RUN dotnet restore Repulse.Api.csproj
COPY . .
RUN dotnet publish Repulse.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false /p:Version=${APP_VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
# Données persistantes (utilisateurs, clés de session, historique) : monter un volume sur /app/data
RUN mkdir -p /app/data && chown $APP_UID /app/data
VOLUME /app/data
# Image .NET : utilisateur non-root "app" (UID 1654), écoute sur 8080.
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServerMode=0 \
    DATA_DIR=/app/data
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Repulse.Api.dll"]
