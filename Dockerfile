FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/AgentApi/AgentApi.csproj AgentApi/
RUN dotnet restore AgentApi/AgentApi.csproj
COPY src/AgentApi/ AgentApi/
RUN dotnet publish AgentApi/AgentApi.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The non-root runtime user needs a writable place for long-term memory.
RUN mkdir data && chown $APP_UID data
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "AgentApi.dll"]
