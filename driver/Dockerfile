FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY global.json ./
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY contracts/BusBooking.Contracts.csproj contracts/
COPY contracts/grpc/ contracts/grpc/
COPY driver/Driver.csproj driver/
RUN dotnet restore driver/Driver.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY contracts/ contracts/
COPY driver/ driver/
RUN dotnet publish driver/Driver.csproj -c Release -o /out --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Driver.dll"]
