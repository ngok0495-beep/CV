FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY reporting/Reporting.csproj reporting/
RUN dotnet restore reporting/Reporting.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY reporting/src/ reporting/src/
COPY reporting/db/ reporting/db/
RUN dotnet publish reporting/Reporting.csproj -c Release -o /app --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Reporting.dll"]
