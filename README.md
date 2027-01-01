<p align="center">
  <img src="docs/images/desk-lattice.png" width="76" alt="">
</p>

<h1 align="center">桌格 · DeskLattice</h1>

<p align="center">
  Windows 桌面图标整理工具，支持自动分类、快捷查找和三种桌面布局。<br>
  <sub>Windows x64　·　预览版　·　MIT</sub>
</p>

<p align="center">
  <strong>简体中文</strong>　·　<a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/iope43/DeskLattice/releases">下载预览版</a>　 /　 <a href="#start">安装与使用</a>　 /　 <a href="#layouts">桌面布局</a>　 /　 <a href="#media">播放器与歌词</a>　 /　 <a href="#restore">恢复桌面</a>
</p>

![右侧布局示例，时钟与天气位于左上角，播放器、查找框和分类图标集中在右侧](docs/images/sidebar.png)

**整理图标时，原文件的位置和名称保持不变。** 随时可从托盘菜单恢复 Windows 桌面图标。

> 本项目由 GPT Astra 和 Gemini Neno 辅助开发。预览版可能存在缺陷，请谨慎使用。如遇问题，请在 [GitHub Issues](https://github.com/iope43/DeskLattice/issues) 提供软件版本、Windows 版本和复现步骤。请勿附上个人信息或 API 密钥。

<a id="start"></a>

## 安装与使用

在 [Releases](https://github.com/iope43/DeskLattice/releases) 页面展开对应版本的 **Assets**，选择安装版或便携版。

| 版本 | 文件名标识 | 使用方法 |
| --- | --- | --- |
| 安装版 | `Setup` · `.exe` | 运行安装程序，按提示完成安装。 |
| 便携版 | `Portable` · `.zip` | 将压缩包完整解压到固定目录，运行 `DeskLattice.exe`。 |

`Source code` 是源码包。[从源码构建](#build)需要 .NET 10 SDK。文件名含 `unsigned` 的预览包未经数字签名，运行前请确认来源，并核对发布页提供的 `SHA256SUMS.txt`。

1. **确认分类。** 首次启动时，桌格会显示分类预览。未识别的项目列在「待整理」中，可手动指定分类。
2. **启用桌格。** 选择「应用并接管桌面」后，Windows 原有的桌面图标会暂时隐藏。也可以选择「保留原生桌面」。
3. **查找应用。** 按 <kbd>Alt</kbd> + <kbd>Space</kbd>，输入名称或拼音首字母，用方向键选择，按 <kbd>Enter</kbd> 打开。快捷键被占用时，可左击系统托盘中的桌格图标。

<details>
<summary>界面语言与快捷键</summary>

右键托盘图标，在 **设置 → 常规** 中可更改界面语言、查找快捷键和开机自启选项。界面支持简体中文、繁体中文、英语、日语、韩语、德语、法语、西班牙语、葡萄牙语（巴西）和俄语。

</details>

<a id="layouts"></a>

## 桌面布局

从托盘菜单打开 **桌面布局**。默认的**右侧布局**通过标签切换分类。自 preview.22 起，播放器可单独拖动，也可贴齐图标面板。右键播放器，选择「重置播放器位置」即可还原。

| 三栏布局 | 自由分区 |
| :--- | :--- |
| [![三栏布局示例](docs/images/columns.png)](docs/images/columns.png) | [![自由分区示例](docs/images/free.png)](docs/images/free.png) |
| 左栏放置固定图标，中间显示常用应用，右栏显示播放器和分类。 | 各分类可独立移动和缩放。双击分区标题即可折叠或展开。 |

<sub>截图来自 preview.23 的 Windows 演示窗口，使用示例壁纸、天气和曲目信息。</sub>

<details>
<summary>观看 15 秒演示 · 切换分类、查找应用、移动播放器</summary>

![右侧布局脚本演示：切换到日常，搜索 Edge，将播放器移至面板左侧再归位](docs/images/demo.gif)

</details>

通过 **桌面布局 → 布局存档** 可分别保存各布局的位置。自由分区还会记录分区大小和折叠状态。载入存档时，全局配色也会一并恢复。

| 常用操作 | 入口 |
| --- | --- |
| 整理新增项目 | 右键托盘图标 → 收纳箱 |
| 调整已有分类 | 桌面布局 → 分类预览 |
| 固定应用 | 右键分类中的图标 → 添加到「常用」 |
| 同时启动游戏和配套工具 | 右键游戏 → 添加配套工具。在查找窗口选中该游戏，按 <kbd>Ctrl</kbd> + <kbd>Enter</kbd> |
| 更改面板底色和边框 | 右键托盘图标 → 外观与配色 |

<details>
<summary>自动分类与常用推荐</summary>

桌格根据快捷方式目标、程序名称、发行商、安装路径和文件类型建议分类。重新扫描时会保留手动调整的结果。

常用推荐只统计从桌格启动的项目，参考最近 7 天、30 天的启动次数及上次使用时间。手动固定的项目优先显示。关闭推荐会清除推荐统计，保留当前列表。

</details>

<a id="media"></a>

## 播放器与歌词

使用右侧布局或三栏布局时，可从托盘的 **小组件** 菜单开启播放器。右键播放器 → **音源**，选择自动跟随或指定客户端。

识别到 Spotify、网易云音乐、QQ 音乐等支持的客户端后，右键播放器 → **歌词**，即可查看全文、重新匹配或搜索歌词。

| 菜单 | 功能 |
| --- | --- |
| 歌词来源 | 连接本地 LRC 目录，选择在线词源，调整匹配顺序和最低匹配程度。 |
| 歌词翻译 | 设置翻译服务和目标语言，重新翻译当前歌曲或管理译文缓存。 |
| 时间同步 | 按 0.5 秒调整歌词时间，或启用「仅精确同步」。 |
| 歌词管理 | 导入原文或译词、导出双语 LRC、打开歌词目录或重新加载。 |

播放器未提供时间轴时，桌格可以估算播放进度。手动跳转后，歌词可能出现偏差。启用「仅精确同步」后，缺少时间轴的歌曲仍可查看全文。

<details>
<summary>歌词来源、翻译服务与缓存</summary>

在线词源默认关闭，需手动启用，包括 LRCLIB、Musixmatch、网易云音乐、QQ 音乐和酷狗音乐，也可配置自定义词源。Musixmatch 需要 API Key。词源可用性及歌词格式取决于服务商。第三方歌词接口仅用于个人学习与本机桌面辅助展示，本软件不提供音频下载或服务端歌词分发；歌词版权归原作者及对应平台所有，如相关权利人有异议，请联系移除。

在 **歌词翻译 → 自动翻译** 中，目标语言可跟随界面语言，也可单独指定。

- **本机翻译**需先启动 [LibreTranslate](https://docs.libretranslate.com/guides/installation/)，并安装源语言和目标语言所需的模型。默认地址为 `http://127.0.0.1:5000`。
- **在线翻译**支持 DeepSeek、千问、OpenAI、Gemini 和自定义 OpenAI 兼容接口。需配置相应服务，调用可能产生费用。
- **译文缓存**按歌曲和目标语言保存在本机。再次播放时可复用已有译文。需要更新时，选择「重新翻译当前歌曲」。

</details>

<a id="restore"></a>

## 恢复桌面与升级

右键托盘图标 → **恢复原生桌面**，即可重新显示 Windows 桌面图标。要关闭程序，请选择 **退出 DeskLattice**。

<details>
<summary>异常退出后，桌面图标仍未显示</summary>

守护进程会尝试恢复图标。如果图标仍不可见，请在程序目录打开 PowerShell，运行以下命令。

```powershell
.\DeskLattice.exe --restore-native
```

也可右键单击 Windows 桌面空白处，在「查看」中检查「显示桌面图标」是否已勾选。

</details>

升级前请备份 `%APPDATA%\DeskFlow`，关闭旧版自启，恢复原生桌面并退出旧版。使用便携版时，将新版解压到独立目录，再按需启用自启动。DeskFlow 和 DeskLattice 共用布局与恢复记录，请避免同时运行。

## 数据与隐私

- **桌面与配置**　布局和启动日志保存在 `%APPDATA%\DeskFlow`，图标缓存位于 `%LOCALAPPDATA%\DeskFlow`。桌面体检仅在确认后将选中的快捷方式移入回收站。
- **天气**　自动定位默认关闭。启用后，桌格使用近期的 Windows 定位结果，排除仅依据 IP 的位置，将坐标按 0.05° 取整。城市搜索和天气查询可能向 [Open-Meteo](https://open-meteo.com/) 或 [wttr.in](https://wttr.in/) 发送城市名或坐标。
- **歌词与翻译**　在线查词会发送歌名、歌手等匹配信息。启用在线翻译后，缺少译文的文本（包括本地 LRC 内容）会发送至所选服务。请仅提交有权分享的内容。翻译密钥由 Windows 在本机加密保存。歌词和译文缓存分别位于 `%LOCALAPPDATA%\DeskLattice\Lyrics` 下的 `Cache` 和 `TranslationCache` 目录。

<a id="build"></a>

## 从源码构建

项目使用 C#、WPF 和 .NET 10。在 Windows x64 上安装 .NET 10 SDK 后，在仓库根目录运行以下命令。

```powershell
dotnet build DeskFlow.sln -c Release
dotnet run --project tests/DeskFlow.Checks -c Release -- --skip-live-media
```

检查程序会读取本机桌面目录和已有布局，建议使用测试账户。界面测试、打包和验签步骤见[发布手册](RELEASING.md)。

## 许可与致谢

项目代码采用 [MIT 许可证](LICENSE)。离线地名索引基于 [GeoNames](https://www.geonames.org/export/) 的[中国地名数据](https://download.geonames.org/export/dump/CN.zip)（[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)），经筛选行政驻地、关联地级名称和坐标取整后生成。示例中的第三方图标和商标归各自权利人所有。
