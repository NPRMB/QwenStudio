![Qwen Studio](docs/banner.png)

# Qwen Studio · 千问画室

[简体中文](README.md) · [Windows installer](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Setup.exe) · [Portable ZIP](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Windows-x64.zip) · [Release notes and checksums](https://github.com/NPRMB/QwenStudio/releases/tag/v4.0.0-beta2)

[![Build & Smoke Test](https://github.com/NPRMB/QwenStudio/actions/workflows/build-test.yml/badge.svg)](https://github.com/NPRMB/QwenStudio/actions/workflows/build-test.yml)

Qwen Studio is an independent, Chinese-language WPF desktop app for local uncensored image generation and editing with Qwen-Image 2.1 Turbo and ComfyUI, plus an optional AI prompt-writing helper (V4.0 Beta2). It supports text prompts, up to two reference images, sequential batches, advanced sampling controls, seven themes and three motion levels.

**Windows 10/11 x64 · NVIDIA · .NET Framework 4.8 · Uncensored**

The app adds no prompt or output moderation. Use material you have permission to use. Review outputs before sharing. Generated PNGs may contain prompts and editable workflows.

![Qwen Studio running on a GTX 1070 with seven desktop themes](docs/tide.png)

## V4.0 Beta2

The setup wizard now lets you enable an optional AI prompt-writing helper: uncensored local Qwen4 or a compatible online API. Skip it to use image generation immediately, or select AI 润色 / 视觉导演 under the prompt later to enable it. The wizard checks the weights and runtime separately, reuses local files and lists links for missing components. Online access requires explicit approval for the chosen endpoint.

| Step 3 · Local Qwen4 | Step 3 · Online API | Step 3 · Enable later |
|:---:|:---:|:---:|
| [![Step 3 · Local Qwen4](docs/v4-wizard-local.jpg)](docs/v4-wizard-local.jpg) | [![Step 3 · Online API](docs/v4-wizard-online.jpg)](docs/v4-wizard-online.jpg) | [![Step 3 · Enable later](docs/v4-wizard-later.jpg)](docs/v4-wizard-later.jpg) |
| Step 3 · Local Qwen4: configure weights and runtime separately with guided download links | Step 3 · Online API: fill endpoint and key manually with explicit outbound scope confirmation | Step 3 · Enable later: skip setup without blocking image generation |

![Side-by-side comparison: inline/split toggle with green additions and red removals](docs/v4-diff-split.png)

*Side-by-side comparison: inline/split toggle with green additions and red removals*

Each turn keeps up to eight versions in memory. Incomplete replies stay separate from accepted chat history. Copy or continue the visible fragment. A filtered reply can be copied or regenerated. Switching to an earlier version saves subsequent turns as a branch. Inline and side-by-side comparison never edit the text. Save important drafts outside the application before closing it.

## One whale, two skies

| Text to image | Reference edit |
|:---:|:---:|
| ![Sunset](docs/sunset.jpg) | ![Blue hour](docs/winter.jpg) |

Both images were produced locally on a GTX 1070 with 8 GB VRAM. The second prompt asked for a snowy night with an aurora. The layout held and the sky changed, but the snow and moon were not clearly reproduced. [Step-by-step guide](docs/guide.md) · [Before and after](docs/edit.gif)

![Seven desktop themes](docs/themes.gif)

[Explore all seven themes and motion settings](docs/gallery.md) · [Advanced settings](docs/pro.png) · [Dual reference inputs](docs/two.jpg)

## Getting started

1. Choose either the installer or the portable ZIP. Extract the entire ZIP before launching QwenDesk.exe. The binaries are unsigned. Verify the SHA-256 checksums and back up important files.
2. Choose a dedicated writable directory. Never select an existing ComfyUI folder as the destination. Reserve about 20 GB for a fresh image-generation setup (the optional AI prompt-writing helper needs an additional ~25 GB).
3. The wizard checks common locations, then scans local fixed drives for missing files. You can stop the search. Only approve an existing runtime if you trust its Python interpreter and code.
4. Download missing components through the wizard. Keep the originals in place if using a shared runtime. Run calibration to choose an image size.

The app ships without weights, llama.cpp or a complete Python or ComfyUI environment. The optional AI prompt-writing helper uses local Qwen4 by default. Switching to an online endpoint requires explicit confirmation. After an upgrade from V3.2.0 beta2, re-enter the key for the approved endpoint. Private exports omit message bodies. Full exports contain the original conversation. Quick polish keeps the original prompt and the last eight versions, with fresh-seed rewrites, one-step adjustments and a side-by-side comparison. See [upgrade notes](UPGRADE.md).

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
