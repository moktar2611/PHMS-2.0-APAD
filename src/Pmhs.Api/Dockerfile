# Build from the repository root: docker build -f src/Pmhs.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Pmhs.Api/Pmhs.Api.csproj src/Pmhs.Api/
RUN dotnet restore src/Pmhs.Api/Pmhs.Api.csproj
COPY src/Pmhs.Api/ src/Pmhs.Api/
RUN dotnet publish src/Pmhs.Api/Pmhs.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Pmhs.Api.dll"]
