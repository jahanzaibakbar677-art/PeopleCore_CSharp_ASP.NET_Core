# syntax=docker/dockerfile:1
# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first (better layer caching).
COPY global.json Directory.Build.props Directory.Packages.props PeopleCore.sln ./
COPY src/PeopleCore.Domain/PeopleCore.Domain.csproj src/PeopleCore.Domain/
COPY src/PeopleCore.Application/PeopleCore.Application.csproj src/PeopleCore.Application/
COPY src/PeopleCore.Infrastructure/PeopleCore.Infrastructure.csproj src/PeopleCore.Infrastructure/
COPY src/PeopleCore.API/PeopleCore.API.csproj src/PeopleCore.API/
RUN dotnet restore src/PeopleCore.API/PeopleCore.API.csproj

COPY src/ src/
RUN dotnet publish src/PeopleCore.API/PeopleCore.API.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true
COPY --from=build /app/publish .
RUN mkdir -p /app/dev-mail && chown $APP_UID /app/dev-mail
EXPOSE 8080
# The official image ships a non-root "app" user (UID 1654).
USER $APP_UID
# Liveness/readiness: GET /health/live and /health/ready (probed by docker compose / orchestrators).
ENTRYPOINT ["dotnet", "PeopleCore.API.dll"]
