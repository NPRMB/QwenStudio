# 千问画室 V3.1.4 升级报告

从 V3.1.3（或 V3.1.2）升级。本版重点是修复强制停止后的异步提交竞态、打磨剪贴板与批量翻页细节，并补齐 UTF-8 BOM 编译门禁、驱动测试矩阵与 GitHub Actions 自动化验证。模型来源、推荐参数、出图节点和配置格式保持不变。

## 1. 用户与维护者能感受到的变化

| 项目 | V3.1.3 | V3.1.4 |
|---|---|---|
| 强制停止后立即重新生成 | 旧提交请求退栈时可能误清 `sending`，使生成按钮提前解锁 | `finally` 绑定 `runSerial` 且记录待定 `prompt_id`，彻底隔离过期请求与迟到进度 |
| 提交超时核对期间点取消 | 队列已删除后仍等待 8 次轮询（约 10 秒）才结束 | 取消状态下连续 2 次确认不在队列即刻结束 |
| 提交途中后台进程崩溃 | 可能先短暂提示“提交响应超时，正在核对任务…” | 检测到自有后台已退出时直接报告服务中断 |
| `Ctrl + V` 焦点边界 | 光标在可编辑的种子输入框且剪贴板只有截图时，按 `Ctrl + V` 会误切到图生图 | 非提示词输入框聚焦时不触发参考图粘贴 |
| 剪贴板粘贴超大位图 | 文件读取限制 1 亿像素，剪贴板位图未做同等限制 | `FromPixels` 统一拦截超 1 亿像素位图，显式释放剪贴板 PNG 流 |
| 批量成图翻页 | 仅能点击界面底部 `‹` / `›` 按钮 | 主界面（非输入态）及放大预览层均支持键盘 `←` / `→` 翻页 |
| 中文源码编码门禁 | 手工核对，AI 或编辑器洗掉 BOM 易导致 PowerShell 5.1 / Inno 乱码 | `build.ps1` 自动校验全部含非 ASCII 源码的 UTF-8 BOM |
| 离线冒烟与 CI | 33 项断言，深层目录易触发 108 字符限制 | 扩展至 43 项断言（含 SM/CUDA 驱动矩阵与队列核对），缩短测试临时目录并接入 GitHub Actions |

> 若从 V3.1.2 直接升级，同时包含 V3.1.3 的全部改进：断线保留任务、60 秒慢响应控制面板、30 秒客户端 UUID 幂等任务找回、参考图后台长边 3072 解码、显存已用口径统一、任务栏总进度与后台完成闪烁、桌面无版本号快捷方式自动整理。

## 2. 升级方法

- **安装版**：退出画室，运行 `QwenStudio-3.1.4-Setup.exe`，沿用原安装目录直接覆盖升级。
- **免安装版**：退出画室，把 `QwenStudio-3.1.4-Windows-x64.zip` 完整解压到新文件夹，运行其中的 `QwenDesk.exe --setup`，选择原来的数据目录并完成配置。
- 配置、作品、模型和外部 ComfyUI 不在安装包的覆盖范围内。升级前仍建议备份重要作品。

## 3. 代码与工程改动

| 文件 | 内容 |
|---|---|
| `Generation.cs` | `Generate` 的 `finally` 校验 `runSerial`；引入 `pendingJob` 过滤提交阶段过期 WebSocket 消息 |
| `Batch.cs` | `NextPicture` 的 `finally` 校验 `runSerial`；提交异常时若自有后台已退出立即报错；`BrowseResult` 支持放大预览同步翻页 |
| `Outage.cs` | 取消状态下的 `ConfirmJob` 缩短为 2 次确认即收敛；开放 `Queued` 供离线测试直接断言 |
| `Editing.cs` | `KeepTextPaste` 保护 `seed` 等非提示词输入框；`FromPixels` 统一 1 亿像素上限并释放剪贴板 PNG 流 |
| `View.cs` | 放大预览与主界面（非输入焦点）支持 `←` / `→` 批量结果翻页 |
| `build.ps1` / `release.ps1` | 增加非 ASCII 源码 UTF-8 BOM 强制检查；源码包白名单纳入 `.github` 工作流与模板；版本号升至 `3.1.4` |
| `tests/Smoke.cs` / `tests/DiscoveryTests.cs` | 补齐驱动兼容矩阵与 `Outage.Queued` 离线测试；缩短测试沙箱目录前缀避免深路径误报 |
| `.github/workflows/build-test.yml`（新增） | GitHub Actions 自动编译主程序、安装辅助程序、跑离线测试并校验免安装/源码打包 |
| `.github/ISSUE_TEMPLATE/bug_report.yml`（新增） | 结构化问题反馈表单与隐私脱敏提示 |
| `App.cs` / `Program.cs` / `panel.xaml` / `Wizard.xaml` / `installer/QwenStudio.iss` | 同步版本号至 `3.1.4`，保持 `AppId` 与 `NoticeRevision` 不变 |

## 4. 回退

退出画室后，运行 V3.1.3 或 V3.1.2 安装程序并选择同一目录即可回退。各版本使用相同的 `Config` 配置格式。回退前建议备份 `Config` 和作品目录。
