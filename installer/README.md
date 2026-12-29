# 千问画室安装器

## 工具链

在 Windows x64 上使用 .NET Framework 4.8 和 Inno Setup 6.7.3。建议使用 PowerShell 5.1 或 7，保留中文脚本的 UTF-8 BOM。安装编译器可从 [Inno Setup 发布页](https://jrsoftware.org/isdl.php) 获取。本次使用 Tools.InnoSetup 6.7.3 中带发布者签名的 ISCC.exe。构建机需保留同目录内的标准文件、编译器 DLL 和语言支持，不要只复制 ISCC.exe。

从源码根目录执行，下列命令任选其一。

~~~powershell
.\release.ps1
.\release.ps1 -Target Setup -ISCC 'D:\Tools\Inno Setup 6\ISCC.exe'
.\release.ps1 -Target Portable
.\release.ps1 -Target Source
~~~

默认输出到同级 dist，构建中间目录为同级 build/release-随机值。每次从新目录构建，避免夹带用户文件。建议用 All 一次生成三件套。单独构建只替换相应文件，校验清单包含输出目录里该版本现有的发行物。不要将不同轮次的程序混作同一构建。发布前应按实际测试情况更新说明。

## 安装器工程

- QwenStudio.iss 包含当前用户安装策略、目录验证、中文欢迎页、任务、文件清单和快捷方式、卸载入口。保留固定 AppId，版本号在 Ver 更新。后续覆盖升级会沿用上次注册的路径和任务。
- SetupSupport.cs 在构建时与主源码编译为单独的 Windows 程序。它包含 WPF 声明窗口、硬盘推荐、路径和数据删除边界。默认主程序不编译这个子目录。请勿双击此辅助文件。
- managed.txt 是给首次创建的 Studio 目录使用的标记模板，setup-mode.txt 区分注册安装版与免安装版。不要向第三方目录复制这些标记。
- 中文翻译来自 [kira-96](https://github.com/kira-96/Inno-Setup-Chinese-Simplified-Translation)，保留 ChineseSimplified.isl 和 ChineseSimplified.LICENSE.txt。Inno Setup 工具自身的许可独立于画室开源许可。使用其他工具版本时需要核对脚本特性和授权。
- release.ps1 从 Scenes/snow.png 和 QwenDesk.ico 生成安装向导封面。图标、封面、语言文件和主题素材的使用范围须在公开发行前由维护者确认。

## 数据归属

安装版由用户选择一个根目录。应用固定在 Studio，卸载程序及安装辅助程序在 Maintenance。配置、运行环境和创作数据遵循主项目的目录结构。不要把解压的发行包直接覆盖到注册安装目录，也不要将现有 ComfyUI 目录选作安装路径。

卸载由 Windows 的“已安装的应用”触发。确认卸载应用后显示可选数据清理。选择“保留所有数据”或关闭附加选择窗口仅跳过数据清理，不撤销已确认的程序卸载。静默卸载跳过自定义清理。临时会话需要匹配标记；独立环境需要本机管理标记；模型限标准位置且通过清单摘要校验；图片仅匹配画室输出根目录下两类标准 PNG 文件名。上述额外清理请求送入回收站，大体积项目应先另行备份。无法确定归属的文件、手工增加的目录、原环境和备份均可能留在磁盘上。请勿添加全目录递归卸载通配符。

## 发布状态

本次交付仅编译打包。安装器和应用未签名，未执行任何安装、覆盖升级、卸载、界面或推理测试。完整维护说明见 [交接手册第 12 节](../HANDOFF.md)。
