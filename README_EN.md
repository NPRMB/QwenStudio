![Qwen Studio](docs/banner.png)

# Qwen Studio · 千问画室

[简体中文](README.md) · [Windows installer](https://github.com/NPRMB/QwenStudio/releases/download/v3.2.0-beta2/QwenStudio-3.2.0-beta2-Setup.exe) · [Portable ZIP](https://github.com/NPRMB/QwenStudio/releases/download/v3.2.0-beta2/QwenStudio-3.2.0-beta2-Windows-x64.zip) · [Release notes and checksums](https://github.com/NPRMB/QwenStudio/releases/tag/v3.2.0)

[![Build & Smoke Test](https://github.com/NPRMB/QwenStudio/actions/workflows/build-test.yml/badge.svg)](https://github.com/NPRMB/QwenStudio/actions/workflows/build-test.yml)

Qwen Studio is an independent, Chinese-language WPF desktop app for local image generation and editing with Qwen-Image 2.1 Turbo and ComfyUI, plus an optional AI Visual Director introduced in V3.2.0 beta2. It supports text prompts, up to two reference images, sequential batches, advanced sampling controls, seven themes and three motion levels.

**Windows 10/11 x64 · NVIDIA discrete GPU · .NET Framework 4.8 · Adults only**

The app adds no prompt or output moderation. Use material you have permission to use. Review outputs before sharing. Generated PNGs may contain prompts and editable workflows.

![V3.1.4 running on a GTX 1070](docs/tide.png)

## One whale, two skies

| Text to image | Reference edit |
|:---:|:---:|
| ![Sunset](docs/sunset.jpg) | ![Blue hour](docs/winter.jpg) |

Both images were produced locally on a GTX 1070 with 8 GB VRAM. The second prompt asked for a snowy night with an aurora. The layout held and the sky changed, but the snow and moon were not clearly reproduced. [Step-by-step guide](docs/guide.md) · [Before and after](docs/edit.gif)

![Seven desktop themes](docs/themes.gif)

[Explore all seven themes and motion settings](docs/gallery.md) · [Advanced settings](docs/pro.png) · [Dual reference inputs](docs/two.jpg)

## Getting started

1. Choose either the installer or the portable ZIP. Extract the entire ZIP before launching QwenDesk.exe. The binaries are unsigned. Verify the SHA-256 checksums and back up important files.
2. Choose a dedicated writable directory. Never select an existing ComfyUI folder as the destination. A fresh deployment may need 35 GB or more.
3. The wizard checks common locations, then scans local fixed drives for missing files. You can stop the search. Only approve an existing runtime if you trust its Python interpreter and code.
4. Download missing components through the wizard. Keep the originals in place if using a shared runtime. Run calibration to choose an image size.

The app ships without weights, llama.cpp, or a full Python or ComfyUI environment. Local inference uses dedicated loopback services. Version 3.2.0 beta2 adds an optional AI Visual Director (local `llama.cpp b13810` + `Qwen4-35B-A3B-Uncensored-GGUF` with read-only external reuse, plus optional OpenAI-compatible API with DPAPI/session-only key storage and explicit outbound consent), 11 customizable rule presets, serial GPU handoff with 120s idle auto-unload, and an expanded offline test suite (**299/299 PASS**: 43 original + 256 Director assertions; 0 mismatches across 3,200+ Python V5 parity cases) plus clean-source CI rebuild checks. Image-only workflows remain unchanged when the assistant is not configured. Verified in an isolated test home on a GTX 1070 8 GB (Qwen4 cold load 18.3 s, warm 16.1–16.9 tok/s, 1.56 s GPU handoff unload, 1024×1024 render 167.51 s vs 168.14 s baseline, zero chat/preset/key leakage in PNG metadata, and 16 WPF captures across all 7 themes, 3 motion levels, and 100/125/150% DPI). Interactive Inno Setup GUI on a fresh PC and RTX 3060/4080 hardware were not re-tested locally. See the [upgrade report](UPGRADE.md) in Chinese for full details.

![Qwen Studio main window on a GTX 1070, 1024 × 1024 image generated in 2 min 59 s](docs/screenshot-main.png)

## Development

From the repository root, run the following commands in Windows PowerShell. Building the installer also requires Inno Setup. The original build used 6.7.3.

~~~powershell
.\build.ps1 -Destination ..\build-local
.\release.ps1 -Target Portable
.\release.ps1 -Target All
~~~

See the [developer handoff](HANDOFF.md) and [installer notes](installer/README.md) in Chinese. Report issues with your GPU, driver, RAM, selected runtime and steps to reproduce. Remove personal paths, prompts and private images from logs and screenshots.

## Licensing

[MIT](LICENSE.txt) covers the original application code. Models and external components have separate terms. The [selected model repository](https://huggingface.co/abenzerps/Qwen-Image-2.1-Turbo-Quantized) is subject to the Qwen Research License for non-commercial research and evaluation. Commercial use requires separate authorization. See [third-party notices](NOTICE.txt).

All features are free to use within the applicable license terms. [Optional developer support](README.md#支持开发者) does not grant a commercial license.
