#!/usr/bin/env bash
set -euo pipefail
dest="${1:-models}"
mkdir -p "$dest"
cd "$dest"
base=https://huggingface.co/intfloat/multilingual-e5-small/resolve/614241f622f53c4eeff9890bdc4f31cfecc418b3/onnx
for f in tokenizer.json model.onnx; do
  curl -fsSL --retry 2 "$base/$f" -o "$f.tmp"
  case "$f" in
    model.onnx) digest=ca456c06b3a9505ddfd9131408916dd79290368331e7d76bb621f1cba6bc8665 ;;
    tokenizer.json) digest=0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39 ;;
  esac
  echo "$digest  $f.tmp" | sha256sum -c -
  mv "$f.tmp" "$f"
done
