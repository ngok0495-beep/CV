FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY global.json ./
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY tests/BrokerReplay.Probe/BrokerReplay.Probe.csproj tests/BrokerReplay.Probe/
RUN dotnet restore tests/BrokerReplay.Probe/BrokerReplay.Probe.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY tests/BrokerReplay.Probe/ tests/BrokerReplay.Probe/
RUN dotnet publish tests/BrokerReplay.Probe/BrokerReplay.Probe.csproj -c Release -o /out --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
ENTRYPOINT ["dotnet", "BrokerReplay.Probe.dll"]
