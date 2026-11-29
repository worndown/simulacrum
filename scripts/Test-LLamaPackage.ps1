[CmdletBinding()]
param(
    [string]$ModelsDirectory,
    [switch]$SkipNative
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$work = Join-Path ([System.IO.Path]::GetTempPath()) "simulacrum-package-$([guid]::NewGuid().ToString('N'))"
$version = "1.0.0-acceptance-$([guid]::NewGuid().ToString('N'))"
$feed = Join-Path $work 'feed'
$sample = Join-Path $work 'sample'
$published = Join-Path $work 'published'
New-Item -ItemType Directory -Path $feed, $sample | Out-Null
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $($Arguments -join ' ')" }
}
# A unique version and a new directory prevent using a stale package or repository project outputs.
Invoke-Dotnet @('pack', (Join-Path $repo 'src/AI/AI.csproj'), '-c', 'Release', '-o', $feed, "/p:SimulacrumAiVersion=$version", '/p:TreatWarningsAsErrors=true')
$package = Join-Path $feed "Simulacrum.AI.$version.nupkg"
Copy-Item -LiteralPath (Join-Path $repo 'src/Samples/LLamaAcceptance/LLamaAcceptance.csproj'),
    (Join-Path $repo 'src/Samples/LLamaAcceptance/Program.cs'), (Join-Path $repo 'src/Samples/LLamaAcceptance/AcceptanceScenario.cs') -Destination $sample
$config = [System.Xml.XmlDocument]::new()
$config.LoadXml('<configuration><packageSources><clear/><add key="acceptance" value=""/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>')
$config.configuration.packageSources.add[0].SetAttribute('value', $feed)
$config.Save((Join-Path $sample 'NuGet.Config'))
$project = Join-Path $sample 'LLamaAcceptance.csproj'
Invoke-Dotnet @('restore', $project, "/p:SimulacrumPackageVersion=$version")
& (Join-Path $PSScriptRoot 'Test-Package.ps1') -PackagePath $package -AssetsFile (Join-Path $sample 'obj/project.assets.json')
Invoke-Dotnet @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '-o', $published, "/p:SimulacrumPackageVersion=$version", '/p:TreatWarningsAsErrors=true')
& (Join-Path $PSScriptRoot 'Test-Package.ps1') -PackagePath $package -PublishDirectory $published
Write-Output "Fresh packaged sample: $work"
if (-not $SkipNative) {
    if (-not $ModelsDirectory) { throw 'Supply -ModelsDirectory with the pinned Qwen3.5-4B model/projector directory, or use -SkipNative for asset checks only.' }
    Invoke-Dotnet @((Join-Path $published 'LLamaAcceptance.dll'), (Resolve-Path -LiteralPath $ModelsDirectory).Path, (Join-Path $repo 'tests/LLama.Tests/Fixtures'))
}
