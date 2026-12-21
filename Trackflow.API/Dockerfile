# Build stage. It always runs on the build machine's own architecture ($BUILDPLATFORM): the published output is
# framework-dependent managed code plus the native SQLite libraries of every platform (runtimes/<rid>/native), so one
# build serves linux/amd64 and linux/arm64, and an arm64 image can be built on x86 without emulating the compiler.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy the build configuration and the csproj files, then restore (Trackflow.Web is the Blazor WebAssembly panel that
# the API publishes into its wwwroot)
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY Trackflow.Domain/Trackflow.Domain.csproj Trackflow.Domain/
COPY Trackflow.Application/Trackflow.Application.csproj Trackflow.Application/
COPY Trackflow.Infrastructure/Trackflow.Infrastructure.csproj Trackflow.Infrastructure/
COPY Trackflow.Shared/Trackflow.Shared.csproj Trackflow.Shared/
COPY Trackflow.Web/Trackflow.Web.csproj Trackflow.Web/
COPY Trackflow.API/Trackflow.API.csproj Trackflow.API/
RUN dotnet restore Trackflow.API/Trackflow.API.csproj

# Copy all source files and build
COPY Trackflow.Domain/ Trackflow.Domain/
COPY Trackflow.Application/ Trackflow.Application/
COPY Trackflow.Infrastructure/ Trackflow.Infrastructure/
COPY Trackflow.Shared/ Trackflow.Shared/
COPY Trackflow.Web/ Trackflow.Web/
COPY Trackflow.API/ Trackflow.API/
RUN dotnet publish Trackflow.API/Trackflow.API.csproj -c Release -o /app/publish --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080

COPY --from=build /app/publish .

# /data holds the SQLite database file of the demo deployment (unused with SQL Server). It is created with the owner of the
# runtime user so that a named volume mounted here inherits that ownership on first use.
RUN mkdir /data && chown $APP_UID:$APP_UID /data

# Run as the non-root "app" user of the aspnet image (UID 1654); port 8080 needs no privilege
USER $APP_UID

ENTRYPOINT ["dotnet", "Trackflow.API.dll"]
