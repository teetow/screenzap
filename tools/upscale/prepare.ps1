$ErrorActionPreference = 'Stop'
$model = Join-Path $PSScriptRoot '..\..\screenzap\Models\nomos-webphoto-4x.onnx'
$uri = 'https://github.com/Phhofm/models/releases/download/4xNomosWebPhoto_RealPLKSR/4xNomosWebPhoto_RealPLKSR_fp32_opset17.onnx'
$sha256 = '146669E66CD3B22A4B97B0CF83F9BB2BCF20CD4FFD51FE76F91B95A4A8002DF6'
if (-not (Test-Path $model) -or (Get-FileHash $model -Algorithm SHA256).Hash -ne $sha256) {
    $download = "$model.download"
    Remove-Item $download -ErrorAction SilentlyContinue
    Invoke-WebRequest -Uri $uri -OutFile $download
    $actual = (Get-FileHash $download -Algorithm SHA256).Hash
    if ($actual -ne $sha256) {
        Remove-Item $download -ErrorAction SilentlyContinue
        throw "Unexpected photo upscale model checksum: $actual"
    }
    Move-Item $download $model -Force
}
Write-Output "Photo upscale model ready: $model"
