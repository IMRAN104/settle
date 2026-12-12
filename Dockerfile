FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/Settle.Domain/Settle.Domain.csproj src/Settle.Domain/
COPY src/Settle.Web/Settle.Web.csproj src/Settle.Web/
RUN dotnet restore src/Settle.Web
COPY src/ src/
RUN dotnet publish src/Settle.Web -c Release --no-restore -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish .
RUN mkdir /data && chown app:app /data
USER app
ENV ConnectionStrings__Settle="Data Source=/data/settle.db"
EXPOSE 8080
ENTRYPOINT ["dotnet", "Settle.Web.dll"]
