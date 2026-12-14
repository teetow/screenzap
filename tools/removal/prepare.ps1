$ErrorActionPreference = 'Stop'
$model = Join-Path $PSScriptRoot '..\..\screenzap\Models\lama-512.onnx'
$uri = 'https://huggingface.co/g-ronimo/lama/resolve/7be723c92809c3b52f1bc11c1c403081b5243656/lama_512_int8.onnx'
$sha256 = 'CAB19978ADC306622FE37EF60D4A52103B99C98141D499C2A2366A7ED1255DBE'
if (-not (Test-Path $model) -or (Get-FileHash $model -Algorithm SHA256).Hash -ne $sha256) {
    $download = "$model.download"
    Remove-Item $download -ErrorAction SilentlyContinue
    Invoke-WebRequest -Uri $uri -OutFile $download
    $actual = (Get-FileHash $download -Algorithm SHA256).Hash
    if ($actual -ne $sha256) {
        Remove-Item $download -ErrorAction SilentlyContinue
        throw "Unexpected object removal model checksum: $actual"
    }
    Move-Item $download $model -Force
}
Write-Output "Object removal model ready: $model"
