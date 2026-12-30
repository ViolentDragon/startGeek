# 启格 · startGeek

## 独立 Rust 预览版

正式版仍以发行页的 `Qige.exe` 提供。预览版使用 Rust 和 Windows 原生窗口，可与正式版并行运行，构建和运行均无需 C#、WPF 或 .NET。默认按 **Ctrl + Alt + Q** 唤起，右键托盘图标可打开设置或退出。

首次启动时，预览版读取 `%LOCALAPPDATA%\QigeLauncher\library.json`，将副本写入 `%LOCALAPPDATA%\QigeLauncher-Rust\library.json`。此后两边独立保存，修改不会相互同步。建议保留正式版继续使用完整功能。

预览版可用于搜索和启动软件、拖入快捷方式、扫描目录、管理分组、固定 Dock 图标、排列顶栏运行软件、编辑灵动岛待办及切换内置壁纸。消息提示目前只显示 Windows 窗口闪烁标记。完整消息中心、天气新闻、系统任务栏接管、系统指针主题、手机互联、桌宠、自动更新和部分动画仍在迁移。

在 Windows x64 上准备 Rust 1.85.1 的 `x86_64-pc-windows-gnu` 目标和 LLVM-MinGW 的 `x86_64-w64-mingw32-clang.exe`、`x86_64-w64-mingw32-windres.exe`。脚本优先使用项目已有的编译器缓存，也可从 PATH 查找。在仓库根目录执行 `src\build-native.cmd`，即可生成独立文件 `Qige-Rust.exe`。运行时只需此文件。

可用 `src\build-native.cmd tests\verify\native test` 编译测试程序，再运行 `tests\verify\native\NativeTest.exe`。测试在独立桌面使用临时收纳库，不注册全局快捷键。

## 正式版

Windows 软件收纳与快捷启动器。默认按 **Ctrl + Alt + 空格** 呼出，单击图标启动软件，直接打字即可搜索。支持文件夹扫描、分组标签和 Everything 全盘检索。启动面板采用浅色磨砂、大图标与底部分组栏，右键图标可加入分组，也支持批量移动分组。在「设置 → 外观」点选壁纸缩略图，即可预览纸灯、听雨、月门、疏梅等 9 张内置壁纸。软件图标可以从 12 款内置样式中选择，也可以使用自己的图片。

[**GitHub 下载最新版（推荐）**](https://github.com/ViolentDragon/startGeek/releases/latest/download/Qige.exe) · [Gitee 发行版](https://gitee.com/silencedragon/start-geek/releases) · [所有版本](https://github.com/ViolentDragon/startGeek/releases) · [使用说明](src/README.md)

「设置 → 关于 → 更新源」默认使用「自动选择」，优先从 GitHub 下载，速度持续偏低或下载失败时依次尝试国内镜像和 Gitee。也可以手动指定更新源。首次安装请下载发行版附件 `Qige.exe`，已有用户可直接在软件内更新。

已安装启格的用户可在「设置 → 关于」点击「立即更新」。启格会自动打开内置升级助手，原位安装并重启，保留原文件名和收纳库。无需另外下载助手。

如果遇到“访问被拒绝”，请先确认程序所在文件夹可写。原程序为只读时，可在文件属性中取消只读后重试。仍无法安装时，保存设置，打开 [更新助手](https://raw.githubusercontent.com/ViolentDragon/startGeek/qige-updates/Qige-Upgrade.exe)，核对原程序路径并点击「立即更新」。

助手未找到启格时，点击「选择程序」选中原来的启格。如果助手提示启格仍在运行，请右键托盘图标选择「退出」，安装会自动继续。程序所在的文件夹需要可写。

![启格启动面板](界面预览.png)

## 运行

在「设置 → 软件管理 → 管理分组」中可以新增空组。从桌面或资源管理器把软件拖到主面板、分组标签或「软件管理」页即可收纳，原文件保留在原位置。

在「设置 → Dock」按 **Ctrl + F** 搜索已收纳的软件。单击图标可固定到末尾，也可以把图标拖到上方预览区的指定位置。直接拖动固定图标排序，拖回软件库取消固定。点「保存设置」保留更改。

双击下载的 `Qige.exe`，按 **F5** 或点击右下角齿轮打开设置，再选择「扫描文件夹」或「从开始菜单添加」。在「面板与启动」可隐藏齿轮，隐藏后仍可右键软件图标或启格托盘图标选择「设置」。点击主面板右上角的「×」可最小化到托盘。要退出启格，右键托盘图标选择「退出」。适用于装有 .NET Framework 4.8 的 Windows 10 / 11。全盘检索需要运行 Everything，收纳库可独立使用。

## 从源码构建

在 Windows PowerShell 中从项目根目录运行：

```powershell
.\src\build.ps1
```

生成的 `Qige.exe` 位于项目根目录。使用 `-OutDir` 可以指定其他构建目录。

## 发布与自动上传

在 Windows 中双击项目根目录的 **`publish.cmd`** 即可发布。它会设置程序版本、构建 `Qige.exe`、提交代码，将 `main` 和版本标签推送到 GitHub，再上传 Release 附件并下载核对 SHA-256。首次使用需要安装 Git，并登录有权写入此仓库的 GitHub 账号。脚本使用 Git Credential Manager，也可从 `GH_TOKEN` 或 `GITHUB_TOKEN` 读取 API 令牌。Git 推送使用 Git 自己的凭证配置。

发布沿用三段式版本号，每次在最新正式标签上将末位加一，例如 **v3.2.3 → v3.2.4 → v3.2.5**。每次手动发布都会创建一版，即使源码没有变化。若发布中断，重新运行会先补完上次发布。如果此时还有新的改动，会再发布下一版。

从 3.2.176 起，GitHub 和 Gitee 发行页仅提供主程序 `Qige.exe` 和平台生成的源码包。更新清单、独立修复助手和可用的增量包保存在各自的 `qige-updates` 分支。发布脚本会从两端回读文件，核对 SHA-256，并使用旧版主程序与增量包还原新版。

正式发布时，脚本还会用启格的更新逻辑分别从 GitHub 和 Gitee 下载新版完整包。两边都验证通过后，自动删除 Gitee 紧邻上一版的所有上传附件，不另做备份。保留 GitHub 全部附件、两端发行记录、标签和源码。若上一版不存在或已清空，不会继续向前清理。下载校验失败会保留旧附件，清理中断后重新运行可续传并处理剩余附件。

根目录的 [publish.config.json](publish.config.json) 用 `deltaVersions` 控制增量包覆盖的历史版本数。当前设为 `0`，发布时跳过增量包生成，客户端直接下载完整包。以后改为 `3` 即可为同一主次版本下的前三个版本生成增量包。脚本只使用本地已校验的旧包，主程序校验完成后合计最多再等 5 秒，可用 `-DeltaWaitSeconds` 调整。只有比完整包小且能正确还原新版的增量包才会列入清单。

在「设置 → 关于」刷新后，点击「更新日志」可查看从 v3.2.178 起的新增功能、体验优化和问题修复。日志默认收起，展开后按版本从新到旧显示，升级后仍能查看全部历史。

发布时用 `-ReleaseNotes` 描述用户能感知的变化，每个功能点单独写一句。脚本会将说明和正式版本标签关联，后续版本会自动保留这些说明。`-Message` 用于提交记录。仅改动更新日志本身、发布、构建或内部实现时省略 `-ReleaseNotes`，日志会直接跳过该版本。可在 [publish.config.json](publish.config.json) 的 `releaseNotes` 中按版本补录或修订说明。

```powershell
# 修改完成后，提交、推送并发布一次
.\publish.ps1 -Message "调整面板搜索逻辑" -ReleaseNotes "优化软件搜索，支持按修改后的名称查找应用。"

# 持续监听，每次文件停止变化 30 秒后自动发布，Ctrl+C 结束
.\publish.ps1 -Watch
```

监听模式在项目内容变化后发布。监听范围由 `.gitignore` 和发布脚本中的项目路径确定。本机的收纳数据、构建缓存、生成的测试文件均不参与发布。

