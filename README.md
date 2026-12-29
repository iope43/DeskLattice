# DeskLattice · 桌格

适用于 Windows x64 的透明桌面整理工具。左侧放 20 个可选快捷入口，中间显示时间、天气和常用应用，右侧显示正在播放的媒体和可展开的分类。支持拖动面板、壁纸配色、游戏联动启动和拼音首字母速启。

**Windows x64 · .NET 10 · MIT**

[构建、验签和恢复检查](RELEASING.md) · [项目许可](LICENSE)

## 安装和使用

1. 发布后从 Releases 下载 `DeskLattice-0.2.0-preview.2-win-x64-unsigned.zip`。完整解压到固定目录，例如用户目录下的 Apps\DeskLattice。运行时已包含在内，请保留全部文件。
2. 双击 `DeskLattice.exe`。首次使用默认保留 Windows 图标。在系统托盘右键 DeskLattice，选择「接管原生桌面」启用三栏。已有用户会沿用之前的设置。
3. 左击托盘图标打开速启，默认热键为 Alt+Space。若冲突，请在设置中修改。媒体控制取决于播放器提供的系统接口。
4. 在托盘选择「恢复原生桌面」可撤销接管。更新或移除前，关闭本程序的开机自启，正常退出并确认桌面已恢复，再替换整个程序目录。

## 音乐和双语歌词

- 使用 Windows 系统媒体会话（SMTC）。支持上报会话的 QQ 音乐、网易云音乐、酷狗、酷我、汽水、咪咕及 Spotify。播放器未出现时，先在播放器内开启系统媒体控制并播放一首歌。客户端未提供的进度或控制能力无法补齐。
- 右键播放器 → 音源，可手动固定当前应用。当前会话暂停或停止时，自动模式会优先选择唯一正在播放的国内音乐应用。
- 右键播放器 → 歌词 → 导入原文或双语。请选择有使用权的 UTF-8 时间轴 LRC。相同时间戳的两行依次作为原文和中文，也可以另选「导入中文译词」。程序不抓取在线歌词。
- 可批量将「歌手 - 歌名.lrc」和「歌手 - 歌名.zh.lrc」放入「打开歌词目录」指向的 %LOCALAPPDATA%\DeskLattice\Lyrics，选择「重新加载」。手动导入的副本优先。匹配按歌手和曲名进行，同名不同版本请检查时间轴。
- 有播放进度时，歌词显示在播放器的标题和歌手位置。可提前或延后 0.5 秒。无进度时选择「查看全文」手动滚动。
- 中文译词优先。另可自行在本机安装 [LibreTranslate](https://docs.libretranslate.com/guides/installation/) 和相应翻译模型，开启「本机自动翻译 · 本次运行」。只向 http://127.0.0.1:5000/translate 发送本地歌词中缺少翻译的行，要求服务支持数组及无需密钥。译文仅保留在内存中，默认不开启。安装包不含翻译模型。
- Spotify 音源右键可打开已点赞歌曲，在 Spotify 内开启智能随机。桌格的随机按钮只调用普通随机开关，无法识别或保持智能随机状态。

## 从旧版升级

如已使用旧版 DeskFlow，请先在旧版关闭开机自启、选择恢复原生桌面并正常退出。旧版与新版共用布局、互斥锁和桌面恢复记录，不能同时运行。建议备份 %APPDATA%\DeskFlow。新版本开机自启需单独开启。

## 恢复与隐私

- 分类、常用和配对只存引用。体检清理需确认，仅尝试将选中的快捷方式移入回收站。请只启动可信的脚本和应用。
- 接管时会启动一个独立看门狗。若异常退出后图标未恢复，在解压目录打开 PowerShell，执行 `.\DeskLattice.exe --restore-native`。恢复失败时保留会话记录。若仍不可见，请在 Windows 桌面右键 → 查看 → 显示桌面图标。
- 布局和启动日志保存在 `%APPDATA%\DeskFlow`，图标缓存位于 `%LOCALAPPDATA%\DeskFlow`。布局中含本机路径和快捷方式参数，请勿公开上传个人配置。
- 自动定位默认关闭。开启后通过 ipwho.is 获取 IP 所在地。城市搜索和天气查询可能向 [Open-Meteo](https://open-meteo.com/) 或 [wttr.in](https://wttr.in/) 发送城市或坐标。代理可能影响定位。
- 文件名带 unsigned 的预览版未签名。请核对发布来源和 SHA-256，遇到安全提示时不要关闭系统防护。Windows 冷启动、Explorer 重启、混合 DPI 热插拔仍需更多真机验证。

## 从源码构建

在 Windows x64 安装 .NET 10 SDK，在仓库根目录执行以下命令。检查程序会读取本机桌面目录和现有布局进行兼容性检查，建议在测试账户运行。桌面层级测试使用独立窗口。

~~~powershell
dotnet build DeskFlow.sln -c Release
dotnet build tests/DeskFlow.Checks -c Release
dotnet run --project tests/DeskFlow.Checks -c Release --no-build -- --skip-live-media
dotnet run --project tests/DeskFlow.Checks -c Release --no-build -- --stage-ui
dotnet run --project tests/DeskFlow.Checks -c Release --no-build -- --desktop-layer
dotnet publish src/DeskFlow/DeskFlow.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -o dist/DeskLattice
~~~

打包时一并附上对应运行时的许可文件和第三方声明。