param([Parameter(Mandatory = $true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'models.json') -Raw |
    ConvertFrom-Json | Where-Object { $_.profile -eq 'qwen-json' }
$fixtureDirectory = [System.IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Path $fixtureDirectory -Force | Out-Null
$target = Join-Path $fixtureDirectory $fixture.name
if (!(Test-Path -LiteralPath $target)) {
    $partialPath = $target + '.download'
    $url = "https://huggingface.co/$($fixture.repository)/resolve/$($fixture.revision)/$($fixture.name)?download=true"
    Invoke-WebRequest -Uri $url -OutFile $partialPath
    if ((Get-Item -LiteralPath $partialPath).Length -ne $fixture.bytes -or
        (Get-FileHash -LiteralPath $partialPath -Algorithm SHA256).Hash -ne $fixture.sha256) {
        throw "Fixture verification failed: $partialPath. The GGUF catalog has not been updated."
    }
    Move-Item -LiteralPath $partialPath -Destination $target
}
if ((Get-Item -LiteralPath $target).Length -ne $fixture.bytes -or
    (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $fixture.sha256) {
    throw "Fixture verification failed: $target. Check the pinned models.json manifest."
}
Write-Output "Verified $($fixture.name): $($fixture.sha256). NativeToolRoundTripTests discovers it under LLAMA_MODELS_PATH."
