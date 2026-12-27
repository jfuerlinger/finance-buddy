# Enthält nur das Programm. Schlüssel, Einstellungen und Datenbank kommen erst im Betrieb dazu (SECURITY.md).
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /repo
COPY global.json Directory.Build.props ./
COPY src/FinanceBuddy.Banking/ src/FinanceBuddy.Banking/
COPY src/FinanceBuddy.Tools/ src/FinanceBuddy.Tools/
COPY src/FinanceBuddy.Web/ src/FinanceBuddy.Web/
RUN dotnet publish src/FinanceBuddy.Web/FinanceBuddy.Web.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app ./
RUN mkdir -m 700 /data && chown $APP_UID /data
ENV ASPNETCORE_HTTP_PORTS=8080 Storage__Folder=/data
EXPOSE 8080
VOLUME /data
USER $APP_UID
ENTRYPOINT ["dotnet", "FinanceBuddy.Web.dll"]
