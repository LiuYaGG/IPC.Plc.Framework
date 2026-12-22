$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    dotnet restore .\IPC.Plc.Framework.sln
    if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
    dotnet build .\IPC.Plc.Framework.sln -c Release --no-restore -m:1
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    dotnet pack .\src\IPC.Plc.Framework.csproj --no-build -c Release --output .\artifacts\packages
    if ($LASTEXITCODE -ne 0) { throw 'NuGet pack failed.' }
}
finally {
    Pop-Location
}
