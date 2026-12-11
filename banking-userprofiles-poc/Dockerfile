# Build any project:  docker build --build-arg PROJECT=src/Banking.UserProfiles.Api --build-arg DLL=Banking.UserProfiles.Api.dll .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
ARG PROJECT
RUN dotnet publish "$PROJECT" -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ARG DLL
ENV DLL=$DLL
RUN useradd -m app && mkdir -p /data && chown app /data
USER app
ENTRYPOINT ["sh", "-c", "exec dotnet \"$DLL\""]
