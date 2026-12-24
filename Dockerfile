FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.* ./
COPY src/ src/
RUN dotnet publish src/Findlume.Web -c Release -o /publish --no-self-contained
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir -p /app/data && chown app:app /app/data
USER app
ENV Findlume__Roots__demo=/documents Findlume__ModelDirectory=/models Findlume__DataDirectory=/app/data
EXPOSE 8080
ENTRYPOINT ["dotnet","Findlume.Web.dll"]
