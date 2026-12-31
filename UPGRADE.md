# 千问画室 V3.2.0 beta2 升级报告

从 V3.1.4（或 V3.1.3 / V3.1.2）升级。本版在不改变生图工作流、模型锁定仓库、七套主题与无审查定位的前提下，新增**可选 AI 视觉导演**（本地 `Qwen4 + llama.cpp` 与可选在线 OpenAI 兼容 API 双引擎同构）、11 份嵌入式规则预设、四层 Liquid Glass 视觉导演界面，以及本地生图与本地文字助手的显存串行协同机制。未配置或不使用文字助手时，生图流程与 V3.1.4 保持一致，不自动下载文字模型，也不常驻后台文字进程。

## 1. 用户与维护者能感受到的变化

| 项目 | V3.1.4 | V3.2.0 beta2 |
|---|---|---|
| 提示词创作辅助 | 手动撰写提示词 | 新增**可选 AI 视觉导演**：提示词框底栏内嵌 `AI 润色` + `视觉导演` 浮层，完整覆盖 5 种创作模式（文生图 / 图生图 / 创意提案 / 多轮工作室 / 自由聊天）与 11 份可定制预设；画幅按钮维持 `62px` 原比例无裁切 |
| 覆盖升级首次引导与玩法指南 | 无 | **V3.1.x 覆盖升级首次启动**自动弹出轻量 1 步可选引导（支持原位复用本机 Qwen4 / 改用在线 API / 一键跳过，绝不重跑 ComfyUI 校准，仅弹一次）；右上角主题菜单与导演顶栏 `? 指南` 提供随时可回看的「新功能与玩法指南」弹窗 |
| 双文字引擎同构 | 无 | 默认**本地引擎**（`llama.cpp b13810` + `Qwen4-35B-A3B-Uncensored-GGUF`），可选切换**在线 OpenAI 兼容 API**；两者共享完全一致的 11 预设与 5 模式规则链，本地失败绝不静默回退云端 |
| 本地文字模型复用 | 无 | 支持外部只读复用已有 `Qwen4` 权重（绝不复制 24 GB GGUF 文件）；同目录双分片 SHA-256 强校验，损坏不删原文件 |
| 显存与空闲管理 | 仅管理 ComfyUI | `InferenceCoordinator` 串行协调本地 GPU：按需冷启动、生图前自动卸载本地文字模型、生图批次进行中绝不抢占显存、默认 120 秒空闲自动卸载；在线 API 不受本地 GPU 阻塞 |
| 预设与隐私安全 | 无文字预设 | 11 份原始无 BOM 预设随程序嵌入并按需释放至 `Config\DirectorPresets\`，升级与卸载清理个人设置时均保留用户修改；API Key 支持当前用户 DPAPI 加密持久化或仅内存保留；对话默认仅存内存、退出清空 |
| 首次向导体验 | 4 步生图向导 | 第 1 步新增**可选 AI 视觉导演**配置卡片，跳过或文件不全均不阻塞进入生图；显存与系统内存分项展示 |
| 测试与 CI 验证 | 43 项离线冒烟 | 扩展 `tests\DirectorTests.cs` 至 **303/303** 离线通过（43 既有 + 260 视觉导演含升级引导状态），Python V5 ↔ C# 对比 3,200 矩阵 + 369 扩展场景 0 差异；CI 增加从 `Source.zip` 干净重编并运行全量离线套件（T41） |

## 2. GTX 1070 8 GB 实机性能与视觉验收摘要

以下数据采集自独立测试目录（GTX 1070 8 GB / 24 GB 系统内存，外部只读复用 Qwen4 + ComfyUI，零文件复制，仅代表该单机表现）：

| 场景 | 实测指标 |
|---|---|
| 本地 Qwen4 首次冷加载（16384 ctx / Repair LoRA 开 / CUDA `--fit on`） | llama-server 启动加载 **18.3 s**（首次 24 GB SHA-256 校验另需 56.7 s），显存 927 → 6928 MiB |
| 本地 Qwen4 推理（首轮 vs 热轮连续对话） | 首轮 TTFT 28.32 s / **15.58 tok/s**；热轮 TTFT 3.32–6.10 s / **16.12–16.86 tok/s**，峰值显存 6953–7129 MiB，进程 RSS ~11.2–11.6 GiB |
| 显存卸载交接（`UnloadLocalTextAsync` / `AcquireForImageAsync`） | **1.56–1.63 s** 彻底退出，显存回落至 ~926–1096 MiB，0 残留进程 |
| 1024×1024 生图（seed 42，无助手基线 vs 3 轮润色交接后） | 基线 **168.14 s**（峰值显存 7375 MiB） vs 交接后 **167.51 s**（含卸载 169.06 s，峰值显存 7421 MiB）；输出 PNG 零对话/预设/密钥/路径泄漏 |
| WPF 界面与主题验收 | 16 组完整窗口渲染通过：L1–L4、7 套主题、3 档动效、928×664 / 1366×768 / 1920×1080、125%/150% DPI 与向导第 1 步非阻塞 |

> **证据边界**：离线测试、V5 对比、GTX 1070 实机推理/交接、16 组 WPF 界面验收及模拟升级目录校验均已通过；全新 Windows 环境下的交互式 Inno 安装界面及 RTX 3060 / 4080 实机表现尚未在本机复测。

## 3. 升级方法

- **安装版**：退出画室，运行 `QwenStudio-3.2.0-beta2-Setup.exe`，沿用原安装目录直接覆盖升级。`AppId` 与 `NoticeRevision = "1.1"` 均保持不变，现有生图配置、作品与自定义预设全部保留；首次启动会弹出一次可选的「AI 视觉导演」配置引导。
- **免安装版**：退出画室，把 `QwenStudio-3.2.0-beta2-Windows-x64.zip` 完整解压到新文件夹，运行其中的 `QwenDesk.exe --setup`，选择原来的数据目录并完成配置。
- **卸载保护**：交互卸载中「运行日志」同步清理 `llama-server.log*` 与画室自管 `llm-sessions`；「个人设置」同步清理 `director.json` 与 `director.secret` 但**保留 `Config\DirectorPresets\`**；画室自管 `TextEngine` 为独立未默认勾选选项，且绝不触碰外部文字模型目录。

## 4. 代码与工程改动

| 模块 / 文件 | 内容 |
|---|---|
| `DirectorContracts.cs` / `PromptCatalog.cs` / `PromptComposer.cs` / `DirectorSnapshot.cs` / `DirectorSession.cs` / `TextAssets.cs` / `DirectorSettings.cs` | 纯 C# 5 视觉导演规则引擎、11 预设校验/对比/恢复、V5 路由与消息编排、会话/分支/对比/续写/脱敏导出、Qwen4 与 `llama.cpp b13810` 资产发现校验、`Config\director.json` |
| `SseParser.cs` / `SecretStore.cs` / `TextBackend.cs` / `LlamaClient.cs` / `RemoteOpenAiClient.cs` / `InferenceCoordinator.cs` | UTF-8 跨分片 SSE 解析、CurrentUser DPAPI 密钥存储、`llama-server.exe` 子进程 Job Object 与 `--api-key-file` 管控、本地/在线同构 `ITextInferenceClient`、GPU 串行协调与 120s 空闲卸载 |
| `Director.xaml` / `DirectorView.cs` / `WizardDirector.cs` / `panel.xaml` / `App.cs` / `Themes.cs` / `Motion.cs` / `View.cs` / `Editing.cs` / `Generation.cs` / `Batch.cs` / `Wizard.*` | 四层 Liquid Glass 视觉导演界面、7 主题与 3 档动效联动、L1 内联润色与防覆盖版本锁、向导第 1 步可选卡片、生图前 GPU 交接提示 |
| `Program.cs` / `Notice.cs` / `StudioSetup.cs` / `Deploy.cs` / `installer\SetupSupport.cs` / `installer\QwenStudio.iss` | `QWENSTUDIO_TEST_HOME` 隔离测试开关、`TextEngine` 与 `DirectorPresets`/`llm-sessions` 目录白名单与卸载选项、版本号升至 `3.2.0`（保留 `AppId`） |
| `build.ps1` / `release.ps1` / `.github\workflows\build-test.yml` | 新增 `/r:System.Security.dll`、11 预设 SHA-256 与无 BOM 门禁、ASCII 资源名嵌入、`Source.zip` 白名单更新与 CI 干净源码重编检查 |
| `tests\DirectorTests.cs` / `tests\Smoke.cs` | 接入完整视觉导演离线测试套件，保留全部 43 项既有断言 |

## 5. 回退

退出画室后，运行 V3.1.4 安装程序并选择同一目录即可回退生图程序。V3.2.0 新增的 `director.json`、`director.secret`、`DirectorPresets` 与 `TextEngine` 与 V3.1.4 生图配置分离。回退前建议备份 `Config` 和作品目录。
