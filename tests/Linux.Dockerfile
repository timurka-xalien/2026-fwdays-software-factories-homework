# Disposable integration test environment. No ports, credentials or host database required.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends postgresql-16 \
    && rm -rf /var/lib/apt/lists/*
ENV PATH="/usr/lib/postgresql/16/bin:/home/app/.dotnet/tools:${PATH}" DOTNET_CLI_TELEMETRY_OPTOUT=1
WORKDIR /factory
RUN chown app:app /factory
USER app
RUN dotnet tool install --global dotnet-ef --version 10.0.16
COPY --chown=app:app . .
RUN dotnet build Factory.slnx
ENTRYPOINT ["pwsh", "-NoProfile", "-File", "tests/Test-Migrations.ps1"]
CMD ["-IncludeTests"]
