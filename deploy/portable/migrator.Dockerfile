FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d

WORKDIR /src

COPY . .

RUN dotnet tool restore

RUN dotnet build src/BuildMind.API/BuildMind.API.csproj --configuration Release

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1

ENTRYPOINT ["dotnet", "tool", "run", "dotnet-ef"]
