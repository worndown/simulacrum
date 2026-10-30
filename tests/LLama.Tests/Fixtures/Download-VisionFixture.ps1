param([Parameter(Mandatory = $true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'qwen3.5-4b.json') -Raw | ConvertFrom-Json
$fixtureDirectory = [System.IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Path $fixtureDirectory -Force | Out-Null
foreach ($file in $manifest.files) {
    $target = Join-Path $fixtureDirectory $file.name
    if (!(Test-Path -LiteralPath $target)) {
        $url = "https://huggingface.co/$($manifest.repository)/resolve/$($manifest.revision)/$($file.name)"
        Invoke-WebRequest -Uri $url -OutFile $target
    }
    if ((Get-Item -LiteralPath $target).Length -ne $file.bytes -or
        (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $file.sha256) {
        throw "Fixture verification failed: $target. Remove that file and rerun the download."
    }
    Write-Output "Verified $($file.name): $($file.sha256)"
}
Write-Output "NativeImageTests finds this pair under LLAMA_MODELS_PATH automatically. For a separate fixture directory, set LLAMA_VISION_FIXTURE_PATH to $fixtureDirectory."
