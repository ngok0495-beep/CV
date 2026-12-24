FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY global.json ./
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY employee/Employee.csproj employee/
RUN dotnet restore employee/Employee.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY employee/ employee/
RUN dotnet publish employee/Employee.csproj -c Release -o /out --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Employee.dll"]
