# If the image version is updated here also Scripts/ContainerTool.cs needs to be updated
# The Ansible control node has a copy of this part of this file, so if this is updated things
# need to be updated there as well
FROM almalinux:9 AS builder
ENV DOTNET_VERSION="11.0"

# Update used here to have slightly less outdated system packages
# (this'll only really matter if some of the system libs from this
# build will be used in the final output, which might be the case if
# the dotnet runtime is bundled with the output)
RUN dnf update -y && dnf install -y --setopt=deltarpm=false dotnet-sdk-${DOTNET_VERSION} \
    libatomic glibc-langpack-en python3.12 && dnf clean all

# The emscripten in the wasm-tools workload needs Python 3.10+, but the default python3 in
# AlmaLinux 9 is 3.9 (and it can't be replaced as system tools depend on it)
ENV EMSDK_PYTHON=/usr/bin/python3.12

RUN dotnet workload install wasm-tools

# The stages below build a minimal containerized install (see compose.yaml). The real production
# install is done with Ansible as a systemd service behind Caddy, which these images try to mirror.
FROM builder AS build
ENV DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true PATH="${PATH}:/root/.dotnet/tools"

WORKDIR /root/build
COPY . /root/build/

# Publishing the server also publishes the Blazor client into the server's wwwroot folder
RUN dotnet publish -c Release Server/RevolutionaryWebApp.Server.csproj -o /publish/server

# Idempotent migration scripts for the main and data protection key databases
RUN dotnet run --project Scripts -- ef -i --disable-colour && \
    dotnet run --project Scripts -- ef --sql --disable-colour && \
    mv migration.sql /migration.sql && \
    dotnet run --project Scripts -- ef -t Keys --sql --disable-colour && \
    mv migration.sql /keys_migration.sql

# Caddy with the rate limit plugin, like in production
FROM docker.io/library/caddy:2-builder AS caddy-builder
RUN xcaddy build --with github.com/mholt/caddy-ratelimit

FROM docker.io/library/caddy:2 AS proxy

COPY --from=caddy-builder /usr/bin/caddy /usr/bin/caddy
COPY --from=build /publish/server/wwwroot/ /var/www/revolutionarywebapp/
COPY templates/Caddyfile /etc/caddy/Caddyfile

FROM almalinux:9 AS application
ENV DOTNET_VERSION="11.0"

# Update used here to have slightly less outdated system packages. psql is needed to run the migrations.
RUN dnf module enable -y postgresql:16 && dnf update -y && \
    dnf install -y --setopt=deltarpm=false aspnetcore-runtime-${DOTNET_VERSION} postgresql && dnf clean all

RUN useradd revolutionarywebapp -m

COPY --from=build /publish/server/ /opt/revolutionarywebapp/
COPY --from=build /migration.sql /keys_migration.sql /
COPY docker/entrypoint.sh /entrypoint.sh

USER revolutionarywebapp
RUN mkdir /home/revolutionarywebapp/tmp

ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=http://0.0.0.0:5000 DOTNET_PRINT_TELEMETRY_MESSAGE=false \
    TempFileStorage__Path=/home/revolutionarywebapp/tmp
EXPOSE 5000

WORKDIR /opt/revolutionarywebapp
ENTRYPOINT ["/entrypoint.sh"]
CMD ["/opt/revolutionarywebapp/RevolutionaryWebApp.Server"]
