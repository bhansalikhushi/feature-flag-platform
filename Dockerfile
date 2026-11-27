FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore from project files alone, so the layer is reused until dependencies change.
COPY FeatureFlags.Core/FeatureFlags.Core.csproj FeatureFlags.Core/
COPY FeatureFlags.Api/FeatureFlags.Api.csproj FeatureFlags.Api/
RUN dotnet restore FeatureFlags.Api/FeatureFlags.Api.csproj
COPY FeatureFlags.Core/ FeatureFlags.Core/
COPY FeatureFlags.Api/ FeatureFlags.Api/
RUN dotnet publish FeatureFlags.Api/FeatureFlags.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "FeatureFlags.Api.dll"]
