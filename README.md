# 目录收藏

一个轻巧的 Windows 文件夹收藏工具。使用树形分组整理常用路径，快速打开文件夹；列表可切换紧凑和展开模式，也可以在自由画布上摆放。

## 功能

- 添加、编辑、移除文件夹收藏；支持名称、路径、备注搜索。
- 用多层分组管理收藏，并单独查看、搜索或整理未分组项目。
- 紧凑列表显示名称和路径；展开列表额外显示完整路径和备注。
- 自由画布支持拖动定位及自动保存，也可以一键整理为网格。
- 画布支持 Shift＋滚轮横移、Ctrl＋滚轮缩放，以及显示全部和视图复位。
- 画布卡片提供悬停、按下和选中高亮，拖动时显示移动光标。
- 拖动文件夹可导入；拖动收藏和分组可调整顺序、移动或嵌套。
- 画布中拖入文件夹，默认卡片中心对准鼠标释放处，也可设置为左上角对齐；批量拖入从首张卡片向旁边排列，放不下时换行。
- 侧栏底部提供设置和路径检测入口；支持 Delete 移除选中收藏。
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

## 设置与目录管理

侧栏底部点击“设置”，可以调整以下选项，保存后立即生效，重启后恢复：

| 设置项 | 默认值 |
| --- | --- |
| 画布拖入对齐 | 卡片中心对准鼠标；可切换为左上角 |
| 移除收藏前确认 | 开启 |
| 窗口置顶 | 关闭 |
| 单个目录检测超时 | 5 秒 |

画布边缘会限制卡片在非负坐标内。聚焦卡片或列表行后，按 `Delete` 移除该收藏；磁盘上的文件夹不会删除。搜索框和编辑框中的 Delete 保持文本编辑行为。分组获得焦点时也可以按 Delete 删除分组，仍会要求确认，并保留该分支的收藏。

点击“检测路径”可检查全部收藏，查看正常、已不存在、不可访问、超时或未检测的结果，支持仅显示异常、停止和重新检测。选中结果可进入收藏编辑，更新失效路径。无权限、离线共享、超时和未检测都不会被当成目录已删除，检测也不会自动移除收藏。

## 画布视图操作

| 操作 | 效果 |
| --- | --- |
| 滚轮 | 上下浏览 |
| Shift＋滚轮 | 左右浏览 |
| Ctrl＋滚轮 | 以鼠标位置为锚点缩放 |
| 右下角 − / ＋ | 缩小 / 放大，范围 10%–300% |
| 点击缩放百分比 | 恢复 100%，尽量保留当前浏览位置 |
| 显示全部 | 在缩放范围内适应当前分组的所有可见卡片，为底部工具条留空 |
| 复位 | 恢复 100% 并返回画布左上角 |
| 整理 | 重新排列当前可见卡片并保存位置 |

缩放和平移只影响视图，不修改卡片坐标；在同一窗口切换列表后返回画布会保留缩放，重启后从 100% 开始。缩放后的拖动和文件夹拖入仍按画布坐标计算。只有“整理”会重新布局卡片。

下拉框与主界面共用浅色控件样式。Delete 和编辑窗口的“移除收藏”使用同一确认窗口与文案，默认聚焦取消，均遵循设置中的确认开关。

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

收藏仅保存文件夹路径、分组、备注、布局及用户设置，不会移动或修改目标目录。数据默认保存在 `%LOCALAPPDATA%\FolderShelf\library.json`。应用无需联网；主动检测网络路径时会访问对应共享。

运行时可用 `FolderShelf.exe --data-dir "D:\FolderShelf-Test"` 指定单独的数据目录。

## 许可证

本项目按 MIT License 发布，见 [LICENSE](LICENSE)。
