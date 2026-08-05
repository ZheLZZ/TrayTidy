[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $output = Join-Path $PSScriptRoot 'artifacts\publish\win-x64'
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    dotnet publish src/TrayTidy.App/TrayTidy.App.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishTrimmed=false `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $output
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
}
finally {
    Pop-Location
}
