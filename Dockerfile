FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/ src/
RUN dotnet publish src/Settle.Web -c Release -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /publish .
RUN mkdir /data && chown app:app /data
USER app
ENV ConnectionStrings__Settle="Data Source=/data/settle.db"
EXPOSE 8080
ENTRYPOINT ["dotnet", "Settle.Web.dll"]
