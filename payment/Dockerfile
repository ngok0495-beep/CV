FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY shared/Bus.Api/Bus.Api.csproj shared/Bus.Api/
COPY payment/Payment.csproj payment/
RUN dotnet restore payment/Payment.csproj
COPY shared/Bus.Api/ shared/Bus.Api/
COPY payment/src/ payment/src/
RUN dotnet publish payment/Payment.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Payment.dll"]

