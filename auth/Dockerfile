FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY auth/Auth.csproj auth/
RUN dotnet restore auth/Auth.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY auth/src/ auth/src/
COPY auth/wwwroot/ auth/wwwroot/
RUN dotnet publish auth/Auth.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Auth.dll"]
