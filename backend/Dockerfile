FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ReconAI.slnx ./
COPY ReconAI.API/ReconAI.API.csproj ReconAI.API/
COPY ReconAI.Application/ReconAI.Application.csproj ReconAI.Application/
COPY ReconAI.Domain/ReconAI.Domain.csproj ReconAI.Domain/
COPY ReconAI.Infrastructure/ReconAI.Infrastructure.csproj ReconAI.Infrastructure/
RUN dotnet restore ReconAI.API/ReconAI.API.csproj
COPY . .
RUN dotnet publish ReconAI.API/ReconAI.API.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "ReconAI.API.dll"]
