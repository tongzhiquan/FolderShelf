# 目录收藏

一个轻巧的 Windows 文件夹收藏工具。使用树形分组整理常用路径，快速打开文件夹；列表可切换紧凑和展开模式，也可以在自由画布上摆放。

## 功能

- 添加、编辑、移除文件夹收藏；支持名称、路径、备注搜索。
- 用多层分组管理收藏，并单独查看、搜索或整理未分组项目。
- 紧凑列表显示名称和路径；展开列表额外显示完整路径和备注。
- 自由画布支持拖动定位及自动保存，也可以一键整理为网格。
- 画布卡片提供悬停、按下和选中高亮，拖动时显示移动光标。
- 拖动文件夹可导入；拖动收藏和分组可调整顺序、移动或嵌套。
- 画布中拖入文件夹，以鼠标释放处为新卡片左上角；批量拖入从该落点向旁边排列，放不下时换行。
- 本地自动保存、上一版备份、损坏恢复以及 JSON 导入和导出。

## 运行

从项目发布页下载并解压 Windows x64 轻量版，双击 `FolderShelf.exe`。轻量版要求安装 .NET 10 桌面运行时；未安装运行时的电脑可下载独立版。也可以按下方说明自行生成发布包。

也可以在 PowerShell 中运行源码项目：

```powershell
dotnet run --project src/FolderShelf.App/FolderShelf.App.csproj
```

## 开发与验证

需要 Windows 和 .NET 10 SDK。解决方案及其验证命令：

```powershell
dotnet build FolderShelf.slnx -c Release
powershell -ExecutionPolicy Bypass -File scripts/verify.ps1
```

验证包含核心数据逻辑与 WPF 界面回归。它使用隔离的临时数据，不会改动正常收藏。

生成轻量单文件版和 ZIP：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
```

生成包含 .NET 运行时的独立版：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 -SelfContained
```

默认产物位于 `artifacts/`，该目录已加入 Git 忽略规则。目标运行平台可用 `-Runtime win-x64` 或 `-Runtime win-arm64` 指定。

应用图标的可编辑矢量源位于 `src/FolderShelf.App/Assets/AppIcon.xaml`，修改后用以下命令重新生成多尺寸 ICO：

```powershell
powershell -NoProfile -STA -File scripts/build-icon.ps1
```

## 项目结构

- `src/FolderShelf.App`：WPF 界面、拖放及 Windows Shell 集成。
- `src/FolderShelf.Core`：收藏与分组模型、查询、校验和本地 JSON 存储。
- `tests/FolderShelf.Tests`：核心逻辑回归检查。
- `tests/FolderShelf.UiTests`：WPF 界面回归检查。
- `docs`：需求和实现说明。
- `scripts`：验证与发布脚本。

## 变更与贡献

- [变更日志](CHANGELOG.md)：各版本的功能调整和修复。
- [代码贡献约束](CONTRIBUTING.md)：架构、数据兼容、性能、验证和提交要求。

## 数据与隐私

收藏仅保存文件夹路径、分组、备注及布局设置，不会移动或修改目标目录。数据默认保存在 `%LOCALAPPDATA%\FolderShelf\library.json`。应用无需联网。

运行时可用 `FolderShelf.exe --data-dir "D:\FolderShelf-Test"` 指定单独的数据目录。

## 许可证

本项目按 MIT License 发布，见 [LICENSE](LICENSE)。
