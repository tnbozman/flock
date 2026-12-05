# syntax=docker/dockerfile:1
# The flock agent (docs/flock-agent.md). Build from the repository root:
#   docker build -f agents/Flock.Agent/Dockerfile -t flock-agent .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig ./
COPY agents/Flock.Agent/ agents/Flock.Agent/
RUN dotnet restore agents/Flock.Agent/Flock.Agent.csproj
ARG VERSION=0.0.0-dev
RUN dotnet publish agents/Flock.Agent/Flock.Agent.csproj -c Release -o /out --no-restore \
    -p:Version=${VERSION} -p:TreatWarningsAsErrors=true

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
# The base skills ship in /app/skills. Mount your own folder at /skills: a skill there replaces the base skill
# of the same name, and new names add skills. The agent keeps no state on disk.
COPY --from=build /out .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Agent__Skills__Base=/app/skills \
    Agent__Skills__Custom=/skills
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Flock.Agent.dll"]
