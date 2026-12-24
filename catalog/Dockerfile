FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY contracts/BusBooking.Contracts.csproj contracts/
COPY contracts/grpc/ contracts/grpc/
COPY catalog/Catalog.csproj catalog/
RUN dotnet restore catalog/Catalog.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY contracts/ contracts/
COPY catalog/src/ catalog/src/
RUN dotnet publish catalog/Catalog.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Catalog.dll"]

