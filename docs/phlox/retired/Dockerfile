FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY Source/Halcyon.Phlox/ Source/Halcyon.Phlox/
COPY Source/CompilerRunner/ Source/CompilerRunner/
RUN dotnet restore Source/CompilerRunner/CompilerRunner.csproj --locked-mode
RUN dotnet publish Source/CompilerRunner/CompilerRunner.csproj --configuration Release --no-restore --output /app/publish

FROM mcr.microsoft.com/dotnet/runtime:11.0.0
WORKDIR /work
COPY --from=build /app/publish /app
USER $APP_UID
ENTRYPOINT ["dotnet", "/app/CompilerRunner.dll"]
CMD ["--help"]
