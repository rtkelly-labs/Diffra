# diffra and diffra-connect in one image. Build it from the repository's root:
#   docker build -f integrations/docker/Dockerfile -t diffra .
#   docker run --rm -v "$PWD:/work" diffra check
# The version global.json names, which allows no other.
FROM mcr.microsoft.com/dotnet/sdk:10.0.403 AS build
WORKDIR /source
COPY Directory.Build.props global.json README.md LICENSE ./
COPY schemas/ schemas/
COPY src/ src/
RUN dotnet publish src/Cli/Diffra.Cli.csproj --configuration Release --output /app/cli -p:UseAppHost=false \
 && dotnet publish src/Connect/Diffra.Connect.csproj --configuration Release --output /app/connect -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN apt-get update && apt-get install --yes --no-install-recommends git && rm -rf /var/lib/apt/lists/* \
 && git config --system --add safe.directory '*' \
 && printf '#!/bin/sh\nexec dotnet /app/cli/Diffra.Cli.dll "$@"\n' > /usr/local/bin/diffra \
 && printf '#!/bin/sh\nexec dotnet /app/connect/Diffra.Connect.dll "$@"\n' > /usr/local/bin/diffra-connect \
 && chmod +x /usr/local/bin/diffra /usr/local/bin/diffra-connect
COPY --from=build /app /app
WORKDIR /work
USER app
ENTRYPOINT ["diffra"]
CMD ["--help"]
