# syntax=docker/dockerfile:1
#
# Wheel Strategy Dashboard — MarqSpec.WheelStrategyDashboard.Api image. Tracked by SemVer tags only: :X.Y.Z, plus the moving :staging and :production
# (DEPLOYMENT.md, *Promotion flow*). VERSION is passed by the workflows.
#   docker build -t wheelstrategydashboard.api:dev -f Dockerfile .
#   docker build --target test -f Dockerfile .

# Matches global.json so the container builds with the same SDK as developers and CI.
ARG DOTNET_SDK_VERSION=10.0.301

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_SDK_VERSION} AS build
WORKDIR /repo

# Restore from project files first, so the layer is cached until a dependency changes. .editorconfig comes with
# the props: it holds the analyzer and code-style severities, so the image and its test stage build as strictly
# as a local build does.
COPY .editorconfig global.json Directory.Build.props Directory.Packages.props ./
COPY src/*.slnx src/
COPY src/MarqSpec.WheelStrategyDashboard.Api/MarqSpec.WheelStrategyDashboard.Api.csproj src/MarqSpec.WheelStrategyDashboard.Api/
COPY src/MarqSpec.WheelStrategyDashboard.Providers/MarqSpec.WheelStrategyDashboard.Providers.csproj src/MarqSpec.WheelStrategyDashboard.Providers/
COPY src/MarqSpec.WheelStrategyDashboard.Core/MarqSpec.WheelStrategyDashboard.Core.csproj src/MarqSpec.WheelStrategyDashboard.Core/
COPY src/tests/MarqSpec.WheelStrategyDashboard.UnitTests/MarqSpec.WheelStrategyDashboard.UnitTests.csproj src/tests/MarqSpec.WheelStrategyDashboard.UnitTests/
COPY src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests/MarqSpec.WheelStrategyDashboard.IntegrationTests.csproj src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests/
RUN dotnet restore src/MarqSpec.WheelStrategyDashboard.Api/MarqSpec.WheelStrategyDashboard.Api.csproj \
 && dotnet restore src/tests/MarqSpec.WheelStrategyDashboard.UnitTests/MarqSpec.WheelStrategyDashboard.UnitTests.csproj

COPY src/ src/
RUN dotnet publish src/MarqSpec.WheelStrategyDashboard.Api/MarqSpec.WheelStrategyDashboard.Api.csproj -c Release --no-restore -o /app

# Unit tier (CONVENTIONS.md §8.1): `docker build --target test .`
FROM build AS test
RUN dotnet test src/tests/MarqSpec.WheelStrategyDashboard.UnitTests/MarqSpec.WheelStrategyDashboard.UnitTests.csproj -c Release --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG VERSION=0.0.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.title="MarqSpec.WheelStrategyDashboard.Api" \
      org.opencontainers.image.source="https://github.com/MarqSpec/wheel-strategy-dashboard" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"
WORKDIR /app
COPY --from=build /app ./
# The base image's non-root user.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "MarqSpec.WheelStrategyDashboard.Api.dll"]
