FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY global.json ./
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY contracts/BusBooking.Contracts.csproj contracts/
COPY contracts/grpc/ contracts/grpc/
COPY ticket/Ticket.csproj ticket/
RUN dotnet restore ticket/Ticket.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY contracts/ contracts/
COPY ticket/ ticket/
RUN dotnet publish ticket/Ticket.csproj -c Release -o /out --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Ticket.dll"]
