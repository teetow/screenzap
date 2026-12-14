# Local image models

The published app includes `swinir-jpeg10.onnx` (about 63 MB), `nomos-webphoto-4x.onnx` (about 30 MB), `lama-512.onnx` (about 62 MB), and the self-contained Windows ML runtime (`Microsoft.Windows.AI.MachineLearning` 2.3.42). Windows ML discovers/registers certified providers; inference uses its included `Microsoft.ML.OnnxRuntime` APIs with `MAX_PERFORMANCE` automatic selection. GPU/NPU acceleration depends on hardware and model support; CPU fallback uses at most four workers. Windows 10 build 18362 or newer, x64.

No Python, ComfyUI or local server is used at runtime. Windows ML may download hardware-specific execution providers on first use. The model and core GPU/CPU runtime are bundled. See [Microsoft's provider selection documentation](https://learn.microsoft.com/en-us/windows/ai/new-windows-ml/select-execution-providers).

For a fresh source checkout, install Python 3.12 and run from the repository root:

```powershell
.\tools\dejpeg\prepare.ps1
.\tools\upscale\prepare.ps1
.\tools\removal\prepare.ps1
$env:DOTNET_PROCESSOR_COUNT = '4'
dotnet publish screenzap/Screenzap.csproj -c Release -m:2 -p:UseSharedCompilation=false
```

Python dependencies are build tools only, isolated in `tools/dejpeg/.venv`. The script downloads the hash-checked upstream checkpoint, exports static 252×252 RGB float32 tiles (ONNX opset 17), and compares ONNX output against PyTorch. Build tools and generated weights are ignored by Git. Release CI regenerates and bundles the model. Ship the entire publish folder, not just the EXE.

Source: [SwinIR by Jingyun Liang et al.](https://github.com/JingyunLiang/SwinIR), color JPEG artifact removal, JPEG10 checkpoint. Screenzap converts the weights to ONNX without retraining; inference uses 28-pixel context on each side of a tile. Input/output normalization is inside the model. See `SwinIR-LICENSE.txt` for the upstream license.

## Photo upscale

The photo operation uses `4xNomosWebPhoto_RealPLKSR`, trained by Philip Hofmann (Helaman) for photography with realistic noise, lens blur, and JPEG/WebP recompression. Screenzap runs the bundled opset-17 FP32 ONNX model in overlapping 128×128 tiles, then downsamples the 4× result to 2×. Alpha is upscaled separately and restored after RGB inference.

Run `.\tools\upscale\prepare.ps1` to download the hash-verified release asset. Model source: https://openmodeldb.info/models/4x-NomosWebPhoto-RealPLKSR

## Object removal

The [LaMa ONNX export](https://huggingface.co/g-ronimo/lama) uses 8-bit weights and float32 inference on the bundled CPU provider. Screenzap fits a crop around the selection into a 512 by 512 RGB and mask tensor and writes only the selected rectangle back to the base image.
