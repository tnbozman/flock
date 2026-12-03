# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig Flock.slnx ./
COPY src/ src/
RUN dotnet restore src/Flock.Host/Flock.Host.csproj
ARG VERSION=0.0.0-dev
RUN dotnet publish src/Flock.Host/Flock.Host.csproj -c Release -o /out --no-restore \
    -p:Version=${VERSION} -p:TreatWarningsAsErrors=true

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Flock.Host.dll"]
