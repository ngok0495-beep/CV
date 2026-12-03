FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY catalog/Catalog.csproj catalog/
RUN dotnet restore catalog/Catalog.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY catalog/src/ catalog/src/
RUN dotnet publish catalog/Catalog.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Catalog.dll"]

