FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY contracts/BusBooking.Contracts.csproj contracts/
COPY contracts/grpc/ contracts/grpc/
COPY tracking/Tracking.csproj tracking/
RUN dotnet restore tracking/Tracking.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY contracts/ contracts/
COPY tracking/src/ tracking/src/
RUN dotnet publish tracking/Tracking.csproj -c Release -o /app --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Tracking.dll"]
