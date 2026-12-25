param([string]$Destination = (Join-Path $PSScriptRoot "../models"))
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$baseUri = 'https://huggingface.co/intfloat/multilingual-e5-small/resolve/614241f622f53c4eeff9890bdc4f31cfecc418b3/onnx'
$hashes = @{
 'tokenizer.json' = '0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39'
 'model.onnx' = 'ca456c06b3a9505ddfd9131408916dd79290368331e7d76bb621f1cba6bc8665'
}
foreach ($name in $hashes.Keys) {
  $target = Join-Path $Destination $name
  Invoke-WebRequest -Uri "$baseUri/$name" -OutFile "$target.tmp"
  if ((Get-FileHash "$target.tmp" -Algorithm SHA256).Hash -ne $hashes[$name]) {
    throw "Invalid checksum for $name"
  }
  Move-Item "$target.tmp" $target -Force
}
