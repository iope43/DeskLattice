; DeskLattice Simplified Chinese localization for Inno Setup 6 (UTF-8)

[LangOptions]
LanguageName=简体中文
LanguageID=$0804
LanguageCodePage=936
DialogFontName=Microsoft YaHei UI
DialogFontSize=9
WelcomeFontName=Microsoft YaHei UI
WelcomeFontSize=12
TitleFontName=Microsoft YaHei UI
TitleFontSize=24
CopyrightFontName=Microsoft YaHei UI
CopyrightFontSize=9

[Messages]
SetupAppTitle=安装程序
SetupWindowTitle=安装 - %1
UninstallAppTitle=卸载程序
UninstallAppFullTitle=%1 卸载程序

InformationTitle=信息
ConfirmTitle=确认
ErrorTitle=错误

SetupLdrStartupMessage=将要安装 %1。是否继续？
LdrCannotCreateTemp=无法创建临时文件，安装已中止。
LdrCannotExecTemp=无法在临时目录中执行文件，安装已中止。

LastErrorMessage=%1。%n%n错误 %2：%3
SetupFileMissing=安装目录中缺少文件 %1。请解决该问题或重新获取程序副本。
SetupFileCorrupt=安装文件已损坏，请重新获取程序副本。
SetupFileCorruptOrWrongVer=安装文件已损坏，或与当前安装程序版本不兼容。
InvalidParameter=命令行包含无效参数：%n%n%1
SetupAlreadyRunning=安装程序已在运行。
WindowsVersionNotSupported=此程序不支持当前计算机运行的 Windows 版本。
WindowsServicePackRequired=此程序需要 %1 Service Pack %2 或更高版本。
NotOnThisPlatform=此程序无法在 %1 上运行。
OnlyOnThisPlatform=此程序必须在 %1 上运行。
OnlyOnTheseArchitectures=此程序仅支持以下处理器架构的 Windows：%n%n%1
WinVersionTooLowError=此程序需要 %1 版本 %2 或更高版本。
WinVersionTooHighError=此程序无法安装在 %1 版本 %2 或更高版本上。

AdminPrivilegesRequired=安装此程序需要管理员权限。
PowerUserPrivilegesRequired=安装此程序需要管理员或 Power Users 组成员权限。
SetupAppRunningError=检测到 %1 正在运行。%n%n请先从系统托盘正常退出 %1（确保原生桌面已恢复），然后点击「确定」继续，或点击「取消」退出安装。
UninstallAppRunningError=检测到 %1 正在运行。%n%n请先从系统托盘正常退出 %1（确保原生桌面已恢复），然后点击「确定」继续，或点击「取消」退出卸载。

ErrorCreatingDir=安装程序无法创建目录“%1”
ErrorTooManyFilesInDir=无法在目录“%1”中创建文件，因为该目录包含过多文件

ExitSetupTitle=退出安装程序
ExitSetupMessage=安装尚未完成。如果现在退出，程序将不会被安装。%n%n您可以稍后再次运行安装程序以完成安装。%n%n确定要退出安装吗？
AboutSetupMenuItem=关于安装程序(&A)...
AboutSetupTitle=关于安装程序
AboutSetupMessage=%1 版本 %2%n%3%n%n%1 主页：%n%4
AboutSetupNote=
TranslatorNote=

ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonInstall=安装(&I)
ButtonOK=确定
ButtonCancel=取消
ButtonYes=是(&Y)
ButtonYesToAll=全是(&A)
ButtonNo=否(&N)
ButtonNoToAll=全否(&O)
ButtonFinish=完成(&F)
ButtonBrowse=浏览(&R)...
ButtonWizardBrowse=浏览(&R)...
ButtonNewFolder=新建文件夹(&M)

SelectLanguageTitle=选择安装语言
SelectLanguageLabel=请选择安装过程中使用的语言：

ClickNext=点击「下一步」继续，或点击「取消」退出安装。
BeveledLabel=DeskLattice · 桌格
BrowseDialogTitle=浏览文件夹
BrowseDialogLabel=在下方列表中选择一个文件夹，然后点击「确定」。
NewFolderName=新建文件夹

WelcomeLabel1=欢迎安装 [name]
WelcomeLabel2=将在您的计算机上安装 [name/ver]。%n%n安装目录默认位于当前用户目录，无需管理员权限。建议先退出正在运行的旧版程序再继续。

WizardLicense=许可协议
LicenseLabel=继续前请阅读以下许可协议。
LicenseLabel3=请阅读以下许可协议，您必须接受此协议条款才能继续安装。
LicenseAccepted=我同意此协议(&A)
LicenseNotAccepted=我不同意此协议(&D)

WizardSelectDir=选择安装位置
SelectDirDesc=您想将 [name] 安装到哪里？
SelectDirLabel3=安装程序将把 [name] 安装到以下文件夹。
SelectDirBrowseLabel=点击「下一步」继续。如需选择其他文件夹，请点击「浏览」。
DiskSpaceGBLabel=至少需要 [gb] GB 可用磁盘空间。
DiskSpaceMBLabel=至少需要 [mb] MB 可用磁盘空间。
DirExistsTitle=文件夹已存在
DirExists=文件夹：%n%n%1%n%n已存在。是否仍要安装到此文件夹？
DirDoesntExistTitle=文件夹不存在
DirDoesntExist=文件夹：%n%n%1%n%n不存在。是否创建该文件夹？

WizardSelectTasks=选择附加任务
SelectTasksDesc=要执行哪些附加任务？
SelectTasksLabel2=请选择安装 [name] 时要执行的附加任务，然后点击「下一步」。

WizardReady=准备安装
ReadyLabel1=安装程序现已准备好在您的计算机上安装 [name]。
ReadyLabel2a=点击「安装」继续安装；如需复查或更改设置，请点击「上一步」。
ReadyLabel2b=点击「安装」继续安装。
ReadyMemoUserInfo=用户信息：
ReadyMemoDir=目标位置：
ReadyMemoType=安装类型：
ReadyMemoComponents=选定组件：
ReadyMemoGroup=开始菜单文件夹：
ReadyMemoTasks=附加任务：

PreparingDesc=安装程序正在准备安装 [name]。
PreviousInstallNotCompleted=先前程序的安装或卸载未完成，请重启计算机后再试。
CannotContinue=安装无法继续，请点击「取消」退出。
ApplicationsFound=以下应用程序正在使用需要更新的文件。建议先关闭它们。
ApplicationsFound2=以下应用程序正在使用需要更新的文件。建议先关闭它们。
CloseApplications=自动关闭应用程序(&A)
DontCloseApplications=不关闭应用程序(&D)
ErrorCloseApplications=安装程序无法自动关闭所有应用程序。建议先手动关闭后再继续。
PrepareToInstallNeedsRestart=安装程序需要重启计算机后才能继续。

WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候...

FinishedHeadingLabel=[name] 安装完成
FinishedLabelNoIcons=已在您的计算机上完成 [name] 的安装。
FinishedLabel=已在您的计算机上完成 [name] 的安装。您可以通过开始菜单快捷方式启动程序。
ClickFinish=点击「完成」退出安装程序。
FinishedRestartLabel=需要重启计算机才能完成 [name] 的安装。是否立即重启？
FinishedRestartMessage=需要重启计算机才能完成 [name] 的安装。%n%n是否立即重启？
ShowReadmeCheck=查看使用说明
YesRadio=是，立即重启计算机(&Y)
NoRadio=否，稍后手动重启(&N)
RunEntryExec=运行 %1
RunEntryShellExec=查看 %1

StatusExtractFiles=正在释放文件...
StatusCreateIcons=正在创建快捷方式...
StatusCreateIniEntries=正在写入配置项...
StatusCreateRegistryEntries=正在写入注册表项...
StatusRegisterFiles=正在注册文件...
StatusSavingUninstall=正在保存卸载信息...
StatusRunProgram=正在完成安装...
StatusRestartingApplications=正在重新启动应用程序...
StatusRollback=正在回滚更改...

ErrorInternal2=内部错误：%1
ErrorFunctionFailedNoCode=%1 失败
ErrorFunctionFailed=%1 失败；代码 %2
ErrorFunctionFailedWithMessage=%1 失败；代码 %2。%n%3
ErrorExecutingProgram=无法执行文件：%n%1

ErrorRegOpenKey=打开注册表项出错：%n%1\%2
ErrorRegCreateKey=创建注册表项出错：%n%1\%2
ErrorRegWriteKey=写入注册表项出错：%n%1\%2

ErrorIniEntry=在文件“%1”中创建 INI 项出错。

FileAbortRetryIgnoreSkipNotRecommended=跳过此文件（不推荐）(&S)
FileAbortRetryIgnoreIgnoreNotRecommended=忽略此错误并继续（不推荐）(&I)
SourceIsCorrupted=源文件已损坏
SourceDoesntExist=源文件“%1”不存在
ExistingFileReadOnly2=现有文件为只读，无法替换：%n%n%1
ErrorReadingExistingDest=尝试读取现有文件时出错：
FileExistsSelectAction=选择操作
FileExists2=文件已存在。
FileExistsOverwriteExisting=覆盖现有文件(&O)
FileExistsKeepExisting=保留现有文件(&K)
FileExistsOverwriteOrKeepAll=对后续冲突执行相同操作(&D)
ErrorChangingAttr=尝试更改现有文件属性时出错：
ErrorCreatingTemp=尝试在目标目录创建临时文件时出错：
ErrorReadingSource=尝试读取源文件时出错：
ErrorCopying=尝试复制文件时出错：
ErrorReplacingExistingFile=尝试替换现有文件时出错：
ErrorRestartReplace=RestartReplace 失败：
ErrorRenamingTemp=尝试重命名目标目录中的文件时出错：
ErrorRegisterServer=无法注册 DLL/OCX：%1
ErrorRegSvr32Failed=RegSvr32 失败，退出代码 %1
ErrorRegisterTypeLib=无法注册类型库：%1

UninstallNotFound=文件“%1”不存在，无法卸载。
UninstallOpenError=无法打开文件“%1”，无法卸载。
UninstallUnsupportedVer=卸载日志文件“%1”的格式不被此版本卸载程序支持。
UninstallUnknownEntry=卸载日志中遇到未知项（%1）
ConfirmUninstall=确定要完全卸载 %1 及其所有组件吗？
UninstallOnlyOnWin64=此安装只能在 64 位 Windows 上卸载。
OnlyAdminCanUninstall=此安装只能由具有管理员权限的用户卸载。
UninstallStatusLabel=正在从您的计算机中卸载 %1，请稍候...
UninstalledAll=已成功从您的计算机中卸载 %1。
UninstalledMost=%1 卸载完成。%n%n部分文件或文件夹未能自动移除，您可以稍后手动删除。
UninstalledAndNeedsRestart=需要重启计算机才能完成 %1 的卸载。%n%n是否立即重启？
UninstallDataCorrupted=“%1”文件已损坏，无法卸载。

[CustomMessages]
CreateDesktopIcon=创建桌面快捷方式
AdditionalIcons=快捷方式：
AdditionalOptions=启动选项：
EnableAutoStart=开机自动启动 DeskLattice
LaunchProgram=立即启动 %1
RestoreDesktopShortcut=恢复原生桌面
UninstallShortcut=卸载 DeskLattice
RemoveUserDataPrompt=是否同时删除个人桌面布局、歌词缓存与设置？%n%n选择「否」将保留个人配置（%APPDATA%\DeskFlow 与 %LOCALAPPDATA%\DeskLattice），便于日后重新安装时恢复。
