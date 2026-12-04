FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY notification/Notification.csproj notification/
RUN dotnet restore notification/Notification.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY notification/src/ notification/src/
RUN dotnet publish notification/Notification.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Notification.dll"]
