# Downloads InsightFace buffalo_sc weights (det_500m.onnx + w600k_mbf.onnx)
# to the local models directory with SHA-256 verification.
# Note: buffalo_sc weights are licensed for non-commercial research use only.
# Keep this file ASCII-only so Windows PowerShell 5.1 parses it under any codepage.
param(
    [string]$ModelsDir = "$env:LOCALAPPDATA\FaceDet\models"
)

$ErrorActionPreference = 'Stop'

$Url = 'https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_sc.zip'
$Zip = Join-Path $env:TEMP 'buffalo_sc.zip'
$ExtractDir = Join-Path $env:TEMP 'buffalo_sc_extract'

$Expected = @{
    'det_500m.onnx'  = '5e4447f50245bbd7966bd6c0fa52938c61474a04ec7def48753668a9d8b4ea3a'
    'w600k_mbf.onnx' = '9cc6e4a75f0e2bf0b1aed94578f144d15175f357bdc05e815e5c4a02b319eb4f'
}

New-Item -ItemType Directory -Force -Path $ModelsDir | Out-Null

if (-not (Test-Path $Zip)) {
    Write-Host "Downloading buffalo_sc.zip ..."
    Invoke-WebRequest -Uri $Url -OutFile $Zip -UseBasicParsing
}

if (Test-Path $ExtractDir) {
    Remove-Item -LiteralPath $ExtractDir -Recurse -Force
}
Expand-Archive -LiteralPath $Zip -DestinationPath $ExtractDir -Force

foreach ($name in $Expected.Keys) {
    $source = Get-ChildItem -LiteralPath $ExtractDir -Filter $name -Recurse -File | Select-Object -First 1
    if ($null -eq $source) {
        throw "Model file not found in archive: $name"
    }

    $hash = (Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $Expected[$name]) {
        throw "SHA-256 mismatch for $name : expected $($Expected[$name]), got $hash"
    }

    $target = Join-Path $ModelsDir $name
    Copy-Item -LiteralPath $source.FullName -Destination $target -Force
    Write-Host "Installed $name -> $target"
}

Write-Host "Models ready: $ModelsDir"
