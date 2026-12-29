# Qwen Studio · 千问画室

[简体中文](README.md) · [Windows installer](https://github.com/NPRMB/QwenStudio/releases/download/v3.1.3/QwenStudio-3.1.3-Setup.exe) · [Portable ZIP](https://github.com/NPRMB/QwenStudio/releases/download/v3.1.3/QwenStudio-3.1.3-Windows-x64.zip) · [Release notes and checksums](https://github.com/NPRMB/QwenStudio/releases/tag/v3.1.3)

Qwen Studio is an independent, Chinese-language WPF desktop app for local image generation and editing with Qwen-Image 2.1 Turbo and ComfyUI. It supports text prompts, up to two reference images, sequential batches, advanced sampling controls, seven themes and three motion levels.

**Windows 10/11 x64 · NVIDIA discrete GPU · .NET Framework 4.8 · Adults only**

The app adds no prompt or output moderation. Use material you have permission to use. Review outputs before sharing. Generated PNGs may contain prompts and editable workflows.

## Getting started

1. Choose either the installer or the portable ZIP. Extract the entire ZIP before launching QwenDesk.exe. The binaries are unsigned. Verify the SHA-256 checksums and back up important files.
2. Choose a dedicated writable directory. Never select an existing ComfyUI folder as the destination. A fresh deployment may need 35 GB or more.
3. The wizard checks common locations, then scans local fixed drives for missing files. You can stop the search. Only approve an existing runtime if you trust its Python interpreter and code.
4. Download missing components through the wizard. Keep the originals in place if using a shared runtime. Run calibration to choose an image size.

The app ships without weights or a full Python or ComfyUI environment. Local inference uses a dedicated loopback service. Version 3.1.3 improves reconnection, task recovery, large image loading and taskbar progress. See the [upgrade report](UPGRADE.md) in Chinese. The developer has tested this version. **Version 3.1.2 has been tested by the developer and friends on a GTX 1070, an RTX 4080 and an RTX 3060 Laptop GPU. RTX 4060 Laptop testing is in progress. Installation, upgrade and removal have also been tested.**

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
