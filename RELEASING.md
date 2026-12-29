# DeskLattice 发布手册

当前版本 0.2.0-preview.2。此仓库只包含源码、测试、文档和工作流。没有上传服务端，也没有内置签名证书。

## 1 · 本机验收

使用普通 Windows x64 用户，在未继承 Low 完整性标签的独立开发目录检出可信源码。需要 PowerShell 7.2+ 和 .NET 10 SDK。不要移除安全标签或关闭 SmartScreen。编译前先检查来源，避免在不可信的工作目录中直接执行脚本。

~~~powershell
./eng/build.ps1
./eng/package.ps1 -Mode unsigned
~~~

构建脚本要求全新的 artifacts/<版本> 路径。旧输出会保留，重复构建请使用干净检出。脚本会测试、发布自包含应用并复制运行时许可。打包脚本会在归档前和解压后检查进程完整性，拒绝低完整性输出，并比对全部文件。只有 ready 子目录里的 ZIP 和 SHA256SUMS.txt 属于候选发布物。

在已验证来源、完整解压的目录中使用以下命令。两个诊断入口均在加载个人布局、改动自启和接管桌面之前退出，不发送播放指令。

~~~powershell
foreach ($mode in '--check-integrity','--check-media') {
    $p = Start-Process .\DeskLattice.exe -ArgumentList $mode -Wait -PassThru
    "$mode  $($p.ExitCode)"
}
~~~

| 检查 | 结果 |
|---|---|
| --check-integrity | 0 为中等或更高，5 为过低或无法验证。正常启动遇到这种情况会停止 |
| --check-media | 0 为初始化成功且检测到会话，4 为初始化成功但当前无会话，3 为初始化失败或超时 |

进程权限和签名信誉是两项独立检查。诊断通过也不能替代实际播放、歌词定位与音量控制测试。

## 2 · GitHub Actions（仅未来连接仓库后）

工作流 .github/workflows/windows.yml 在 main 推送和 PR 时只编译和测试。CI 跳过真实 Explorer 基线、个人布局、真实桌面扫描基准和实时媒体检查。手动运行 Windows preview and signing 才会上传 Actions 构件，不会创建公开 Release。公开仓库中的 Actions 构件也可能被下载。

- unsigned 仅接受 -preview.N 版本。下载构件后取出带 unsigned 后缀的应用 ZIP 和校验文件。
- signed 仅接受与项目版本一致的 v 标签，例如 v0.2.0-preview.2。禁止签名失败后降级为未签名版本。
- 手动发布前，用独立机器验证下载到的 ZIP，检查 SHA-256、签名状态和真实使用行为。不要将工作区、个人配置、签名输入或诊断日志作为下载包。

## 3 · SignPath 接入清单

先核对 [Foundation 要求](https://signpath.org/terms.html)，只有项目及申请者通过审核才可使用其签名。准备项目主页、既往发布记录、维护者、许可、隐私说明以及可审核的构建记录。按批准后的要求补充签名归属声明。

1. 安装并配置 [SignPath GitHub 集成](https://docs.signpath.io/trusted-build-systems/github)，限制到目标仓库、工作流和受信任的标签，强制人工审批。
2. 项目默认 artifact configuration 使用 ZIP 根节点，只匹配根目录的 DeskLattice.exe 与 DeskLattice.dll，均执行 Authenticode 签名并加时间戳。微软自带运行时不参与本项目签名。
3. 保护 signing 环境，要求审批并限制到受保护的版本标签。签名令牌只保存在该环境的 Secret SIGNPATH_API_TOKEN 中。仅授予提交权限，不能审批。不要使用仓库级或 build 环境的签名令牌。
4. 设置 signing 环境变量 SIGNPATH_ORGANIZATION_ID、SIGNPATH_PROJECT_SLUG、SIGNPATH_POLICY_SLUG、SIGNPATH_SIGNER_SUBJECT。最后一项填写经独立确认的签名证书完整 Subject。签名前审核工作流、依赖版本及标签指向，正式使用时将外部操作固定到已审核的提交。
5. 验签要求两份文件都有效、发布者吻合且具有时间戳。校验和在签名后计算。凭据、证书私钥和审批记录不进入源码仓库。

## 4 · 真机发布门槛

- [ ] 普通账户全新安装，首次启动保留原生桌面；旧版先取消自启、恢复图标并退出。
- [ ] 正常接管与退出、连续 Win+D、托盘子菜单、Explorer 重启、混合缩放多屏。
- [ ] 独立测试账户验证主进程异常退出后看门狗还原，以及 --restore-native。
- [ ] QQ 音乐、网易云音乐和 Spotify 各测试音源切换、暂停、跳转、中文译词和切歌。
- [ ] 从实际下载路径验收完整性、签名和 SHA-256。记录未通过项目，不得把 CI 通过写成真机通过。
