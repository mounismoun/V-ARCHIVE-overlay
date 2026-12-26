[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$folder = Join-Path $PSScriptRoot '../src/Data'
$checksums = @{
    en = 'b5f833dfc5d0eb71da397b4efa06ebeee9b431b690a47d6af40d77d8eabc557f'
    korean = '92f0b7785e64fc9090106a241cf4c1eb97472824558272751b88a2a4476d3a08'
}
foreach ($language in $checksums.Keys) {
    $model = Join-Path $folder "$language.onnx"
    $expected = $checksums[$language]
    if ((Test-Path -LiteralPath $model) -and (Get-FileHash -LiteralPath $model).Hash -eq $expected) { continue }
    $source = "https://huggingface.co/PaddlePaddle/$($language)_PP-OCRv5_mobile_rec_onnx/resolve/main/inference.onnx"
    Invoke-WebRequest -Uri $source -OutFile "$model.tmp" -TimeoutSec 180 -UseBasicParsing
    if ((Get-FileHash -LiteralPath "$model.tmp").Hash -ne $expected) { throw "Cannot verify $language recognition model" }
    Move-Item -LiteralPath "$model.tmp" -Destination $model -Force
}
$db = Join-Path $folder 'songs.json'
if (-not (Test-Path -LiteralPath $db)) {
    Invoke-WebRequest -Uri 'https://v-archive.net/db/v2/songs.json' -OutFile "$db.tmp" -TimeoutSec 30 -UseBasicParsing
    $songs = Get-Content -Raw -Encoding utf8 -LiteralPath "$db.tmp" | ConvertFrom-Json
    if ($songs.Count -lt 100 -or !$songs[0].name) { throw "Unexpected response from V-ARCHIVE." }
    Move-Item -LiteralPath "$db.tmp" -Destination $db -Force
}
$packs = Join-Path $folder 'dlcs.json'
if (-not (Test-Path -LiteralPath $packs)) {
    Invoke-WebRequest -Uri 'https://v-archive.net/db/dlcs.json' -OutFile "$packs.tmp" -TimeoutSec 30 -UseBasicParsing
    $list = Get-Content -Raw -Encoding utf8 -LiteralPath "$packs.tmp" | ConvertFrom-Json
    if ($list.Count -lt 10 -or !$list[0].dlcCode -or !$list[0].dlcName) { throw "Unexpected DLC response from V-ARCHIVE." }
    Move-Item -LiteralPath "$packs.tmp" -Destination $packs -Force
}
Write-Output 'VTrack local data ready.'
