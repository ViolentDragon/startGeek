# 启格 · startGeek

Windows 软件收纳与快捷启动器。默认按 **Ctrl + Alt + 空格** 呼出，单击图标启动软件，直接打字即可搜索。支持文件夹扫描、分组标签和 Everything 全盘检索。启动面板采用浅色磨砂、大图标与底部分组栏，右键图标可加入分组，也支持批量移动分组。内置「星潮」行星海岸壁纸，软件图标可以从 12 款内置样式中选择，也可以使用自己的图片。

[下载最新版 Qige.exe](https://github.com/ViolentDragon/startGeek/releases/latest/download/Qige.exe) · [所有版本](https://github.com/ViolentDragon/startGeek/releases) · [使用说明](src/README.md)

![启格启动面板](界面预览.png)

## 运行

在「设置 → 软件管理 → 管理分组」中可以新增空组。从桌面或资源管理器把软件拖到主面板、分组标签或「软件管理」页即可收纳，原文件保留在原位置。

双击下载的 `Qige.exe`，右键面板选择「设置」，或按 **F5** 打开设置，再选择「扫描文件夹」或「从开始菜单添加」。设置也可从右下角齿轮打开，在「面板与启动」可隐藏齿轮。点主面板右上角的「−」收起到托盘，点「×」退出启格。适用于装有 .NET Framework 4.8 的 Windows 10 / 11。全盘检索需要运行 Everything，收纳库可独立使用。

## 从源码构建

在 Windows PowerShell 中从项目根目录运行：

```powershell
.\src\build.ps1
```

生成的 `Qige.exe` 位于项目根目录。使用 `-OutDir` 可以指定其他构建目录。

## 发布与自动上传

在 Windows 中双击项目根目录的 **`publish.cmd`** 即可发布。它会设置程序版本、构建 `Qige.exe`、提交代码，将 `main` 和版本标签推送到 GitHub，再上传 Release 附件并下载核对 SHA-256。首次使用需要安装 Git，并登录有权写入此仓库的 GitHub 账号。脚本使用 Git Credential Manager，也可从 `GH_TOKEN` 或 `GITHUB_TOKEN` 读取 API 令牌。Git 推送使用 Git 自己的凭证配置。

发布沿用三段式版本号，每次在最新正式标签上将末位加一，例如 **v3.2.3 → v3.2.4 → v3.2.5**。每次手动发布都会创建一版，即使源码没有变化。若发布中断，重新运行会先补完上次发布。如果此时还有新的改动，会再发布下一版。

每次发布都保留完整的 `Qige.exe`，并用之前三个正式版本的原始附件生成对应的 `Qige-from-v版本号.delta`。发布脚本会重新下载差量包，逐一还原并核对新版程序的 SHA-256。手动安装时请直接下载 `Qige.exe`。

```powershell
# 修改完成后，提交、推送并发布一次
.\publish.ps1 -Message "改进软件启动面板"

# 持续监听，每次文件停止变化 30 秒后自动发布，Ctrl+C 结束
.\publish.ps1 -Watch
```

监听模式在项目内容变化后发布。监听范围由 `.gitignore` 和发布脚本中的项目路径确定。本机的收纳数据、构建缓存、生成的测试文件均不参与发布。

