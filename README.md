# Mistline for Codex · 山岚

**山岚 · Codex 账号管理器**

一个独立的 Windows 桌面工具，用于管理本人获准使用的 Codex 登录。搜索姓名、邮箱或备注，比较剩余额度，手动确认切换。第三方项目，与 OpenAI 无隶属关系。

## 运行

在 Windows 11 x64 上安装 .NET 8 Desktop Runtime。完整解压便携包后运行 Mistline.exe。工具不注册开机启动，不修改 Codex 的菜单。关闭窗口退出程序，点「收至托盘」后可单击托盘图标调回窗口。

- 想先了解界面，可在首次打开时点「试用演示」，或运行 `Mistline.exe --demo`。演示仅使用内存中的虚构账号。
- 运行 `Mistline.exe --check` 可离屏加载演示窗口。退出码 0 表示窗口及六个模拟账号行已加载，此检查不读取实际登录。
- 实际使用需要已登录的官方 Codex 桌面端、默认的文件登录方式，以及位于 `%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe` 的官方签名 CLI。自定义主目录、系统凭据库、API Key 和第三方网关不在本版支持范围内。
- 「关联当前账号」读取当前的默认登录，在本机保存加密副本。请先退出其他账号切换器，以免多个工具同时管理同一登录。
- 「添加账号 → 登录另一个账号」会从官方 CLI 获取登录网址。打开默认浏览器或复制链接到本机其他浏览器，核对所选邮箱和工作区。请勿转发链接，使用后清空剪贴板。重新关联相同用户和工作区会更新原记录。
- 点击列标题切换排序，再点一次反向。综合剩余取 5 小时与每周剩余百分比中较小的值，无法换算成实际可用 Token。当前账号固定在顶部。缺失或过期数据排在有效数据之后，指向时间可查看预计重置时刻。额度每 5 分钟尝试刷新，手动刷新间隔至少 15 秒，最多同时查询两个账号。
- 账号姓名取自本机最近一次登录资料中的显示名称，无需重新添加账号。设置备注后同时显示备注和姓名。缺少姓名和备注时显示邮箱前缀。姓名只用于显示与搜索，同名账号仍按用户与工作区独立管理。
- 用 Ctrl + F 搜索，F5 刷新，Esc 取消或清空搜索。「•••」可查看工作区指纹、修改备注、移除本地记录。移除副本不会撤销服务端授权。
- 切换前请保存任务，完全退出 Codex 桌面端、CLI 和其他切换工具。如果仍有相关进程，山岚会停止切换。切换成功后可选「打开 Codex」，请重新核实账号与工作区。工具不强制结束其他进程，不承诺任务接续。

## 使用边界

每次切换仅更新默认登录文件。本地项目、设置及历史仍可能共享。需要隔离的个人与组织账号应使用独立 Windows 用户。请遵守服务和所在组织的使用规则，不要共享登录或绕过使用限制。

登录存储、失败恢复和风险见 [SECURITY.md](SECURITY.md)。本版本为本地验证版本，尚未签名。发布前应在隔离 Windows 用户下完成双账号真机验收。

## 从源码构建

使用 Windows 上的 .NET 8 SDK 和 PowerShell，在项目根目录执行以下命令。

```powershell
dotnet build Mistline.csproj -c Release
dotnet run --project tests/Mistline.Tests.csproj -c Release
dotnet run --project tests/Mistline.Tests.csproj -c Release -- --probe
dotnet publish Mistline.csproj -c Release --self-contained false -o out
```

默认测试使用生成的虚构身份、临时登录文件和离屏 WPF 窗口。可选的 --probe 只在临时空目录调用官方 CLI，读取空登录、生成并取消临时登录请求，不打开浏览器。测试不切换桌面账号。传入以 .png 结尾的路径可保存虚构数据的窗口预览。

## 设计与来源

项目受到 [CodexSwitch](https://github.com/heekkll/CodexSwitch) 的启发，由独立项目 Mistline for Codex 实现和维护。

使用 C#、WPF 及 Windows 当前用户数据保护功能。界面中的山景、标记和图形由本项目的矢量路径绘制。代码以公开的 [Codex App Server 协议](https://developers.openai.com/codex/app-server/) 和 [登录存储说明](https://developers.openai.com/codex/auth/) 为接口依据。项目从空仓库独立实现，未引入其他切换器的源码、图标、构建脚本或安装包。CLI 由用户自行安装，不随本项目分发。
