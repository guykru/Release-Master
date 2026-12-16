# Release Master als Container für den Serverbetrieb. Anleitung: docs/DOCKER.md
# Bau: docker build --build-arg VERSION=1.2.3 --build-arg REVISION=$(git rev-parse HEAD) -t release-master .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0
WORKDIR /src
COPY src/ReleaseMaster/ReleaseMaster.csproj src/ReleaseMaster/
RUN dotnet restore src/ReleaseMaster/ReleaseMaster.csproj
COPY src/ src/
COPY installer/icons/ installer/icons/
COPY tools/beispiele/ReleaseMaster-Testdaten.zip tools/beispiele/
RUN dotnet publish src/ReleaseMaster -c Release --no-restore -o /app -p:Version=$VERSION -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Sicherheitsupdates des Basis-Images einspielen. Kerberos (Anmeldeart «Windows» mit Keytab) braucht die GSSAPI-Bibliothek,
# die Zeitzone aus den Einstellungen (Europe/Zurich) die Zeitzonendaten.
RUN apt-get update \
    && apt-get upgrade -y --no-install-recommends \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 tzdata \
    && rm -rf /var/lib/apt/lists/*
ARG VERSION=0.0.0
ARG REVISION=unbekannt
# Beschreibung für Docker Desktop, GHCR und «docker inspect». Version und Commit setzt der Bau (workflow build.yml).
LABEL org.opencontainers.image.title="Release Master" \
      org.opencontainers.image.version="$VERSION" \
      org.opencontainers.image.revision="$REVISION" \
      org.opencontainers.image.description="Release Notes, Freigaben und Audit-Trail für IT-Releases. Serverbetrieb mit Anmeldung, Daten im Volume /data." \
      org.opencontainers.image.vendor="Release Master" \
      org.opencontainers.image.source="https://github.com/guykru/release-master" \
      org.opencontainers.image.url="https://github.com/guykru/release-master" \
      org.opencontainers.image.documentation="https://github.com/guykru/release-master/blob/main/docs/DOCKER.md"
WORKDIR /app
COPY --from=build /app .
# Datenordner: SQLite, config.json, Schlüssel, Sicherungen. Gehört dem Benutzer ohne root-Rechte («app»).
RUN mkdir /data && chown $APP_UID:$APP_UID /data && chmod 700 /data
VOLUME /data
ENV DataDir=/data \
    Server__Mode=Server \
    Server__BehindProxy=true \
    ASPNETCORE_HTTP_PORTS= \
    DOTNET_NOLOGO=1
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=10s --start-period=30s --retries=3 \
    CMD ["dotnet", "/app/ReleaseMaster.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "/app/ReleaseMaster.dll"]
