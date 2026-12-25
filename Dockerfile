FROM mcr.microsoft.com/dotnet/sdk:10.0 AS source
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /source
COPY Directory.Build.props ./
COPY src/ ./src/
COPY validation/ ./validation/
COPY tools/ ./tools/
COPY README.md ./
COPY bin/pssuspend.exe ./bin/pssuspend.exe

FROM source AS package
RUN dotnet publish src/Windows/Windows.csproj -c Release -r win-x64 --self-contained false -o /work/app \
 && dotnet publish validation/Win11Smoke/Win11Smoke.csproj -c Release -r win-x64 --self-contained false -o /work/smoke \
 && cp README.md /work/app/README.md \
 && mkdir -p /work/app/bin /artifacts \
 && cp bin/pssuspend.exe /work/app/bin/pssuspend.exe \
 && dotnet run --file tools/ZipArtifacts.cs -- /work/app /artifacts/whscheduler-win-x64.zip \
 && dotnet run --file tools/ZipArtifacts.cs -- /work/smoke /artifacts/whscheduler-win11-smoke-x64.zip \
 && dotnet run --file tools/CheckArtifacts.cs -- /artifacts

FROM scratch AS compile-output
COPY --from=package /artifacts/ /

FROM package AS verified
RUN dotnet run --project validation/Scenarios/Scenarios.csproj -c Release -- /artifacts/whscheduler-scenarios.json \
 && cd /artifacts && sha256sum *.zip whscheduler-scenarios.json > SHA256SUMS

FROM scratch AS output
COPY --from=verified /artifacts/ /
