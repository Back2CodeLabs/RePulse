# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Repulse.Api.csproj ./
RUN dotnet restore Repulse.Api.csproj
COPY . .
RUN dotnet publish Repulse.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
# Image .NET : utilisateur non-root "app" (UID 1654), écoute sur 8080.
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServerMode=0
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Repulse.Api.dll"]
