# Builds this fork and drops it into the linuxserver/sonarr image, so the
# linuxserver init (PUID/PGID, /config, /custom-cont-init.d) keeps working.
# Build from the repository root:
#   docker build -f docker/fork/Dockerfile -t sonarr-multi-season:test-N .
# NuGet and Yarn downloads are kept in BuildKit cache mounts, so later builds
# on the same Docker host don't download every package again.
ARG BASE_IMAGE=lscr.io/linuxserver/sonarr:latest

FROM node:24-bookworm-slim AS ui
WORKDIR /src
RUN corepack enable && corepack prepare yarn@1.22.22 --activate
COPY package.json yarn.lock tsconfig.json vite.config.ts index.html ./
COPY frontend ./frontend
COPY Logo ./Logo
RUN --mount=type=cache,target=/yarn-cache \
    yarn install --frozen-lockfile --cache-folder /yarn-cache && yarn build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend
# Sonarr treats 10.x as an unofficial developer build, so set a real version
# (it also turns off hiding of keys in the console log).
ARG SONARR_VERSION=5.0.0.1
ARG RUNTIME=linux-musl-x64
WORKDIR /src
COPY global.json* ./
COPY Logo ./Logo
COPY src ./src
RUN --mount=type=cache,target=/root/.nuget/packages \
    rm -f global.json \
 && cd src \
 && sed -i "s|<AssemblyVersion>10.0.0.\*</AssemblyVersion>|<AssemblyVersion>${SONARR_VERSION}</AssemblyVersion>|" Directory.Build.props \
 && grep -q "<AssemblyVersion>${SONARR_VERSION}<" Directory.Build.props \
 && dotnet publish NzbDrone.Console/Sonarr.Console.csproj -c Release -f net10.0 -r ${RUNTIME} --self-contained \
      -p:SolutionDir=/src/src/ -p:NuGetAudit=false -p:TreatWarningsAsErrors=false -p:RunAnalyzers=false -o /out \
 && dotnet publish NzbDrone.Mono/Sonarr.Mono.csproj -c Release -f net10.0 -r ${RUNTIME} --self-contained \
      -p:SolutionDir=/src/src/ -p:NuGetAudit=false -p:TreatWarningsAsErrors=false -p:RunAnalyzers=false -o /out

# Built only by `docker build --target tests`. The two excluded fixtures call Sonarr's live servers.
FROM backend AS tests
RUN --mount=type=cache,target=/root/.nuget/packages \
    cd src \
 && dotnet build NzbDrone.Core.Test/Sonarr.Core.Test.csproj -c Release \
      -p:SolutionDir=/src/src/ -p:NuGetAudit=false -p:TreatWarningsAsErrors=false -p:RunAnalyzers=false \
 && mkdir -p ~/.config/Sonarr \
 && SONARR_TESTS_LOG_OUTPUT=File dotnet test /src/_tests/net10.0/Sonarr.Core.Test.dll --nologo \
      --filter "TestCategory!=ManualTest&TestCategory!=WINDOWS&TestCategory!=IntegrationTest&TestCategory!=AutomationTest&FullyQualifiedName!~RefreshEpisodeServiceFixture&FullyQualifiedName!~UpdatePackageProviderFixture"

FROM ${BASE_IMAGE}
# Converts videos for the previews in Manual Import
RUN apk add --no-cache ffmpeg
ARG SONARR_VERSION=5.0.0.1
RUN rm -rf /app/sonarr/bin/*
COPY --from=backend /out/ /app/sonarr/bin/
COPY --from=ui /src/_output/UI/ /app/sonarr/bin/UI/
COPY docker/fork/root/ /
# NuGet unpacks ffprobe executable by its owner only, and Sonarr runs as another user
RUN chmod 755 /app/sonarr/bin/Sonarr /app/sonarr/bin/ffprobe /custom-cont-init.d /custom-cont-init.d/20-backup-before-upgrade.sh \
 && echo "${SONARR_VERSION}" > /app/sonarr/fork_version
LABEL org.opencontainers.image.source="https://github.com/kylerobi/sonarr-multi-season-support"
