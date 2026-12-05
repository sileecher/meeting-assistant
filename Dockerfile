# WPF, WASAPI, Media Foundation and DPAPI remain native Windows operations.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /workspace
COPY Directory.Build.props ./
COPY src/ ./src/
RUN dotnet restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode \
    && dotnet build src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore

FROM build AS portable-tests
ENV DOTNET_CLI_HOME=/tmp/dotnet-home \
    NUGET_PACKAGES=/tmp/nuget \
    DOTNET_NOLOGO=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true
# Numeric non-root identity avoids assumptions about user account names in SDK image revisions.
USER 1654:1654
WORKDIR /tmp
ENTRYPOINT ["dotnet", "vstest", "/workspace/src/MeetingAssistant.Portable.Tests/bin/Release/net10.0/MeetingAssistant.Portable.Tests.dll", "--logger:console;verbosity=normal"]
