# Build from the repository root: docker build -f src/Pmhs.Web/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Pmhs.Web/Pmhs.Web.csproj src/Pmhs.Web/
RUN dotnet restore src/Pmhs.Web/Pmhs.Web.csproj
COPY src/Pmhs.Web/ src/Pmhs.Web/
RUN dotnet publish src/Pmhs.Web/Pmhs.Web.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
# Self-hosted basemap: mount the folder holding malaysia.pmtiles (scripts/bina_peta_asas.py) here, read-only.
ENV Peta__FolderPetaAsas=/data/peta
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Pmhs.Web.dll"]
