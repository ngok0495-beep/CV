FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY trip/Trip.csproj trip/
RUN dotnet restore trip/Trip.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY trip/src/ trip/src/
RUN dotnet publish trip/Trip.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Trip.dll"]

