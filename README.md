# 启格 · startGeek

Windows x64 软件收纳与快捷启动器。主面板、设置、Dock、顶栏、灵动岛及升级助手使用 Rust 和 Windows 原生接口。程序无需安装 .NET、WPF 或额外的 Rust 运行库。

[下载 Qige.exe](https://github.com/ViolentDragon/startGeek/releases/latest/download/Qige.exe) · [Gitee 发行页](https://gitee.com/silencedragon/start-geek/releases) · [使用说明](src/README.md)

## 使用和升级

双击 `Qige.exe`，或按 **Ctrl + Alt + 空格** 呼出面板。直接输入可查找软件，按 **F5** 打开设置。若已修改快捷键，沿用保存的组合键。

正式版继续使用 `%LOCALAPPDATA%\QigeLauncher` 下的收纳库和日历。原收纳库缺失或损坏时会尝试读取现有的 `library.json.bak`。只有正式版收纳库及其备份均不存在时，才从 `QigeLauncher-Rust` 导入原预览版数据。两套数据不会自动合并。升级前请退出独立预览版，避免同时接管任务栏。

在「设置 → 关于」检查更新、选择下载源或查看历史版本说明。下载后会校验每个分段以及完整程序，确认安装后原位更新并重启。请保留文件名 `Qige.exe`。手动更新时先退出启格，再覆盖该文件。若旧程序无法启动，可以从 [更新分支下载升级助手](https://raw.githubusercontent.com/ViolentDragon/startGeek/qige-updates/Qige-Upgrade.exe)。

## 从源码构建

在 Windows x64 上准备 Rust 1.85.1 的 `x86_64-pc-windows-gnu` 目标和 LLVM-MinGW 的 `x86_64-w64-mingw32-clang.exe`、`x86_64-w64-mingw32-windres.exe`。脚本优先使用本地编译器缓存，也可从 PATH 查找。在仓库根目录执行 `src\build-native.cmd`，即可生成独立文件 `Qige.exe`。首次构建会从 [scrcpy 的官方发行页](https://github.com/Genymobile/scrcpy/releases/tag/v5.0.1) 下载并校验 Windows x64 投屏包。离线构建可提前把 `scrcpy-win64-v5.0.1.zip` 放入 `%LOCALAPPDATA%\QigeBuildCache\scrcpy`。

构建脚本还会从官方 NuGet 包中提取并校验 WebView2 的 x64 原生加载器与许可文件，无需安装托管 SDK。离线构建时将 WebView2Loader.x64.dll 和 WebView2.LICENSE.txt 放入 %LOCALAPPDATA%\QigeBuildCache\webview\1.0.2903.40。

在仓库根目录执行以下命令。后两项分别编译升级助手和隔离测试程序。

```cmd
src\build-native.cmd
src\build-native.cmd tests\verify\native assistant
src\build-native.cmd tests\verify\native test
tests\verify\native\NativeTest.exe
```

测试使用独立桌面和临时数据，模拟多屏任务栏、微信会话、移动设备及升级下载。设置环境变量 `QIGE_NATIVE_SOAK=1` 可执行重复开关窗口和大型收纳库滚动测试。

## 发布

运行 `.\publish.ps1 -Message "提交说明" -ReleaseNotes "用户可见的变化"`，纯内部改动可省略 `-ReleaseNotes`。GitHub 和 Gitee 同步同一提交与标签。发行页仅上传 `Qige.exe`，平台另提供源码。更新清单、分段与助手保存在 `qige-updates` 分支。Gitee 上一版的上传附件在新版校验通过后清理，源码与 Git 历史保留。
