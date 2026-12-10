FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY user/User.csproj user/
RUN dotnet restore user/User.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY user/src/ user/src/
RUN dotnet publish user/User.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "User.dll"]
