FROM node:24.23.0-trixie-slim@sha256:83079001d4ca6bf276035aa1c7b819b9542fc87a858a4fdc52ccc014bbf92143 AS web
WORKDIR /src/client
COPY client/package*.json ./
RUN npm ci --no-audit --no-fund
COPY client/ ./
RUN npm run lint && npm test && npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0.101-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /src
COPY global.json Directory.Build.props GoogleHealthDashboard.slnx ./
COPY GoogleHealthDashboard.Service/*.csproj GoogleHealthDashboard.Service/packages.lock.json GoogleHealthDashboard.Service/
COPY GoogleHealthDashboard.Tests/*.csproj GoogleHealthDashboard.Tests/packages.lock.json GoogleHealthDashboard.Tests/
RUN dotnet restore GoogleHealthDashboard.slnx --locked-mode
COPY GoogleHealthDashboard.Service/ GoogleHealthDashboard.Service/
COPY GoogleHealthDashboard.Tests/ GoogleHealthDashboard.Tests/
COPY --from=web /src/client/dist/ client/dist/
RUN dotnet test GoogleHealthDashboard.slnx -c Release --no-restore \
    && dotnet publish GoogleHealthDashboard.Service -c Release --no-build -o /out /p:UseAppHost=false \
    && test -s /out/wwwroot/app.js && test -s /out/wwwroot/app.css

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9
ARG REVISION=unknown
LABEL org.opencontainers.image.source="https://github.com/long2know/google-health-dashboard" \
      org.opencontainers.image.title="Google Health Dashboard" \
      org.opencontainers.image.revision="${REVISION}"
ENV ASPNETCORE_HTTP_PORTS=3000 ASPNETCORE_ENVIRONMENT=Production \
    GoogleHealthDashboard__SqlitePath=/data/google-health-dashboard.sqlite \
    HOME=/data
WORKDIR /app
RUN install -d -m 0700 -o 1000 -g 1000 /data
COPY --from=build /out/ ./
USER 1000:1000
EXPOSE 3000
ENTRYPOINT ["dotnet", "GoogleHealthDashboard.Service.dll"]
