# DeskLattice 发布手册

当前版本 0.2.0-preview.23。此仓库只包含源码、测试、打包脚本、文档和工作流。没有上传服务端，也没有内置签名证书。

## 1 · 发布产物结构

正式发布与预览发布均提供两种形态外加校验文件（预览未签名包带 `-unsigned` 后缀）：

| 文件 | 形态 | 说明 |
|---|---|---|
| `DeskLattice-<版本>-win-x64-Setup[-unsigned].exe` | 安装版（推荐普通用户） | Inno Setup 6 单用户安装（默认 `%LOCALAPPDATA%\Programs\DeskLattice`，无需管理员提权，保持 Medium 完整性），支持开始菜单快捷方式、「恢复原生桌面」快捷入口、可选桌面快捷方式与开机自启、覆盖升级及安全卸载 |
| `DeskLattice-<版本>-win-x64-Portable[-unsigned].zip` | 单文件绿色便携版 | .NET 10 单文件自包含打包，根目录仅有 `DeskLattice.exe`、`使用说明.txt`、`LICENSE` 与 `licenses/` 许可目录，不含 `createdump.exe` 与零散 DLL |
| `SHA256SUMS.txt` | 完整性校验 | 安装版与便携版的 SHA-256 校验和 |

安全与恢复保障：
- 安装/升级前通过 `Local\DeskFlow.Main` 互斥锁检测运行中的实例，避免强杀接管中的进程；若存在残留会话记录，替换前自动执行 `--restore-native`。
- 卸载前若存在未恢复的桌面会话记录，自动执行 `--restore-native`；仅当 `HKCU\...\Run\DeskLattice` 指向当前安装目录的 `DeskLattice.exe` 时才移除自启项；默认保留用户布局与缓存。

## 2 · 本机验收

使用普通 Windows x64 用户，在未继承 Low 完整性标签的独立构建目录（例如 `D:\DeskLatticeBuilds` 下的全新检出）中执行。需要 .NET 10 SDK 与 Inno Setup 6（`ISCC.exe`），兼容 Windows PowerShell 5.1 与 PowerShell 7+。不要移除安全标签或关闭 SmartScreen。

~~~powershell
./eng/build.ps1
./eng/package.ps1 -Mode unsigned
~~~

构建脚本要求全新的输出目录（默认 `artifacts/<版本>`，也可通过 `-OutputRoot` 指定 `D:\DeskLatticeBuilds` 下的独立目录）。脚本依次执行全部检查、单文件发布并归档运行时许可到 `licenses/`。打包脚本会检查根目录文件白名单、进程完整性（`--check-integrity`）、媒体会话初始化（`--check-media`）、ZIP 解压后逐文件 SHA-256 比对、以及安装版静默安装 → 哈希与完整性校验 → 静默卸载清理。只有 `ready` 子目录里的产物属于候选发布物。

在已验证来源、完整解压或安装的目录中可手动复核诊断入口（均在加载个人布局、改动自启和接管桌面之前退出，不发送播放指令）：

~~~powershell
foreach ($mode in '--check-integrity','--check-media') {
    $p = Start-Process .\DeskLattice.exe -ArgumentList $mode -Wait -PassThru
    "$mode  $($p.ExitCode)"
}
~~~

| 检查 | 结果 |
|---|---|
| `--check-integrity` | 0 为中等或更高，5 为过低或无法验证。正常启动遇到这种情况会停止 |
| `--check-media` | 0 为初始化成功且检测到会话，4 为初始化成功但当前无会话，3 为初始化失败或超时 |

进程权限和签名信誉是两项独立检查。诊断通过也不能替代实际播放、歌词定位、安装/卸载与音量控制测试。

## 3 · GitHub Actions（连接仓库后）

工作流 `.github/workflows/windows.yml` 在 `main` 推送和 PR 时只编译和测试。CI 跳过真实 Explorer 基线、个人布局、真实桌面扫描基准和实时媒体检查。手动运行 `Windows preview and signing` 才会上传 Actions 构件，不会创建公开 Release。公开仓库中的 Actions 构件也可能被下载。

- `unsigned` 仅接受 `-preview.N` 版本，产出带 `-unsigned` 后缀的 Setup 安装包、Portable 便携 ZIP 与 `SHA256SUMS.txt`。
- `signed` 仅接受与项目版本一致的 `v` 标签，例如 `v0.2.0-preview.19`。采用两段签名：先签单文件 `DeskLattice.exe` 并验证后打包 Portable ZIP 与 Setup，再签 `DeskLattice-*-Setup.exe` 并完成静默安装/卸载与完整性复核。禁止签名失败后降级为未签名版本。
- 手动发布前，用独立机器验证下载到的安装包与便携包，检查 SHA-256、签名状态和真实使用行为。不要将工作区、个人配置、签名输入或诊断日志作为下载包。

## 4 · SignPath 接入清单

先核对 [Foundation 要求](https://signpath.org/terms.html)，只有项目及申请者通过审核才可使用其签名。准备项目主页、既往发布记录、维护者、许可、隐私说明以及可审核的构建记录。按批准后的要求补充签名归属声明。

1. 安装并配置 [SignPath GitHub 集成](https://docs.signpath.io/trusted-build-systems/github)，限制到目标仓库、工作流和受信任的标签，强制人工审批。
2. 单文件构建下需签名的项目二进制为 `DeskLattice.exe` 与安装包 `DeskLattice-<版本>-win-x64-Setup.exe`，均执行 Authenticode 签名并加时间戳。微软自带运行时不参与本项目签名。
3. 保护 `signing` 环境，要求审批并限制到受保护的版本标签。签名令牌只保存在该环境的 Secret `SIGNPATH_API_TOKEN` 中。仅授予提交权限，不能审批。不要使用仓库级或 `build` 环境的签名令牌。
4. 设置 `signing` 环境变量 `SIGNPATH_ORGANIZATION_ID`、`SIGNPATH_PROJECT_SLUG`、`SIGNPATH_POLICY_SLUG`、`SIGNPATH_SIGNER_SUBJECT`。最后一项填写经独立确认的签名证书完整 Subject。签名前审核工作流、依赖版本及标签指向，正式使用时将外部操作固定到已审核的提交。
5. 验签要求 `DeskLattice.exe` 与 `Setup.exe` 均有效、发布者吻合且具有时间戳。校验和在最终签名验证后计算。凭据、证书私钥和审批记录不进入源码仓库。

## 5 · 真机发布门槛

- [ ] 普通账户测试安装版双击安装、开始菜单快捷方式、覆盖升级与卸载恢复原生桌面。
- [ ] 普通账户全新解压便携版，核对仅 1 个 `DeskLattice.exe` 与 `licenses/`，首次启动保留原生桌面。
- [ ] 正常接管与退出、连续 Win+D、托盘子菜单、Explorer 重启、混合缩放多屏。
- [ ] 独立测试账户验证主进程异常退出后看门狗还原，以及开始菜单「恢复原生桌面」与 `--restore-native`。
- [ ] QQ 音乐、网易云音乐和 Spotify 各测试音源切换、暂停、跳转、中文译词和切歌。
- [ ] 从实际下载路径验收完整性、签名和 `SHA256SUMS.txt`。记录未通过项目，不得把 CI 通过写成真机通过。
