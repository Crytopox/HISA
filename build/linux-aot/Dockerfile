# Build environments for the native Linux packages, one target per runtime (see publish-linux.ps1).
# The glibc images are the ones .NET itself is built with. They carry an old system root, so the result also runs on
# older distributions: https://github.com/dotnet/runtime/blob/main/src/coreclr/nativeaot/docs/containers.md
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS sdk

FROM mcr.microsoft.com/dotnet-buildtools/prereqs:azurelinux-3.0-net10.0-cross-amd64 AS linux-x64
COPY --from=sdk /usr/share/dotnet /usr/share/dotnet
ENV PATH="/usr/share/dotnet:${PATH}" DOTNET_NOLOGO=true DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
ENV AOT_ARGS="-p:SysRoot=/crossrootfs/x64 -p:LinkerFlavor=lld"

FROM mcr.microsoft.com/dotnet-buildtools/prereqs:azurelinux-3.0-net10.0-cross-arm64 AS linux-arm64
COPY --from=sdk /usr/share/dotnet /usr/share/dotnet
ENV PATH="/usr/share/dotnet:${PATH}" DOTNET_NOLOGO=true DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
ENV AOT_ARGS="-p:SysRoot=/crossrootfs/arm64 -p:LinkerFlavor=lld"

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS linux-musl-x64
RUN apk add --no-cache clang build-base zlib-dev
ENV DOTNET_NOLOGO=true AOT_ARGS=""
