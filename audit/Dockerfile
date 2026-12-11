FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY audit/Audit.csproj audit/
RUN dotnet restore audit/Audit.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY audit/src/ audit/src/
COPY audit/db/ audit/db/
RUN dotnet publish audit/Audit.csproj -c Release -o /app --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Audit.dll"]
