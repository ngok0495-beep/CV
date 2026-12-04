FROM mcr.microsoft.com/dotnet/sdk:10.0.404
WORKDIR /src
COPY tests/Messaging.Compatibility.Tests/Messaging.Compatibility.Tests.csproj tests/Messaging.Compatibility.Tests/
RUN dotnet restore tests/Messaging.Compatibility.Tests/Messaging.Compatibility.Tests.csproj
COPY tests/Messaging.Compatibility.Tests/ tests/Messaging.Compatibility.Tests/
ENTRYPOINT ["dotnet", "test", "tests/Messaging.Compatibility.Tests/Messaging.Compatibility.Tests.csproj", "--no-restore", "-c", "Release", "--logger", "console;verbosity=normal"]
