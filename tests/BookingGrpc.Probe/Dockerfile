FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY global.json ./
COPY contracts/BusBooking.Contracts.csproj contracts/
COPY contracts/grpc/ contracts/grpc/
COPY tests/BookingGrpc.Probe/BookingGrpc.Probe.csproj tests/BookingGrpc.Probe/
RUN dotnet restore tests/BookingGrpc.Probe/BookingGrpc.Probe.csproj
COPY contracts/ contracts/
COPY tests/BookingGrpc.Probe/ tests/BookingGrpc.Probe/
RUN dotnet publish tests/BookingGrpc.Probe/BookingGrpc.Probe.csproj -c Release -o /out --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
ENTRYPOINT ["dotnet", "BookingGrpc.Probe.dll"]
