#requires -Version 7.3
# SHA256.HashData(Stream) requires .NET 7, provided by PowerShell 7.3 and later.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$work = Join-Path ([System.IO.Path]::GetTempPath()) "simulacrum-responses-package-$([guid]::NewGuid().ToString('N'))"
$feed = Join-Path $work 'feed'
$consumer = Join-Path $work 'consumer'
New-Item -ItemType Directory -Path $feed, $consumer | Out-Null
Copy-Item -LiteralPath $package -Destination $feed
Copy-Item -LiteralPath (Join-Path $repo 'tests/OpenAIResponses.Package.Tests/OpenAIResponses.Package.Tests.csproj') -Destination $consumer

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($package)
try {
    $reader = [System.IO.StreamReader]::new($zip.GetEntry('Simulacrum.AI.nuspec').Open())
    try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $version = $nuspec.SelectSingleNode('//*[local-name()="version"]').InnerText
    $stream = $zip.GetEntry('lib/net10.0/Simulacrum.AI.Clients.dll').Open()
    try { $clientHash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($stream)) }
    finally { $stream.Dispose() }
} finally { $zip.Dispose() }

$config = [System.Xml.XmlDocument]::new()
$config.LoadXml('<configuration><packageSources><clear/><add key="qualification" value=""/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>')
$config.configuration.packageSources.add[0].SetAttribute('value', $feed)
$config.Save((Join-Path $consumer 'NuGet.Config'))
$project = Join-Path $consumer 'OpenAIResponses.Package.Tests.csproj'
$properties = @("/p:SimulacrumPackageVersion=$version", "/p:ToolResultTestSources=$(Join-Path $repo 'tests/Core.Tests')")
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $($Arguments -join ' ')" }
}

# A private package cache prevents an older package with the same identity from being reused.
Invoke-Dotnet (@('restore', $project, '--packages', (Join-Path $work 'packages')) + $properties)
& (Join-Path $PSScriptRoot 'Test-Package.ps1') -PackagePath $package -AssetsFile (Join-Path $consumer 'obj/project.assets.json')
$previousHash = $env:SIMULACRUM_CLIENT_SHA256
try {
    $env:SIMULACRUM_CLIENT_SHA256 = $clientHash
    Invoke-Dotnet (@('test', $project, '-c', 'Release', '--no-restore', '/p:TreatWarningsAsErrors=true',
        '--logger', 'trx;LogFileName=OpenAIResponses.Package.Tests.trx') + $properties)
} finally {
    $env:SIMULACRUM_CLIENT_SHA256 = $previousHash
}
Write-Output "Qualified Simulacrum.AI $version; client SHA256: $clientHash"
Write-Output "Fresh package consumer and test results: $work"
