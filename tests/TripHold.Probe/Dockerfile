FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY contracts/BusBooking.Contracts.csproj contracts/
COPY contracts/grpc/ contracts/grpc/
COPY tests/TripHold.Probe/TripHold.Probe.csproj tests/TripHold.Probe/
RUN dotnet restore tests/TripHold.Probe/TripHold.Probe.csproj
COPY contracts/ contracts/
COPY tests/TripHold.Probe/ tests/TripHold.Probe/
RUN dotnet publish tests/TripHold.Probe/TripHold.Probe.csproj -c Release -o /app --no-restore
FROM mcr.microsoft.com/dotnet/runtime:10.0.16
WORKDIR /app
COPY --from=build /app ./
ENTRYPOINT ["dotnet", "TripHold.Probe.dll"]
