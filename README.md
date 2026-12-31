<div align="center">

<img src="docs/banner.png" width="100%" alt="千问画室 · Qwen Studio · 想象无界，创作自由。">

**在自己的电脑上，把一句话画成一幅图。**

Windows 10 / 11 x64　·　NVIDIA　·　中文界面　·　无审查

<a href="https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Setup.exe"><img src="docs/setup.svg" width="28%" alt="下载 Windows 安装版"></a>　<a href="https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Windows-x64.zip"><img src="docs/portable.svg" width="28%" alt="下载免安装版"></a>　<a href="https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Source.zip"><img src="docs/source.svg" width="28%" alt="下载完整源码"></a>

[**V4.0 Beta2 更新与校验值**](https://github.com/NPRMB/QwenStudio/releases/tag/v4.0.0-beta2)　 · 　[图文教程](docs/guide.md)　 · 　[七套主题](docs/gallery.md)　 · 　[English](README_EN.md)

</div>

千问画室将 **Qwen-Image 2.1 Turbo**、**ComfyUI** 与可选的 **AI 生图提示词撰写帮助** 放进一个 Windows 桌面端程序。可以输入一句描述生成图片，也可以拖入一到两张参考图继续修改，或打开视觉导演进行多轮提示词润色、创意提案与版本对比。你不用自己连接节点，提示词和图片默认在本机处理。

> **首次下载**　普通用户选安装版即可。两个程序包都不包含生图模型、文字模型、llama.cpp、Python 和完整的 ComfyUI。新装生图建议预留 20 GB；AI 视觉导演为可选项（需25GB空间），不配置不影响正常生图。

## 可选 AI 视觉导演（V4.0 Beta2）

首次向导现在可以选择 AI 生图提示词撰写帮助：本地 Qwen4 无审查版、在线 API。跳过后仍可使用全部生图功能，日后点提示词底栏的「AI 润色」或「视觉导演」即可开启。

| 向导第 3 步 · 本地 Qwen4 | 向导第 3 步 · 在线 API | 向导第 3 步 · 暂不启用 |
|:---:|:---:|:---:|
| [![向导第 3 步 · 本地 Qwen4](docs/v4-wizard-local.jpg)](docs/v4-wizard-local.jpg) | [![向导第 3 步 · 在线 API](docs/v4-wizard-online.jpg)](docs/v4-wizard-online.jpg) | [![向导第 3 步 · 暂不启用](docs/v4-wizard-later.jpg)](docs/v4-wizard-later.jpg) |
| 模型与运行环境分开指定，缺件自动列出下载链接与大小 | 手动填写地址与密钥，明确确认数据出站范围后启用 | 跳过后不影响生图，日后在提示词底栏随时开启 |

![版本对比 · 并排差异视图](docs/v4-diff-split.png)

*新增青绿、删除红色底纹，支持行内与并排切换，不改写原稿*

- **四层 Liquid Glass 创作体验**：主界面保留一键 `✨ AI 润色` 与 `💬 视觉导演` 入口；浮层提供 5 种工作模式（文生图、图生图、创意提案、多轮工作室、自由聊天）、3 组独立滑块（创意强度、内容强度、篇幅），适配 7 套主题与 3 档动效。
- **润色版本条**：原文与最近 8 版并排保留，可切换、对比差异、恢复原文。本地重写自动换种子，在线服务需勾选发送 Seed 才会传递种子；微调可选更忠实、更大胆、更短、更长。
- **本地与在线双引擎同构**：默认**本地引擎**按需调用 `llama.cpp (b13810)` + `Qwen4-35B-A3B-Uncensored-GGUF`，原位复用已有权重目录；也可手动启用**在线 OpenAI 兼容 API**（需确认数据出站范围，密钥支持内存或 DPAPI 加密）。本地失败绝不静默切向在线接口。
- **串行显存协同与隐私边界**：空闲启动不拉起 `llama-server`，生图前自动卸载本地文字模型，默认空闲 120 秒自动释放显存。对话默认仅存内存，退出即清；11 份预设保存在 `Config\DirectorPresets\`，升级与卸载均保留用户编辑。

### 中断恢复与版本选择

- 每轮对话最多保留 8 个版本；切换较早轮次时，后续对话自动保存为分支。
- 生成中断或断流后保留可复制、可续写的片段；服务过滤的结果只能复制或重新生成，原有完整稿和确认状态保留。
- 版本对比支持行内与并排查看，复制保留原文；漏词、重复段落和多余标题提醒仅在本地显示，不改写正文。

## 一头蓝鲸，从黄昏游到冬夜

![千问画室运行在 GTX 1070 上，海岛灯塔主题，蓝鲸从海湾上空经过。](docs/tide.png)

点 **继续编辑**，要求保留构图、改变天气和光线。下面两张图来自同一台 GTX 1070 8 GB 电脑，分辨率均为 768 × 768。

| 01　文生图 · 海湾落日 | 02　图生图 · 蓝绿暮色 |
|:---:|:---:|
| ![云海、鲸和灯塔](docs/sunset.jpg) | ![同一构图的雪夜编辑](docs/winter.jpg) |
| 一头巨大的蓝鲸在云海上空悠然游弋，夕阳为鲸鱼镀上金色轮廓。 | 保留蓝鲸、灯塔和村庄的位置，把黄昏换成冬夜，屋顶覆雪，窗户亮起暖光。 |

画面保留了鲸、灯塔和帆船，天空转为蓝绿色。提示词里的积雪和月亮没有清晰出现。

[完整提示词与操作步骤](docs/guide.md) · [查看原图和结果切换](docs/edit.gif) · [上一版实机案例](docs/screenshot-main.png)

## 从第一次启动到专业设置

| 按硬件推荐配置 | 双参考图 | 专业模式 |
|:---:|:---:|:---:|
| [![按硬件推荐配置](docs/setup.jpg)](docs/setup.jpg) | [![双参考图](docs/two.jpg)](docs/two.jpg) | [![专业模式](docs/pro.png)](docs/pro.png) |
| 根据显卡、驱动和内存选择运行包，扫描已有文件。 | 分别指定构图和配色参考，支持拖放和粘贴。 | 调整尺寸、步数、采样器、种子和批量张数。 |

## 七套主题，随时切换

<div align="center">

[![七套主题实际窗口轮播](docs/themes.gif)](docs/gallery.md)

[晨雾山川](docs/mist.jpg)　 [海岛灯塔](docs/tide.jpg)　 [深海潜航](docs/sea.jpg)　 [赤月灯影](docs/moon.jpg)　 [雪夜小镇](docs/snow-idle.jpg)　 [陶釉暖夜](docs/kiln.jpg)　 [经典墨色](docs/graphite.jpg)

[查看全部高清截图及三档动效](docs/gallery.md)

</div>

## 第一次使用

1. 运行安装程序，或完整解压免安装版并打开 `QwenDesk.exe`。使用前请阅读声明。程序未签名，请核对 [SHA-256 清单](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/SHA256SUMS.txt)。
2. 选择画室专用目录。复用本机 ComfyUI 时保留原目录，向导只列出还需下载的文件；第 2 步检查生图资源，第 3 步可选本地 Qwen4、在线 API 或暂不启用。
3. 保留硬件推荐和试跑校准。完成后在提示词框输入描述，按 `Ctrl + Enter` 生成，或点击 `✨ AI 润色` / `💬 视觉导演` 精修提示词。批量结果用 `←` / `→` 切换。

**V4.0 Beta2** 支持可选 AI 视觉导演（本地 Qwen4 + 在线 OpenAI 兼容 API 双引擎同构、11 份可定制预设、显存串行协同与 120 秒空闲卸载），保留 V3.1.4 全部生图、主题、升级与安全边界。 [升级说明](UPGRADE.md) · [使用手册](README.txt) · [报告问题](https://github.com/NPRMB/QwenStudio/issues/new/choose)

[![Windows 构建与离线检查](https://github.com/NPRMB/QwenStudio/actions/workflows/build-test.yml/badge.svg)](https://github.com/NPRMB/QwenStudio/actions/workflows/build-test.yml)

V4.0 Beta2 已通过 428 项离线检查，57,627 行请求对照记录与 beta3 逐字节一致。在 GTX 1070 8 GB 上实测了本地润色、重写、微调、停止后续写，以及应用并生成 1024×1024 图片。详见 [升级说明](UPGRADE.md)。

这是独立开发的非官方项目。MIT 许可适用于画室自身代码，模型和第三方依赖适用各自条款。模型仅限非商业研究与评估，商业使用需另行授权。[许可详情](NOTICE.txt)

据[指定量化模型发布页](https://huggingface.co/abenzerps/Qwen-Image-2.1-Turbo-Quantized)，Qwen-Image 2.1 Turbo 原生支持无审查生图，未内置安全检查器或内容过滤器。画室也不额外过滤提示词或审核成图。请先阅读 [使用须知正文](Notice.cs) 和 [窗口中的范围说明](Notice.xaml)。本地勾选是自我声明，不进行身份核验。

**首次接手请先读 [开发交接手册](HANDOFF.md)**。内含代码导航、设计取舍、历史问题、驱动兼容矩阵和发布步骤。Agent 入口见 [AGENTS.md](AGENTS.md)。安装器和发布流程见手册第 12 节，赞助页和社交链接见第 13、14 节。

Windows x64 / NVIDIA 独显专用的 WPF 本地生图前端和首次启动向导。界面、环境检测、安装编排、任务 API 客户端和资源管理代码在本目录。无需 Visual Studio，源码包不含本机配置、私有图片、权重、Python 或 ComfyUI 运行环境。

## V4.0 Beta2 发行文件

| 文件 | 用途 |
|---|---|
| [QwenStudio-4.0.0-beta2-Setup.exe](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Setup.exe) | 中文安装向导、当前用户快捷方式、覆盖升级、Windows 卸载入口 |
| [QwenStudio-4.0.0-beta2-Windows-x64.zip](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Windows-x64.zip) | 解压后启动，保留原来的免安装环境向导 |
| [QwenStudio-4.0.0-beta2-Source.zip](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/QwenStudio-4.0.0-beta2-Source.zip) | 画室、视觉导演与安装器源码、11 份预设、素材、编译脚本、许可与开发交接 |
| [SHA256SUMS.txt](https://github.com/NPRMB/QwenStudio/releases/download/v4.0.0-beta2/SHA256SUMS.txt) | 三个发行文件的 SHA-256 |

同一轮完整发布使用同一个 QwenDesk.exe。两个版本都不含生图模型、文字模型、llama.cpp、Python 或完整 ComfyUI。来源和使用范围见 [组件说明](NOTICE.txt)。软件未签名，请核实发行来源。

先退出旧画室。首次从免安装版迁移时，选择含 Studio 和 Config 的原数据根目录可沿用旧数据。另选空目录不会自动带入原设置和作品。安装版不需要再到向导内选安装位置。请勿同时用两种程序管理同一目录。

### 构建发行包

在解压后的 src 目录内使用 Windows PowerShell 5.1 或 PowerShell 7。需要 .NET Framework 4.8。构建安装包另需 [Inno Setup](https://jrsoftware.org/isdl.php) 的 ISCC.exe，本次使用 6.7.3。可设置 ISCC 环境变量，或传入编译器绝对路径。

~~~powershell
.\release.ps1 -Target All
.\release.ps1 -Target Setup -ISCC 'D:\Tools\Inno Setup 6\ISCC.exe'
.\release.ps1 -Target Portable
.\release.ps1 -Target Source
~~~

第一行生成所有成品，其余三行用于按需构建。默认写到源码目录的同级 dist，可用 -Destination 指定其他输出目录。临时文件在同级 build 内。打包脚本不自动运行安装包或主程序。详见 [安装器说明](installer/README.md)。

## 3.0.3 驱动兼容性

Catalog 按驱动 API 返回的 CUDA 版本和设备的计算能力筛选已锁定的两个运行包。沿用本应用 SM 6.0 起的支持范围。SM 6.x 和 7.0 使用 cu126，SM 7.5 至 9.x 根据驱动能力选择 cu126 或 cu130，SM 10.x 及以上只提供 cu130。12.0 至 12.5 驱动在适用的显卡上允许尝试 12.6，提示小版本兼容的限制。最终以实际节点加载和推理结果为准。

旧配置在快速启动前重新检查。自动模式可选用其他兼容的现有便携目录或经清单校验的运行包。手动指定版本时只找该版本。Python 由所选便携包提供。多 GPU 设备分别判断所选显卡的架构与容量。检测失败时保留错误信息，不按型号猜测驱动能力。

参考 [PyTorch 2.14 支持矩阵](https://github.com/pytorch/pytorch/blob/v2.14.0/RELEASE.md#pytorch-cuda-support-matrix) 和 [NVIDIA 小版本兼容说明](https://docs.nvidia.com/deploy/cuda-compatibility/latest/minor-version-compatibility.html)。

## 直接复用

向导默认选择「优先直接复用」。SharedRuntime.cs 检查环境、GGUF 节点和依赖，使用经确认的外部解释器以及已核验的原始模型路径。独立部署为可选项，目录不可信时选「独立部署 · 仅原包」。各模式共用硬件推荐和 ComfyUI API，但写入位置分开。

Plan.Engine 永远指向受管理的私有目录。Plan.Runtime 指向实际执行位置。直接复用时，Plan.Work 是画室数据目录中的 Workspace。后端以 Workspace 为工作目录，用 --base-directory、用户目录和临时路径映射隔离生成结果、数据库和缓存。原始安装是信任边界，外部代码并未沙箱化。移除源文件、改变模型标识或环境不兼容时需复查。不同模式不自动迁移图片。

## 首次检测

- 向导在硬件页后台预查已安装环境、手动来源、下载目录、上一次命中的本地路径与常见模型目录。进入资源页时才对未满足的方案启用全盘查找。普通启动仍走已配置环境的快速检查。
- Discovery.cs 分组件匹配。LocalDisks.cs 使用 Windows 目录元数据、按物理盘分组的有限并行遍历及取消令牌。WMI 映射失败时未识别的卷依次扫描。自动遍历可用的本机固定盘，不追踪重解析点、云占位、回收站或系统卷信息，不申请管理员权限。标准的本地 extra_model_paths.yaml 简单路径由快速检查读取，复杂配置可手动指定目录。
- ResourceIndex.cs 仅在启动器旁保存正向命中的路径和文件标识。对同一卷、文件 ID、长度、创建/修改/变更时间、清单摘要均一致的项可以快速展示。配置流程逐项重新验证，进程内可复用未改变文件的 SHA-256。目录版 ComfyUI 只检查必要文件和版本，须由用户确认信任来源。选用原包则按清单验证目录外的压缩文件。
- WizardSearch.cs 提供扫描进度、停止、下载与安装空间估计。停止后保留已确认的项目。文件夹定时器不会触发完整磁盘遍历。自动发现不切换选中的模型和设备推荐。

## 使用

通常直接双击 Setup.exe。若选择免安装版，请使用 Windows ZIP。完整解压后双击 `QwenDesk.exe`。安装流程见 [README.txt](README.txt)，第三方许可和模型使用范围见 [NOTICE.txt](NOTICE.txt)。本应用没有在线更新、遥测或模型镜像。只导入可信的便携环境，已有 Python 环境可能包含第三方可执行代码。

## 编译

使用 Windows 10/11 x64 和 .NET Framework 4.8，PowerShell 中在本目录运行以下命令。

```powershell
.\build.ps1
.\out\QwenDesk.exe
```

如需手动打开配置向导，使用 `QwenDesk.exe --setup`。也支持 `--repair`、`--calibrate`，三者都打开向导，实际变更前仍要选择配置。已启动画室时，从主题菜单进入环境管理即可。技术栈为系统自带 .NET Framework x64 C# 编译器、WPF、System.Management、HttpClient、WebSocket 和 Win32 Job Object。

## 测试

```powershell
.\build.ps1 -Test -Destination test-out
.\test-out\QwenDesk.exe
```

无参数的测试程序使用隔离的无执行能力样本验证空盘、分散文件、损坏文件、缓存失效、取消、额外模型路径和独立导入流程。同时验证固定仓库、两个设备方案、校准与文生图、图生图及 PNG 工作流正确切换加载器。测试版不是发行版，切勿将 test-out 作为下载包。需要运行安装集成测试时，指定独立且以 TEST-ONLY 结尾的目录，不要使用正式用户环境。

```powershell
.\test-out\QwenDesk.exe --scan D:\Qwen-TEST-ONLY D:\Downloads
.\test-out\QwenDesk.exe --install D:\Qwen-TEST-ONLY D:\Downloads 512
```

`--install` 会在测试目录安装完整环境，启用本机 GPU 试跑，测试夹内的启动器为测试程序。测试结束后可手动移除测试目录。

检测测试入口，不执行发现的程序。下列第一条按真实显卡方案扫描，第二条使用模拟 4080 所需组件。缺项时会扫描本地所有固定盘，测试索引只写入 test-out。

```powershell
.\test-out\QwenDesk.exe --discover
.\test-out\QwenDesk.exe --discover-modern
```

## 实现说明

- Catalog.cs 通过 CUDA 驱动和 NVML 枚举设备。用架构、驱动能力、显存、内存选出初始方案，设备指纹保存在安装目录中。核验下载版本时检查原始发布元数据，不把最新版本自动用于用户。
- Wizard.cs、Wizard.xaml 与 WizardDirector.cs 管理五步界面及下载目录复查。Deploy.cs 负责 SHA-256、独立部署、必要依赖、模型链接或复制。独立模式下已有环境只作为复制源。模型硬链接会共享文件内容。
- StudioSetup.cs、Calibration.cs 和 Program.cs 管理配置、节点核验和逐级校准。可选试跑使用 8 步 Euler 和临时预览，识别到显存不足时保留已实测成功的小尺寸。即时峰值由 ComfyUI 报告的设备总量和空闲量估算。它包括其他应用的占用。
- 专业模式仅在本次会话生效。推荐模式按设备方案选择已验证的 GGUF 或 Safetensors 权重和匹配的加载器。使用自定义步数、CFG 或采样器可能导致画质变差。
- 每个 V3 后端使用独立本机回环端口，启动器核验端口所属进程。关闭画室后回收它创建的子进程和临时会话。配置及输出目录不随清理删除。
- 本项目只允许 Catalog.cs 中列出的 abenzerps/Qwen-Image-2.1-Turbo-Quantized 固定提交。若远端文件失效或内容变更，停止导入，先复核来源、许可证、文件名、长度、摘要和运行兼容性，再更新清单与测试。
- 安装时完整校验大文件。日常打开使用硬件、标记、必要路径、体积和时间戳快速核对。重跑环境管理可复核 SHA-256。普通快速检查不能替代完整校验。

## 开源范围

画室原创代码采用 [MIT](LICENSE.txt)。本程序通过本机 HTTP 与单独获取的 ComfyUI 通信。模型权重不在 MIT 许可范围内，仅按其自身许可使用。tools 中随包提供小型解压工具和两个插件依赖，以便离线部署。

## 支持开发者

V3.1.2 在右上角的服务状态和主题选择之间增加一颗珊瑚色爱心。点击爱心或主题菜单底部的“支持开发者”均可打开同一页面。静态模式不播放动画，节能模式只保留悬停反馈，完整模式增加低频的空闲动效。

如果画室帮你把想象变成了作品，欢迎请开发者喝杯咖啡。分享你的创作、提出改进建议，也是一份支持。赞助完全自愿，所有功能免费开放。

<details>
<summary>查看微信支付和支付宝收款码</summary>

| 微信支付 | 支付宝 |
| :---: | :---: |
| <img src="./Support/wechat.png" width="200" alt="微信支付收款码"> | <img src="./Support/alipay.png" width="200" alt="支付宝收款码"> |

金额随心。请在支付应用中核对收款方后再确认。赞助不附带模型商业授权。

</details>
