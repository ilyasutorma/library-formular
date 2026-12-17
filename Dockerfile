# Multi-stage сборка REST API
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY db ./db
COPY src/Library.Core ./src/Library.Core
COPY src/Library.Api ./src/Library.Api
RUN dotnet publish src/Library.Api -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
RUN apt-get update && apt-get install -y --no-install-recommends fontconfig fonts-liberation \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    DB_CONNECTION="Data Source=/data/library.db" \
    PDF_FONT="Liberation Sans"
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Library.Api.dll"]
