# 千问画室开发入口

本目录就是源码根目录。在 [HANDOFF.md](HANDOFF.md) 可按任务查找模块、历史设计取舍、踩坑记录和待验证事项。[README.md](README.md) 包含编译命令，[NOTICE.txt](NOTICE.txt) 记录第三方组件。

- 界面分为安装向导 Wizard.xaml 和画室 panel.xaml。改控件名称时同步更新 C# 的名称查找。
- 运行模式见 SharedRuntime.cs 和 Deploy.cs。外部环境、用户作品和画室自有临时文件有不同的管理边界。
- 工作流有执行图和 PNG 编辑器图，改节点时同步检查两者。
- 构建用 build.ps1（必须使用 C# 5 语法以兼容系统 .NET Framework 4.8 csc.exe；含中文或非 ASCII 的源码与脚本必须保留 UTF-8 BOM，build.ps1 会自动拦截无 BOM 文件）。正式包和测试包分目录。首次确认入口为 Program.Main → Desk.FirstNotice，变更条款时同步提升 NoticeRevision。历史实测与自动检查范围见交接文档第 9、15、16 节。
- 正式发布使用 release.ps1。安装器入口 installer/QwenStudio.iss 和 installer/SetupSupport.cs。GitHub CI 位于 .github/workflows/build-test.yml。维护前阅读 HANDOFF.md 第 12、16 节，保留 AppId、目录归属检查和外部环境隔离。

- 支持开发者有顶部爱心和主题菜单两个入口，统一调用 ShowSupport。请勿添加自动弹出或通知。维护 Support/ 下的收款码和链接时先取得发布者明确授权，避免原始收款海报、付款链接明文或测试账号出现在仓库。
- **红线**：DirectorPresets 下 11 份定稿 TXT 及其清单不得改动任何字符，也不要改变 PromptCatalog.cs、PromptComposer.cs 的读取与拼接结果。改动前后核对 SHA-256 和完整请求，详见 HANDOFF.md 第 18 节。
