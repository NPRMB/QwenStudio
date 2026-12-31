# 千问画室 V4.0 Beta2 无审查版 开发交接

这份文档给接手源码的人和编程 Agent。所有路径以本文件所在的 `src` 为起点。没有原作者的电脑、聊天记录或本地模型，也能阅读、改界面和编译。要实际生成图片，仍需匹配的 NVIDIA 设备、驱动、ComfyUI 和模型。

## 1. 接手的前十分钟

1. 先读 [README](README.md)、[用户说明](README.txt) 和本节。确认用户想改的是首次配置向导、日常画室、推理流程，还是部署行为。
2. 看 [Program.cs](Program.cs) 和 [StudioSetup.cs](StudioSetup.cs)。同一个 EXE 会根据参数和本机配置进入向导或主窗口。只改主窗口，首次启动时可能完全看不到改动。
3. 看 [Contracts.cs](Contracts.cs)。`Rig` 表示本机设备，`Plan` 是选择的方案，`Asset` 是发布清单条目，`Item` 是本机发现结果，`Saved` 的定义在 StudioSetup.cs。
4. 按下表找入口。先确认正在编辑的是源码，正在启动的是哪一份 EXE，用户的运行数据在哪个目录。
5. 只编译时在 Windows PowerShell 中执行下列命令。使用全新的输出目录，避免把上次启动生成的索引带入发行包。

```powershell
# 当前目录应能看到 build.ps1 和 panel.xaml
.\build.ps1 -Destination ..\build-local
```

产物入口为 `..\build-local\QwenDesk.exe`。源码用系统 .NET Framework 4.8 x64 的 csc（`v4.0.30319`）、WPF 和标准库，**必须严格按 C# 5 语法维护**（禁止使用 `$""` 字符串插值、`?.` 空条件、`nameof`、`out var` 等 C# 6+ 语法）。没有必须打开的 .sln。当前构建脚本会检查随包 `7zr.exe` 的摘要以及所有含非 ASCII 字符源码的 UTF-8 BOM。

| 想改什么 | 从这里开始 | 容易漏掉的联动 |
|---|---|---|
| 窗口、控件、排版 | [panel.xaml](panel.xaml)、[App.cs](App.cs)、[View.cs](View.cs) | 部分控件由代码创建；按名称查找控件，无编译期类型绑定 |
| 首次安装、扫描和下载提示 | [Wizard.xaml](Wizard.xaml)、[Wizard.cs](Wizard.cs)、[WizardSearch.cs](WizardSearch.cs) | 预查、终止、文件夹复查、占用估算、信任确认 |
| 主题、背景、动态效果 | [Themes.cs](Themes.cs)、[Scenery.cs](Scenery.cs)、[Motion.cs](Motion.cs) | 主题键、动态资源、场景绘制、安装时复制资产 |
| 驱动、显卡、模型推荐 | [Catalog.cs](Catalog.cs)、[Contracts.cs](Contracts.cs) | 重新检测、切卡、旧配置快速启动、手动锁定版本 |
| 发现与校验文件 | [Discovery.cs](Discovery.cs)、[LocalDisks.cs](LocalDisks.cs)、[ResourceIndex.cs](ResourceIndex.cs) | 分组件匹配、候选顺序、取消、索引失效 |
| 直接复用或独立部署 | [SharedRuntime.cs](SharedRuntime.cs)、[Deploy.cs](Deploy.cs) | 目录归属、硬链接、切换和失败回滚 |
| 启动、显存、日志、退出 | [Backend.cs](Backend.cs)、[SessionStorage.cs](SessionStorage.cs)、[Calibration.cs](Calibration.cs) | 实际 GPU、私有端口、子进程树、临时会话 |
| 生图、队列、批量、预览 | [Generation.cs](Generation.cs)、[Batch.cs](Batch.cs)、[LiveProgress.cs](LiveProgress.cs) | WebSocket 进度和 HTTP 最终状态、任务 ID、种子 |
| 断线重连、任务找回、任务栏 | [Outage.cs](Outage.cs)、[Taskbar.cs](Taskbar.cs) | 任务 ID、runSerial、批量种子顺序、取消和强制停止 |
| 图生图、双参考图 | [Editing.cs](Editing.cs)、[EditWorkflow.cs](EditWorkflow.cs) | 拖放、粘贴、尺寸、参考图副本、可编辑工作流 |
| 专业参数 | [Professional.cs](Professional.cs)、[ProGraph.cs](ProGraph.cs) | 推荐模式、节点替换、负面提示词、步数和噪声序列 |
| AI 视觉导演规则与会话 | [DirectorContracts.cs](DirectorContracts.cs)、[PromptCatalog.cs](PromptCatalog.cs)、[PromptComposer.cs](PromptComposer.cs)、[DirectorSession.cs](DirectorSession.cs)、[DirectorSnapshot.cs](DirectorSnapshot.cs)、[TextAssets.cs](TextAssets.cs)、[DirectorSettings.cs](DirectorSettings.cs) | 11 份无 BOM 预设、3200 路由组合、双分片校验、`director.json` |
| 本地/在线文字引擎与 GPU 协同 | [SseParser.cs](SseParser.cs)、[SecretStore.cs](SecretStore.cs)、[TextBackend.cs](TextBackend.cs)、[LlamaClient.cs](LlamaClient.cs)、[RemoteOpenAiClient.cs](RemoteOpenAiClient.cs)、[InferenceCoordinator.cs](InferenceCoordinator.cs) | UTF-8 分片 SSE、DPAPI 密钥、`--api-key-file`、串行 GPU 与 120s 空闲卸载 |
| 视觉导演界面与向导集成 | [Director.xaml](Director.xaml)、[DirectorView.cs](DirectorView.cs)、[WizardDirector.cs](WizardDirector.cs)、[panel.xaml](panel.xaml) | 7 主题动态资源、3 档动效、焦点与热键隔离、向导第 1 步非阻塞 |

## 2. 为什么这样设计

目标是让小显存电脑也能通过一个本地桌面窗口完成创作。早期试过 stable-diffusion.cpp 命令行路线，最终使用 ComfyUI 承担模型加载、显存与系统内存之间的调度、采样和解码。维护者不需要再装一套命令行引擎。WPF 界面直接调用本机服务，不要求用户先开 ComfyUI 网页，也不依赖浏览器承载主界面。

- **开箱体验。** 日常双击启动，隐藏控制台和网页。首次缺文件时由用户点击链接并用浏览器下载。安装后本机推理无需模型服务账号。分发包小，因为大模型和完整 Python 环境不在里面。
- **推荐和专业分开。** 默认提供能稳定工作的基础操作，高级设置收起。专业参数仅本次会话有效。正常重开时提示词和预览留空，不回填测试猫图，不自动显示上一张成图。尺寸、随机开关、种子、主题和动效档位可以记忆。
- **尊重已有环境。** 能直接复用就不要复制几个 GB。不能复用时解释原因和预计空间，让用户决定是否独立部署。不要在外部 Python 中偷偷装包、换 torch 或改节点。
- **保留用户作品。** 停止、退出、修复或切换模式时，原图和输出属于用户。只清理由程序登记、能验证归属且已不在使用中的临时数据。
- **当前范围。** Windows x64、NVIDIA 独显、本地 Qwen-Image 2.1 Turbo。AMD、其他操作系统、云端推理和任意模型市场均未作为这个版本的支持目标。

## 3. 启动流程和目录边界

```text
Program.Main → 单实例互斥 → Desk.FirstNotice → StudioSetup.Start
  ├─ 硬件、版本、必要文件和已保存配置可用 → RunDesk → Desk
  └─ 首次使用、配置失效或明确要求配置 → Wizard.Guide
       → 硬件推荐 → 资源检测 → 确认来源 → Deploy.Install
       → StudioSetup.ValidateAndSave → Calibration.Run → 保存配置 → 进入画室
```

`--setup`、`--repair`、`--calibrate` 都进入配置流程。不要假设它们会无人值守地自动修复。已经启动时，可从画室主题菜单进入环境管理。调试时若双击第二份程序却回到原窗口，先检查单实例互斥和进程路径。

### 三种容易混淆的位置

| 位置 | 用途 |
|---|---|
| 发行包解压目录 | 初始启动器、Scenes、tools、说明和图标。使用后可能多出 Studio.home、Studio.resources.json 或启动错误日志。 |
| 画室数据目录 Home | 由用户选定。Studio 中是安装后的启动器，Config 中存放配置，Workspace 或 Engine 中是运行数据。 |
| 外部便携版根目录 | 通常直接包含 ComfyUI 和 python_embeded 两个文件夹。拼写是 python_embeded。共享模式依赖它继续存在。 |

`StudioSetup.Locate` 会考虑安装后的 Studio 目录、初始启动器旁的 `Studio.home` 指针和默认位置。路径不能硬编码成原开发机盘符。更新解压目录的 EXE 不一定会更新桌面快捷方式所指的 EXE。排查“明明改了却没生效”时先查快捷方式目标和窗口版本。

```text
<Home>/
  Studio/                   安装的程序、主题、工具
    runtime/                ComfyUI.log、llama-server.log、轮转日志、references.list、sessions/、llm-sessions/
  Config/                   hardware.json、environment.json、models.json
                            recommended.json、settings.json、director.json、director.secret
    DirectorPresets/        11 份可编辑视觉导演预设副本（升级与卸载清理设置时保留）
  TextEngine/               可选画室自管文字引擎运行包（带 .qwen-data-v3；外部模型目录仅只读引用）
  Workspace/                直接复用模式的 input、output、user、custom_nodes、models
  Engine/                   独立部署模式的 python_embeded 和 ComfyUI
    ComfyUI/output/         独立模式的成图
```

两种目录可能因切换模式而并存。查 `Config/environment.json` 的 mode 和 runtime，再看当前 `Plan`。输出不会自动迁移。不要仅凭目录存在判断当前模式。不要把整个数据目录发给其他人。

- `Plan.Engine` 永远指向画室自己的 Engine。部署、交换目录和回滚只操作受管理的位置。
- `Plan.Runtime` 决定使用哪一个 Python 和 main.py。直接复用时是外部目录。
- `Plan.Work` 决定本次输入、输出和用户数据位置。直接复用时是 Workspace，独立模式下是 Engine/ComfyUI。
- `recommended.json` 是通过环境检查后保存的推荐方案；`settings.json` 是用户日常偏好。更换设备、驱动或模型时先判断旧方案能否继续使用，不要把全部用户偏好一并重置。

## 4. 硬件选择与 3.0.3 的改动

关键路径为 `Catalog.Devices → Inspect → Compatible → Recommend`。使用 CUDA 驱动 API 报告的版本，NVML 可补充驱动名称和显存。区分驱动支持上限、系统中安装的 Toolkit 和便携包自带的 PyTorch CUDA 运行时。没有系统 Toolkit 并不意味着缺失本地运行包。

下表描述应用当前的筛选规则，不能保证每个型号和驱动组合都能完成推理。

| 计算能力 | 当前策略 |
|---|---|
| 未读到或低于 SM 6.0 | 拦截并说明检测失败或超出支持范围 |
| SM 6.0 至低于 7.5 | 使用 cu126，驱动报告版本至少为 12.0 |
| SM 7.5 至低于 10.0 | 可用 cu126。驱动报告至少 13.0 时也可选 cu130 |
| SM 10.0 及以上 | 当前清单只提供 cu130，不能随意退到 cu126 |

cu126 对应 Python 3.12.10；cu130 对应 Python 3.13.14。驱动仅报告 12.0–12.5 时，cu126 属于有条件尝试，可能遇到 PTX 或新功能限制。无法检测时不能只凭显卡商品名判定驱动可用。硬件指纹不包含瞬时空闲显存和驱动小版本，所以 **快速启动也必须重新检查兼容性**。

双版本可用时，新装推荐 cu130，自动模式可采用已识别的兼容环境；手动指定后不应再自动换包。追踪 `Plan.AutoEngine`、`Catalog.Alternate`、`Discovery.TryEngine/TryFile` 和 `Wizard.ShowItems`。候选出现不等于已经选中。最终条目的版本、计划、估算、安装和持久化配置必须一致。

### 真实触发场景

3.0.2 把较新的显卡直接指定为 cu130。一台 RTX 3060 Laptop 6 GB、系统内存 32 GB、驱动 560.94 的电脑报告 CUDA 12.6，导致下一步被禁用。3.0.3 预期选择 cu126、Q4_0、INT8 编码器和 768 × 768。这个结果是按代码推导的，尚未收到该机成功出图的记录。

### 容量推荐

`Catalog.Recommend` 先按总显存选择模型，单位是 MiB。低于 7680 选 Q4_0，之后依次以 9728、11776、15360 为分界选 Q4_K_M、Q5_K_M、Q6_K、INT8。旧架构和低系统内存另有降档。显存达到 31744 MiB 且系统内存达到 47104 MiB 才默认选 BF16 编码器。显存至少 7680 MiB 且系统内存至少 18432 MiB 时默认 1024；否则显存至少 5632 MiB 选 768，再低选 512。

空闲显存和空闲内存用于提醒，避免开个浏览器就永久改变推荐方案。校准从 512 逐级尝试到目标尺寸，保留成功结果；若跳过试跑，只能说明服务和必要节点通过检查。不能把下载体积直接当成峰值显存需求。

## 5. 资源发现、信任与部署

**模型来源约定**：模型、文本编码器、VAE 只用 [abenzerps/Qwen-Image-2.1-Turbo-Quantized](https://huggingface.co/abenzerps/Qwen-Image-2.1-Turbo-Quantized)。版本由 `Catalog.Revision` 固定。不能在链接失效时静默切换到其他官方版、镜像或第三方量化。ComfyUI 便携包和 city96 节点另有固定来源，详见 [Catalog.cs](Catalog.cs) 和 [NOTICE.txt](NOTICE.txt)。

1. 首屏后台预查。进入资源页后优先找指定来源、已安装环境、正向索引和常见位置。缺项才扩展到可访问的本地固定盘，找到所需项提前停止。扫描不应执行发现的 Python。
2. `LocalDisks` 读取目录元数据，按物理盘分组控制并发。不追踪重解析点、云端占位或回收站。路径超长、权限、目录链接、移动盘及复杂 YAML 都可能导致漏检。支持手动选择便携根目录或下载文件夹。
3. 大文件按扩展名、长度和 SHA-256 验证。同名可能损坏，带“(1)”后缀也可能内容正确。**能识别不一定能直接复用**，外部模型文件名必须符合工作流要求。对于改名文件，独立模式可按标准名称整合。
4. `Studio.resources.json` 只记录命中信息。文件 ID、卷、大小、写入和变更时间参与判断。索引不能代替安装校验，也不能作为允许执行程序的凭据。按住 Shift 点击重新检测可以忽略磁盘索引。停止时保留已经确认的项，下载目录的周期复查不能启动全盘遍历。
5. `Deploy.CanShare` 要求匹配的外部运行目录、模型文件名以及需要时的 GGUF 节点和依赖。复用时用已确认的解释器，临时会话写入 paths.yaml，重定向模型目录、输入、输出和 user。目录版本检查不证明第三方代码安全，只运行用户信任的程序。
6. 独立部署可以复制可信的兼容便携环境，或选“独立部署 · 仅原包”。后者限定运行包来源，仍允许复用合格权重。独立目录的节点依赖通过随包 wheel 离线安装。同卷优先硬链接，失败再复制。硬链接共享内容，原地修改会影响另一端。
7. 校验、临时展开、启用、保存推荐是不同阶段。保留 `CheckHome`、`CheckPrivate`、`NoLinks`、目录标记和 `Swap` 回滚路径。不要把现有 ComfyUI 当成 Home。升级残留的 Engine.previous-* 需要确认归属和恢复需求后再处理。

**三个数字分开显示**：待下载的网络流量、安装盘预计新增量、可硬链接的模型量。曾经出现过“已找到全部文件，却还要 6 GB”的问题。原因是旧版连解释器和 torch 一起复制。3.0.2 起才有真正的直接复用。当前共享安装估算为 15 MB，不含发行压缩包、解压副本、图片和运行时缓存。

## 6. 从用户点击生成到 PNG 保存

```text
Desk.Generate → Batch.cs / SubmitPicture → Generation.cs / Payload
  → 文生图基础模板 → 按需 MakeEditGraph → Customize
  → 本地 HTTP 提交 → LiveProgress 与 Poll → ReadResult → PictureReady
```

### 两套工作流要一起改

[workflow.json](workflow.json) 是执行用的 API 图。[workflow-ui.json](workflow-ui.json) 是随 PNG 元数据保存的编辑器图。它们是起点，最终实际任务还会被 C# 动态改写。不要只改模板，也不要只改前端控件。

| 基础节点 ID | 职责 | 修改时注意 |
|---|---|---|
| 1、2、3 | 主模型、文本编码器、VAE | GGUF 使用 UnetLoaderGGUF，原生权重使用 UNETLoader。文件名和加载器必须匹配。 |
| 4、5 | 文本和空 latent | Payload 写入提示词、宽高，编辑模式会变换图结构。 |
| 6、7、8 | 引导、采样器、ManualSigmas | 推荐路径为 BasicGuider、Euler、8 步。9 个 sigma 边界定义 8 个区间。 |
| 9、10 | RandomNoise、SamplerCustomAdvanced | 写入实际种子。采样进度依赖节点 10。 |
| 11、12 | 解码和保存 | 校准使用临时预览；正式任务要能从历史记录定位已保存图片。 |

- **编辑模式**：支持原图和第二张参考图。Editing.cs 负责读取、拖放、剪贴板、尺寸和临时副本。EditWorkflow.cs 将节点 4 改成 TextEncodeQwenImage21，连接 LoadImage、QwenImage21Cache，并重建编辑器连线。不要把它简化成普通文生图加一张预览。
- **专业模式**：Professional.cs 的 Tuning 保存本次会话的选择；ProGraph.cs 同步调整执行图与编辑器图。CFG 大于 1 才加入负向条件和 CFGGuider。仅添加负面提示词文本框不会使它生效。改步数时同时核对 NoiseSchedule 和 PNG 中的 ManualSigmas。
- **批量**：当前一次选择 1–8 张，依次提交，实际种子按起始值加序号。不要直接把 latent 的 batch_size 改成 8；低显存设备的内存压力和结果分页逻辑都会变化。相同种子有助于比较，同一数值不能保证跨设备逐像素相同。
- **结果路径**：ReadResult 取返回的文件名并结合本地 output。若新增按日期分目录保存，应一起处理 subfolder、目录越界、预览、打开位置和批量翻页。不要直接拼接未经检查的服务端路径。
- **隐私**：界面重开不回填提示词，PNG 里仍可能带提示词、种子、节点和工作流。编辑副本被清理后，重新执行旧 PNG 中的工作流可能需要重新选图。

### 后端和取消

Backend.cs 为画室创建本地回环服务和专用端口，使用 Windows Job Object 管理进程树。查看 `StudioSetup.PortBase`，不要把早期调试时的 8188 写死。复用的是运行文件，画室仍启动自己管理的进程。若用户另开 ComfyUI，两套服务可能同时占用显存。

Generation.cs 用 system_stats、prompt、history 等接口判断状态。LiveProgress.cs 处理实时消息和可选预览。WebSocket 消息丢失时仍需允许 HTTP 轮询完成任务。取消应限定到当前 prompt_id，兼顾排队删除和运行中断。旧任务的迟到消息不能覆盖新结果。

SessionStorage.cs 给每个后台会话单独分配临时目录和占用标记。Backend.cs 的日志轮转阈值为 1 MiB。Editing.cs 只清理登记在 references.list 且路径、创建时间、内容摘要符合预期的临时 PNG。无法确认归属、文件占用或队列仍有任务时，保留或稍后重试。退出时不能按名字结束所有 python.exe，也不能清空共享环境的 input、output 或 temp。

## 7. 界面和像素级改动

先确认用户指的是向导还是画室。两者各有 XAML 和代码，界面资源编译进 EXE，单改运行目录旁边的 XAML 不会自动生效。

| 需求示例 | 建议改法 |
|---|---|
| 主按钮上移 4 个单位 | 在 panel.xaml 查 Name="generate"，核对父级 Grid、Margin 和相邻控件。按钮文字还会由 Generation.Refresh 更新。 |
| 调整资源卡片间距、缺项颜色 | 查看 Wizard.ShowItems 的动态 Border、DockPanel 和右侧状态控件。只找 Wizard.xaml 容易漏掉。 |
| 增加第八个主题 | 同步 Themes 的主题键和色板、Scenes 素材、Scenery 的场景分支、build.ps1 复制规则、StudioSetup.InstallLauncher 的安装文件清单。考虑旧设置回退。 |
| 改三档滑块 | Motion.cs 负责拖动、吸附和档位。同步检查鼠标、键盘、当前主题颜色以及场景动画是否停止。 |
| 增加专业选项 | 同步 XAML、Tuning、初始化、提交、恢复推荐、执行图和编辑器图，再核对校准是否仍代表推荐路径。 |

实际有七套主题。mist 晨雾山川、tide 海岛灯塔、sea 深海潜航、moon 赤月灯影、snow 雪夜小镇、kiln 陶釉暖夜有 PNG 背景；graphite 经典墨色没有第七张背景图。源码包含最终 PNG 和 ICO，没有分层 PSD、原始矢量设计稿或完整字体工程。

原始设计希望画布和提示词是主角。专业项默认折叠，动效分静态、节能、完整三档。早期参考过其他应用的滑块，最终要求与本软件主题融洽，且三个档位能看出差别。静态应停止无用的持续绘制；节能优先保留操作反馈；完整动效也不应阻塞生成和取消。性能变化需要测量，不能只凭肉眼断言没有开销。

WPF 以设备无关单位排版。100% 缩放下 1 单位通常对应 1 个物理像素，150% 下可能落在非整数边界。需要精确对齐时检查布局取整、像素吸附、变换、字体回退和实际显示缩放。明确截图的窗口尺寸、DPI、主题和控件状态后再对比。

## 8. 维护中出现过的问题

| 症状 | 已知原因及排查顺序 |
|---|---|
| 每次开机带猫图和英文提示词 | 早期测试数据曾被当成启动内容。查 App.Init、Restore、预览初始化和测试资源，保留空白启动。 |
| 原电脑有全部模型，向导仍显示 0/5 | 3.0 只查下载目录和指定来源。查当前需要的 Asset.Id、来源目录、文件长度、哈希和扫描是否已停止。 |
| 缺一个文件导致反复扫盘 | 文件夹复查与全盘搜索必须分开。检查 Scan 的 auto 参数、计时器和取消状态。 |
| 机械盘拖慢其他盘 | 同一物理盘的分区顺序读取，不同物理盘有限并行。不要每个目录都创建任务。第二次扫描可能享受系统缓存。 |
| 切换复用选项后列表没变 | 早期只监听鼠标点击，辅助功能改变状态时不会触发。当前使用 SelectionChanged，注意初始化时的 reading 和 changingSource。 |
| 解压成功但临时目录被判为非法 | 发现阶段排除 .qwen-stage-* 是合理的，校验自己的安装暂存目录需显式允许 staging。不能全局禁用路径保护。 |
| 确认复用后仍提示新增约 6 GB | 查实际选择的模式、CanShare、节点依赖和模型标准文件名。不要只改 UI 的估算数字。 |
| 驱动升级后重新要求下载 | 确认旧方案是否仍兼容，检查 saved.EngineId、当前显卡指纹、手动锁定项和是否误把 CUDA 版本写死。 |
| 已有环境和下载包同时存在 | 常见位置的可用便携环境应优先于缓存的压缩包。检查 Discovery.Sources、Run 和 Hints 的调用顺序。 |
| 主界面正常但 PNG 拖回 ComfyUI 出错 | 对照实际 API 图、编辑器图、节点编号、widgets_values 和 references.list。原参考图可能已按设计清理。 |
| 升级后运行的还是旧版 | 检查进程路径、快捷方式、Studio.home、Home/Studio/QwenDesk.exe 和单实例互斥。不要在运行时覆盖 EXE。 |

## 9. 证据边界与建议验证

| 版本 | 已有记录 | 不应推断 |
|---|---|---|
| 3.0.1 | 在 GTX 1070 电脑上探测到 5/5 项。一次首次校验约 36 秒，已有索引的资源检查约 0.1 秒。 | 不代表每台电脑冷启动都只需 0.1 秒。 |
| 3.0.2 | GTX 1070 8 GB、系统内存 24 GB、cu126 共享环境实测。512 校准 64.40 秒，1024 校准 138.98 秒，重开后正式生成 1024 PNG 用时 173.33 秒。安装数据约 13.4 MB，未复制引擎。 | 这些是历史单机记录。耗时不代表其他笔记本、其他模型或本版本基准。 |
| 3.0.3 | 已编译和打包。按发布者要求未运行应用和测试程序。 | 不能把旧版的 33 项检查算作 3.0.3 已通过，也不能声称 RTX 3060 或 4080 已实机通过。 |
| 3.1.2 | 发布者反馈：GTX 1070、RTX 4080、RTX 3060 笔记本已跑通，安装、覆盖升级和卸载均已测试。GTX 1070 截图记录 1024 × 1024 用时 02:59。RTX 4060 笔记本测试中。 | 未附逐项测试日志。不代表所有驱动、模型、附加清理选项和专业参数组合均已覆盖。 |
| 3.1.3 | 发布者反馈：已测试，未发现问题。 | 未附显卡型号和逐项测试日志。 |
| 3.1.4 | 已通过主程序、SetupSupport、Inno 安装包、免安装包、源码包完整编译，离线测试程序 43 项断言全部通过。 | 打包机未执行安装器交互界面或实机 GPU 出图；实机表现沿用相同推理链路，仍以用户硬件实测为准。 |
| 3.2.0 beta2 | 已通过主程序、SetupSupport、Inno 安装包、免安装包与源码包构建；离线测试 303/303 通过（43 项既有 + 260 项视觉导演含覆盖升级引导持久化），Python V5 ↔ C# 对比 3,200 矩阵 + 369 扩展场景 0 差异；GTX 1070 8 GB / 24 GB 内存独立测试目录实测通过 Qwen4 16K 冷/热推理（冷载 18.3s / 15.58–16.86 tok/s / 峰值显存 6953 MiB）、1.56s 卸载交接与 1024×1024 生图（基线 168.14s vs 交接后 167.51s，PNG 零对话泄漏）；18 组 WPF 实机窗口截图覆盖覆盖升级 1 步可选引导、`sizes Height="62"` 无裁切校验、内嵌提示词底栏、L1–L4、7 主题、3 档动效、125%/150% DPI 与向导非阻塞（107/107 PASS）。 | 本机未在全新 Windows PC 上跑完整交互式 Inno 安装/卸载界面，亦未在 RTX 3060 / 4080 实机复测；实测耗时仅代表当前单机 GTX 1070 配置，不代表其他显卡或驱动表现。 |
| 4.0.0 | 387 项离线检查通过，57,627 行请求对照记录与 beta3 逐字节一致。GTX 1070 8 GB 实测本地润色、重写、微调、停止后续写、图生图改写，以及应用并生成 1024×1024 图片。 | 耗时为单机记录，不代表其他硬件。 |

下一位维护者在获得测试授权后，可以按以下顺序验证。若只要求阅读、出方案或打包，遵守当次任务边界。

1. **编译与离线样本**。查看 [tests/Smoke.cs](tests/Smoke.cs) 和 [tests/DiscoveryTests.cs](tests/DiscoveryTests.cs)。测试构建的入口不同，不要把它分发给用户。

```powershell
.\build.ps1 -Test -Destination ..\test-out
..\test-out\QwenDesk.exe
```

2. **优先补驱动边界用例**。构造 Rig 时显式赋值 CudaVersion 和以 sm 开头的 Fingerprint。老的模拟数据可能没有提供驱动字段。只测 Recommend 返回的包名不足以证明向导能继续，需一起检查 Compatible、Supported、最终资源条目和保存结果。

| 输入场景 | 希望观察的结果 |
|---|---|
| SM 6.1，CUDA 12.9 | cu126，保留 GTX 1070 旧路径 |
| SM 8.6，CUDA 12.6，显存 6144 MiB，内存 32768 MiB | cu126、Q4_0、te8、768，允许下一步 |
| SM 8.6，CUDA 12.4 | 提示有限兼容，不保证推理成功 |
| SM 8.9，CUDA 13.0，已有兼容 cu126 | 自动模式可复用；手动指定 cu130 时不能被改回 |
| SM 12.0，CUDA 12.8 | 不提供 cu126，提示需要更新驱动 |
| 驱动查询失败、无独显、多卡切换 | 给出对应原因，切卡后不沿用上张卡的异步结果 |
| 保存过 cu130，当前驱动回到 12.6 | 停止旧配置快速启动，按架构重新选择 |
| 只有部分文件、重名文件、损坏包、取消后重查 | 只下载缺项，保留有效命中，不执行未获信任的目录 |

3. **实机**。先用独立的空数据目录保存测试结果，记录原环境文件清单。分开验证直接复用和独立部署。检查实际 Python 路径、模型来源、输出和数据库落点。先小图后目标尺寸，再测单图编辑、双参考、批量、取消和退出。关闭后确认私有端口释放、会话清理、原图和其他 Python 进程未受影响。
4. **界面**。使用浅色和深色主题、不同 DPI、窄窗口、键盘和鼠标。检查长路径和中文目录，特别留意错误状态下的按钮是否仍可操作。
5. **慎用带参数的测试入口**。`--discover` 和 `--discover-modern` 可触发实际磁盘枚举。`--install` 会落盘并可能启动 GPU 推理。详见 README 的测试部分，勿指向正式用户数据。

## 10. 发布给下一位开发者

- 版本变化要同时检查 App.cs 的程序集版本、两个 XAML、Program.cs、StudioSetup.cs 的快捷方式、说明文件和包名。单纯更新文档可沿用程序版本，注明源码包修订并重算摘要。
- 正式构建使用 build.ps1，不带 -Test。Windows 包来自干净的正式输出目录；源码包保留 src 顶层以及 tests、Scenes、tools、工作流和许可证。不要把 build-local、test-out、私有配置、扫描索引、模型、日志、参考图或个人图片打进去。
- 建议使用 `Get-FileHash -Algorithm SHA256` 记录安装 EXE 和两个 ZIP 的哈希。向朋友发送 Windows 包即可；二次开发使用 Source 包。不要把运行过的整套安装目录当作分发包。
- 画室自己的代码采用 [MIT](LICENSE.txt)。[NOTICE.txt](NOTICE.txt) 记录工具、依赖和权重的单独条款。源码包里的 7zr.exe 和 wheel 是随附的第三方构件。没有打包 ComfyUI、PyTorch、模型权重或第三方工具的完整上游工程。开放画室源码不会改变模型许可。
- 发布说明应把“已编译”“已通过自动检查”“已在某种硬件实测”分开记录。给下一位维护者留下修改文件、复现条件、实际结果、未验证部分和恢复方式。

### 可以直接给接手 Agent 的第一条消息

> 这是千问画室的源码。先读 src/README.md、src/HANDOFF.md 和相关实现，再根据我的具体需求修改。请保留默认推荐模式、既有模型来源和用户数据隔离。说明改动会影响哪些入口，按我指定的范围编译或验证，不要把测试版当作成品。若当前目录已是 src，请直接读取其中的文件。

## 11. V3.0.4 首次声明和品牌标识

本次只做成品编译和打包，没有启动窗口或执行测试。不要将旧版实测记录用于本版。

- [Program.cs](Program.cs) 在互斥检查和 WPF Application 初始化后调用 [Notice.cs](Notice.cs) 的 FirstNotice。正常启动、--setup、--repair 和 --calibrate 共用此入口。未同意就返回，不进入设备检测、扫描和后端启动。
- [Notice.xaml](Notice.xaml) 由 build.ps1 作为资源嵌入。使用须知共六项，正文数组在 Notice.cs。“无审查版 / UNCENSORED”是版本标识，涵盖底层模型和画室。依据为[指定量化模型发布说明](https://huggingface.co/abenzerps/Qwen-Image-2.1-Turbo-Quantized)。更换模型时重新核对，不要将当前声明套用到其他模型或外部插件。未满 18 岁或不同意请退出。勾选是用户自我确认，不是身份认证，也不替代授权或法律责任。
- 确认值由声明版本、计算机名与 Windows 用户 SID 生成摘要，保存于启动器旁的 Studio.notice，不存身份证件、生日或明文 SID。安装时向受管理的 Studio 目录同步。只有能定位到同一安装位置或本地已有记录时才能沿用。记录可被本机修改，不构成安全边界。只读目录保存失败会提示，下次可能重显。
- 修改实质性条款时提升 NoticeRevision，软件版本和条款版本分开。测试首次启动时应使用隔离目录和独立测试用户，避免改用户的真实记录。打包严禁包含 Studio.notice、Studio.home、Studio.resources.json 等本机数据。
- 声明窗口优先读已知数据目录 Config/settings.json 的主题。没有已保存主题时采用雪夜小镇。复看时直接使用当前 themeIndex。七套色板由 Themes.cs 共用，经典墨色没有背景图。主标题徽标及主题菜单按钮都调用 ReviewNotice，复看不会改变确认状态。环境向导沿用独立配色。
- 下次获准测试时检查关闭、Esc、未勾选、勾选后取消、首次确认、安装后桌面启动、条款升级、不可写目录、七主题切换及窄窗口布局。WPF 运行时加载 XAML，只编译不能证明控件布局、事件和资源加载正常。

## 12. V3.1.0 安装版、免安装版与开源发布

本版增加 Windows 注册安装和选择性卸载。依照发布要求只编译打包，未运行安装器、辅助程序、测试程序或主程序。第 9 节记录的是历史版本结果。接手者不要将“成功编译”写成“升级、卸载测试通过”。

### 构建关系

- [release.ps1](release.ps1) 是发布入口。默认 All 同时生成 Setup.exe、Windows-x64.zip、Source.zip 和 SHA256SUMS.txt。Portable 和 Source 不需要 Inno Setup，保留这两条独立构建路径。编译器发现顺序是参数、ISCC 环境变量、常见安装位置、PATH。
- [build.ps1](build.ps1) 保持原有普通程序和测试程序两种构建方式。新增 -SetupHelper，包含 installer/SetupSupport.cs，入口改为 SetupSupport，禁止与 -Test 混用。正式程序和辅助程序共享 WPF 资源、声明、设备和目录检查代码。
- [安装器目录](installer/README.md) 中包含 Inno 脚本、维护程序源文件、目录标记和翻译。主程序来自构建暂存区，同一轮 All 构建的安装版与免安装版使用相同的主程序。
- 安装器使用固定 AppId。不要随版本号修改，否则系统会生成重复卸载项。修改版本时还需同步 release.ps1、installer/QwenStudio.iss、App.cs、Program.cs、StudioSetup.cs、两个主 XAML、用户说明与分发文件名。修改声明的实质内容才需要更新 NoticeRevision。
- 增加运行资产时同步更新 build.ps1、Inno 的 Files、StudioSetup.InstallLauncher 和源码包白名单。检查源码包是否包含构建必需的新子目录，避免将个人设置或本机调试输出加入归档。

### 用户安装时的调用链

1. Inno Setup 以当前用户权限启动，检查系统和框架，临时提取 SetupSupport.exe 与雪夜背景。建议位置优先查找已有画室数据，再选择至少有 35 GB 可用空间的非系统固定盘，优先识别为 SSD 的卷，无合适位置时使用用户本地应用目录。磁盘类型识别失败时仍能手选。
2. NextButtonClick 调用辅助程序的 notice，复用 Desk.ShowNotice 和当前条款摘要。PrepareToInstall 再核对路径、进程互斥和确认记录。新确认记录保存在安装临时目录，成功后复制到目标 Studio。已认可相同版本的同机用户无需反复确认。不要通过命令参数跳过首次同意。
3. Stable AppId 管理同一用户的升级位置。首次接管免安装版时，用户选择含 Studio、Config 的数据根目录。升级不打包或覆盖用户的推荐配置、作品、模型目录或外部 Python。旧免安装解压目录及旧版快捷方式可能仍存在，迁移后应指向当前的 Studio/QwenDesk.exe。
4. Studio/.setup-v31 表示注册安装。StudioSetup.KnownHome 将其父级视为数据根，即使新用户还没有 recommended.json。Wizard 锁定安装根，隐藏第二次快捷方式选择。程序文件和快捷方式归安装器管理，环境向导只负责推理环境。若首次配置中途退出，下次打开仍进入环境向导。
5. 免安装版没有注册标记，继续使用 Studio.home 和原路径查找流程。它不能在受安装器管理的目录内重新部署。需要并存使用时选择不同的独立数据根，不能共享同一份可写配置。

### 卸载边界和后续验证建议

Inno 负责自己的应用清单和系统注册项，交互卸载前可额外选择清理数据。SetupSupport.RemoveOptions 只从其实际所在的 Maintenance 推导父目录，校验两个安装标记。绝不能从 SharedRoot、外部模型索引、下载文件夹或用户提供的任意路径推导清理目标。默认只选择已停止的临时会话、轮转日志和扫描索引。个人配置、独立引擎、清单模型及标准命名成图必须额外勾选并再次确认。保留作品、原始参考图、未知文件、引擎历史副本和目录归属标记时，磁盘上可能保留部分目录。

下一轮获准后，先在隔离的 Windows 用户或虚拟机验证新装与静默拒绝，再验证带中文和空格的路径、非管理员权限、重启后快速启动、同一安装包覆盖、旧版数据接管、取消安装、运行中互斥和只卸载程序。附加删除选项仅在可丢弃的样本数据上验证。对比外部环境、原图和未勾选内容的路径及文件摘要。确认无影响后再用真实数据。禁用管理员权限不是保证所有非系统盘都可写。

### 准备 GitHub

建议以 Source.zip 解压后的 src 内容作为仓库根。保留 .gitignore、README、HANDOFF、AGENTS、MIT 和第三方许可、安装器源码、测试源码、Scenes 和编译依赖。不要上传运行过的画室目录、配置、下载索引、临时日志、签名密钥、模型权重或完整 ComfyUI。三个成品和哈希清单作为同一个版本的 Release 附件，GitHub 自动生成的 Source code 归档与手工制作的 Source.zip 文件名和哈希不同。发布前再决定仓库归属、可见性、是否使用预发布标识和签名，未授权不要创建仓库或推送。

## 13. V3.1.1 自愿赞助和社交平台预留

- [Support.xaml](Support.xaml) 定义独立窗口。[Support.cs](Support.cs) 读取当前主题颜色和场景，绑定两个内嵌二维码。最初入口在 panel.xaml 的主题菜单底部，3.1.2 增加右上角入口。两者通过 App.cs 和 Support.cs 连接到 ShowSupport。不要把入口放到安装、免责声明、启动、出图、退出或更新提示里。赞助不解锁功能，不设金额和次数，不查询支付结果，也不需要统计点击。
- 玻璃高光只用于装饰和按钮。打开时可在内存内取一次低分辨率背景，关闭即释放对应画刷。静态模式和繁忙时避免额外绘制，节能模式保留短过渡，完整动效在空闲时增加心形呼吸。二维码本身保持白底，不做滤镜、圆形裁切或形变。
- 在 [Support/links.json](Support/links.json) 预留社交平台。空数组时不显示入口，也不占一行。加入下例结构并将示例地址换成作者自己的 HTTPS 主页，再重新编译。最多显示三项。只在用户点击时调用默认浏览器。

~~~json
[{"label":"个人主页","url":"https://example.org/"}]
~~~

- 两个二维码 PNG 为付款入口。原海报和收款人标签不随包分发。支付应用仍可显示真实收款方。不要把隐藏文字当作匿名支付。二维码一经公开，任何人都可以扫描或复制。若以后发布 GitHub，请先确认接受这一点。分支作者应说明实际受益人，切勿无提示地替换收款码。
- 这两个 PNG 与 links.json 由 build.ps1 内嵌，release.ps1 列入源码白名单。只替换运行目录里的同名文件不会生效。README 底部用折叠区域引用同一对 PNG。更新时核对解码结果，避免在聊天、命令输出或日志中打印收款地址。
- 本版保留原始二维码、中心头像和白边，排除收款人姓名与海报外框。已离线比对七套主题预览中的扫码内容与原始收款码。静态页面预览不代表付款验证。未发起真实支付，未执行 Windows 安装和卸载流程。

## 14. V3.1.2 顶栏爱心与双入口

- 早期版本的入口藏在主题选择菜单内，首次使用者很难发现。现在 [panel.xaml](panel.xaml) 在服务状态区与主题按钮之间增加 36 × 36 的圆形 headerSupport，保留原 supportButton。没有弹窗提醒、红点、常驻文案或功能限制。
- 两个入口共用 [Support.cs](Support.cs) 的 ShowSupport。顶栏传入 true，关闭后焦点还给爱心；从菜单进入时焦点回到主题按钮。保留键盘操作、悬停提示及读屏名称。主题设置、付款二维码和社交链接沿用原资源。
- 玻璃按钮由 WPF 渐变、边缘高光、主题画刷和矢量心形绘制，无额外依赖。七套主题共用 field、stroke、accentFill、mint。Themes.LayoutTheme 在窄窗口优先隐藏型号，服务异常时给日志、重试按钮预留空间。
- App.Init 调用 WireSupportButton。Scenery.SetAmbient 同步 SyncSupportClock。静态无缩放；节能只在悬停时短促放大；完整模式空闲时约每 28 秒呼吸一次，悬停或焦点停留时跳过自动呼吸。计时器独立于场景绘制帧，经典墨色没有场景时也适用。生成中、窗口失焦或最小化时停止空闲动画。关闭窗口停止计时器。
- 本版打包时仅编译，未运行测试。发布后的实测反馈见第 9 节。后续回归时，可重点检查七主题、三个档位、窄窗口与服务失败状态、双入口焦点返回、Esc、动画启停及卸载升级。之前版本的收款码核对记录不能当作本版界面验证。

## 15. V3.1.3 长任务与等待体验

完整改动和升级方法见 [升级报告](UPGRADE.md)。

- 单纯断线不结束任务。Poll 失败时只要还有任务就保留 job，由 Tick 处理后台进程退出。不要恢复按失败次数丢弃任务的逻辑。
- SubmitPicture 在提交前生成 UUID。响应丢失后设置 confirming，由 ConfirmJob 查询队列和历史，不自动重交。更换 ComfyUI 版本时，先核对 /prompt 是否仍接受客户端指定的 prompt_id。
- runSerial 用于隔离过期的异步提交。任务结束时递增，旧请求返回后不能改写新任务。
- HttpClient 总超时为 30 秒，Get 和普通 Post 各自限制为 7 秒，提交任务使用 30 秒。
- 断线期间的取消记录在 cancelPending，恢复连接后发送。强制停止只重启画室自己的后台。
- LoadReference 在后台线程解码并冻结位图。Picture.Pixels 可能小于原图，比例和界面尺寸使用 SourceWidth、SourceHeight。importTicket 防止旧的读取结果覆盖新图。
- 桌面快捷方式名称不带版本号。TidyShortcuts 只删除指向同一程序的旧版图标，并要求新名称的图标已经存在。
- release.ps1、.iss 和含中文的源码保留 UTF-8 BOM，编辑后需要核对文件头。

## 16. V3.1.4 并发竞态修复、交互边界与开源门禁

完整改动和升级方法见 [升级报告](UPGRADE.md)。本版由下一棒 Agent 接力完成，保持 `AppId`、`NoticeRevision`、模型固定清单、工作流图结构与 `Config` JSON 格式零变更。

- **异步提交退栈保护**：`Generate` 与 `NextPicture` 的 `finally` 块必须通过 `if (run == runSerial) sending = false;` 修改发送状态。否则 `ForceStop` 重启后台并立刻开始新任务时，上一轮尚未退栈的 30 秒 HTTP 请求或 `StageReference` 线程会把新任务的 `sending` 误清零。
- **提交期进度过滤与崩溃直报**：`pendingJob` 在 `Generate` / `NextPicture` 启动时置为空串，在 `SubmitPicture` 生成客户端 UUID 后记录该 UUID，在转入 `job` 或 `EndRun` 时清空，避免 `sending` 窗口期内串入上一轮迟到的 WebSocket 消息。若 `SubmitPicture` 捕获网络/IO 异常时 `launched && !backend.Running` 已成立，直接走服务退出报错，不进入 `confirming` 核对。
- **取消核对快速收敛**：`ConfirmJob` 在 `cancelling == true` 时最多核对 2 次不在队列即结束，正常超时响应丢失仍保持 8 次核对。
- **粘贴与键盘翻页边界**：`KeepTextPaste` 保证焦点位于 `seed` 等非 `prompt` 可编辑 `TextBox` 时绝不把剪贴板图片当成参考图导入；`FromPixels` 统一拦截超过 1 亿像素（`100000000L`）的剪贴板或文件位图。键盘 `←` / `→` 翻页在非 `zoom` 模式下挂载于冒泡事件 `win.KeyDown`，并避开 `TextBox`、`ComboBox`、`dial`（三档动效滑块）和 `scrim` 弹层，切勿改回隧道事件 `PreviewKeyDown` 抢走子控件方向键。
- **自动编码门禁与 C# 5 红线**：`build.ps1` 已内置非 ASCII 源码的 UTF-8 BOM 自动检查（覆盖 `.ps1`、`.cs`、`installer\*.cs`、`.iss`、`.isl`、`tests\*.cs`）。任何 AI Agent 用无 BOM 工具改写中文源码后都会在编译首步收到明确报错，按 UTF-8 with BOM 重新保存即可。系统 `csc.exe` 仅支持 C# 5，切勿引入 C# 6+ 语法。
- **测试与 GitHub CI**：`tests/Smoke.cs` 现包含 `DriverAndQueueTests`（覆盖 SM 6.1 / 8.6 / 8.9 / 12.0 / 5.2 与 CUDA 驱动兼容边界及 `Desk.Queued`），`tests/DiscoveryTests.cs` 缩短了沙箱目录前缀以兼容 CI 和较深的工作路径。仓库内 `.github/workflows/build-test.yml` 在 `windows-latest` 上自动验证主程序、安装辅助程序、43 项离线测试及免安装/源码打包，并由 `release.ps1` 同步收入 `Source.zip`。

## 17. V3.2.0 beta2 可选 AI 视觉导演、本地/在线双引擎、覆盖升级引导与测试隔离

完整改动见 [升级报告](UPGRADE.md)。本版保持 `AppId`、`NoticeRevision = "1.1"`、`Catalog.All` 生图模型清单、工作流图结构与 `settings.json` 结构零破坏性变更。

- **11 份原始预设与构建门禁**：`DirectorPresets\*.txt` 与 `DirectorAssets\preset_manifest.json` 必须保持**无 UTF-8 BOM** 且逐字节匹配 SHA-256（受 `.gitattributes` `-text` 保护）。`build.ps1` 在调用 `csc.exe` 前以 `[IO.File]::ReadAllText(..., [Text.Encoding]::UTF8)` 解析清单，校验 11/11 SHA-256 与无 BOM，并以 ASCII 逻辑资源名 `DirectorPresets.<NN>.txt` 嵌入程序集，避免英文 Windows CI 代码页差异。含非 ASCII 的 `.cs` / `.ps1` / `.iss` / `.isl` 仍强制 UTF-8 with BOM。
- **双引擎同构与严格参数边界**：本地（`LlamaClient` + `TextBackend` 管控 `llama-server.exe`）与在线（`RemoteOpenAiClient`）共用同一套 `PromptCatalog` / `PromptComposer` / `DirectorSession` / `SseParser`。默认本地引擎，失败绝不静默切向在线；在线请求由 `RequestPlan.BuildRequestBody()` 严格剥离 `top_k`、`min_p`、`repeat_penalty`、`chat_template_kwargs` 与 `stream_options`。在线端点默认要求 `https://`，仅对本机回环放行 `http://`。
- **密钥与进程卫生**：`build.ps1` 新增 `/r:System.Security.dll` 供 `SecretStore` 使用 Windows CurrentUser DPAPI 加密 `Config\director.secret`（取消勾选记住时调用 `DeletePersistedKeyOnly()` 仅删磁盘密文保留内存会话）。`TextBackend` 通过子进程专用 `STARTUPINFOEX` Job Object、`--api-key-file`（位于带 `.qwenllm-owner` 标记的 `Studio\runtime\llm-sessions\<hex32>`）与密钥脱敏轮转日志隔离进程与隐私（绝不传 `--verbose`/`--verbose-prompt`）；`LlamaClient` 校验 `OwnsListener` 防止端口抢占误连外部服务。
- **GPU 串行协同**：`InferenceCoordinator` 以 `gpuGate` 串行保护本地 `llama-server` 与 ComfyUI 生图（生图前调用 `AcquireForImageAsync` 释放本地文字模型，生图批次结束由 `EndRun` 调用 `ReleaseImage`；默认 120s 空闲自动卸载），并用独立 `onlineTextGate` 允许在线 API 在本地生图期间并发运行。
- **隔离测试开关 `QWENSTUDIO_TEST_HOME`**：未设置时生产行为与 V3.1.4 100% 一致。设置为本机有效非重解析路径时，`StudioSetup.MutexName` 切换为 `Local\QwenStudio3.UI.Test.<sha8>`，`KnownHome()` 锁定测试目录，`Notice.cs` 仅读写 `<TestHome>\Studio\Studio.notice`，`ValidateAndSave` 跳过 `AppDir\Studio.home` 与桌面快捷方式创建。
- **目录与卸载边界**：`Deploy.CheckHome` / `CheckPrivate` 放行 `TextEngine`（需 `.qwen-data-v3`）、`Studio\runtime\llama-server.log*` / `llm-sessions` 与 `Config\director.json` / `director.secret` / `DirectorPresets`。`SetupSupport.RemoveOptions` 清理 `logs` 时含 `llama-server.log*` 与自管 `llm-sessions`，清理 `prefs` 时含 `director.json` / `director.secret` 且**保留 `Config\DirectorPresets`**，自管 `TextEngine` 作为独立未默认勾选选项且绝不触碰外部文字模型目录。
- **测试与干净源码验证**：`tests\Smoke.cs` 接入 `DirectorTests.RunAll()`（303/303 离线通过：43 项既有 + 260 项视觉导演，含覆盖升级 `OnboardingCompleted` 持久化测试；Python V5 ↔ C# 对比 3,200 矩阵 + 369 扩展项 0 差异）；`release.ps1` 将 `.gitattributes`、`DirectorPresets\*.txt`、`DirectorAssets\*.json` 与 `Director.xaml` 纳入 `Source.zip`，`.github\workflows\build-test.yml` 在 CI 中额外验证从 `Source.zip` 干净解压重编并跑通全量离线测试。
- **V3.2.0 beta2 专项修复**：(1) 覆盖升级首次启动增加轻量 1 步「配置 AI 视觉导演（可选）」引导浮层（由 `Config\director.json` `OnboardingCompleted` 控制，仅弹一次，不动 ComfyUI 配置与校准，支持本机 Qwen4 一键原位复用 / 在线 API / 跳过）；(2) 恢复左侧画幅按钮 `sizes Height="62"`、种子 `42`、生成按钮 `48` 原版比例，并将「AI 润色 / 视觉导演 / 状态」内嵌至提示词框底栏，消除 1:1–7:4 底部数字裁切并收回 26px 垂直空间；(3) 在右上角主题菜单与视觉导演顶栏（`? 指南`）新增随时可回看的「V3.2.0 beta2 新功能与玩法指南」液态玻璃弹窗。
- **GTX 1070 8 GB / 24 GB 实机基准（独立测试目录，外部只读复用 Qwen4 + ComfyUI）**：
  - 本地 Qwen4 (`IQ2_XS`, 16384 ctx, Repair LoRA 开, CUDA `--fit on`)：llama-server 冷载 18.3s（首次 24 GB SHA-256 校验另需 56.7s），首轮 TTFT 28.32s / 15.58 tok/s / 峰值显存 6952 MiB / 峰值 RSS 11200 MiB；热轮 TTFT 3.32–6.10s / 16.12–16.86 tok/s / 峰值显存 6953–7129 MiB；卸载释放 1.56–1.63s（显存回落至 926–1096 MiB，0 残留进程）。
  - 1024×1024 生图（seed 42）：无文字助手基线 168.14s（峰值显存 7375 MiB）；连续 3 轮本地润色后经 `AcquireForImageAsync` 自动卸载并出图 167.51s（含卸载总计 169.06s，峰值显存 7421 MiB），输出 PNG 元数据零对话历史/预设/密钥/本机路径泄漏。
  - 视觉与交互验收：16 张完整 WPF 窗口渲染覆盖 L1（928×664 / 1366×768 / 150% DPI，主提示词区 `ActualHeight=81px` 且底部生成按钮常驻无裁切）、L2 全部 7 套主题（含无背景图 `graphite`，开启导演浮层时自动隐藏主工作区与底栏消除透底，WCAG 对比度达标）、L3 高级/在线 API、L4 提案卡片与三栏对比、向导第 1 步未勾选非阻塞及 3 档动效/热键隔离。

### 17.1 V3.2.0 beta3

基线 de04708 引入按服务地址隔离凭据、后台验证本地模型、显存交接、提案选择与最终稿附加要求处理。保留该版本的 11 份定稿预设、读取拼接和自动强度继承规则。历史检测记录为 353 项离线检查。

## 18. V4.0 润色版本条与红线验收

- **红线**：11 份定稿 TXT、preset_manifest.json、PromptCatalog.cs、PromptComposer.cs、build.ps1 和 .gitattributes 与 beta3 提交 de04708 完全相同。修改文字流程前先保存哈希，并导出各模式、语言、档位的完整请求作为基准，之后逐字节比对。不要靠改清单通过校验。
- **PolishCards.cs**：每个画室模式各有一个 PolishDeck，原文固定为第 0 版，最多保留 8 个 PolishVersion。每版有独立的 DirectorSession，旧版本不会作为历史发给模型。过期判断比较实际文字，不用版本计数。
- **种子**：首次请求用设定值。重写、重新生成或条件完全相同的再次润色换新种子，消息保持一致。语言对比仍使用同一种子。
- **稿件状态**：HistoryTurn.FinishBlocked 统一判断截断、过滤和中断。新增结束原因时改这里。中断的文字由 CommitPartial 保存，可复制和续写，不能直接应用。
- **续写去重**：PolishText.FreshPart 只处理收到的回复。模型从头重写时去掉重复部分，纯重复的回复不算完成。
- **档位继承**：DetectSingleAutoTier 保持 V5 行为，“强烈逆光”一类描述仍可能被识别为内容档位。改动它会改变 15 号预设加载的区段，因此只在界面醒目提示。
- **在线兼容**：超时按无新内容的时长计算。服务明确拒绝 max_tokens、temperature 或 top_p 时才调整并重试，消息不变。
- **测试路径**：CheckHome 限制安装目录最长 108 个字符。离线测试请用较短的输出目录，例如 build\t1，过深的目录会让测试误报失败。
- **测试**：新增检查在 tests/V4Tests.cs，入口为 Desk.V4Suite。


## 19. V4.0 Beta2

- Wizard.cs 负责五步导航。WizardDirector.cs 只在第三页运行可选资源探测，切换页面时取消扫描和连接测试。已保存配置优先，新用户可以选择本地、在线或稍后启用。保留已确认地址的同机密钥管理机制。
- DirectorDrafts.cs 通过隔离会话生成候选。有效新稿才写入正式历史。Fragment 保存临时片段和续写上下文。HistoryTurn.Alternatives 保存非递归副本，只有选中的内容进入请求。旧轮切换先保留分支。DraftControls.cs 渲染版本和中断卡片。
- PolishCards.cs 保存一组可恢复旧候选，按画室模式分离。DraftStream 按回复分段处理自动续写。PolishText.Review 只能提示，禁止回写正文。
- RemoteOpenAiClient.cs 在进程内按服务地址和模型复用已经验证的参数兼容选项。连接探测与正式推理共用兼容判定。没有正文进展的心跳不重置计时。
- 回归用 tests/Beta2Tests.cs。完整测试仍用 build.ps1 -Test 和生成的测试 EXE，单独检查本轮可带 --beta2。使用短路径和独立 QWENSTUDIO_TEST_HOME。QWENSTUDIO_QA_SHOTS 可指定已有的本地测试截图目录。
- 继续遵守第 18 节预设红线。修改向导、版本选择或网络协议时同时核对预设字节、同条件完整请求、停止和错误路径、版本切换与恢复。不要以降低采样参数、输出上限、预设档位或替换模型来换取速度。
