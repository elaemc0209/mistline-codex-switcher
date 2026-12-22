# 山岚 · Mistline for Codex

**[下载 Windows 11 x64 安装包（v0.1.5 · MSI）](https://github.com/elaemc0209/mistline-codex-switcher/releases/download/v0.1.5/Mistline-for-Codex-0.1.5-win-x64.msi)**　·　[最新版本](https://github.com/elaemc0209/mistline-codex-switcher/releases/latest)　·　[SHA-256 校验值](https://github.com/elaemc0209/mistline-codex-switcher/releases/download/v0.1.5/SHA256SUMS.txt)

Windows 11 上的 Codex 账号切换与额度查看工具。按姓名、邮箱或备注搜索，比较 5 小时和每周剩余额度，确认后手动切换账号。

An unofficial Windows account switcher and quota viewer for Codex. Search saved accounts, compare remaining usage across both windows and confirm each switch. This independent project is not affiliated with OpenAI or other products named Mistline.

![山岚演示模式中的双窗口额度、搜索和账号切换](demo.png)

*演示界面使用虚构的姓名、邮箱和额度。*

## v0.1.5 更新

从 v0.1.1 升级后，可以在确认切换时正常退出并重开 Codex，单独设置山岚的网络代理，按账号或模型查看 Token 用量。新增的本机接口可读取脱敏额度，或打开指定账号的切换确认页。

## 安装与试用

升级前请退出正在运行的山岚（包括托盘实例），再运行新版 MSI。账号库与程序分开保存。

双击下载的 MSI，安装后从开始菜单打开 **Mistline for Codex**。首次打开可点「试用演示」，无需登录即可体验。安装包已包含 .NET 桌面运行时，无需另装 SDK。使用真实账号需要官方 Codex 桌面端和 CLI。

安装包尚未签名，Windows 可能提示未知发布者。请核对下载来源及 SHA-256 校验值。卸载应用时会保留本地加密账号库，清理方式见 [安全说明](SECURITY.md)。

从源码试用时，请先安装 .NET 8 SDK，再在项目根目录打开 PowerShell 运行以下命令。

```powershell
dotnet run --project Mistline.csproj -c Release -- --demo
```

正式使用前请阅读 [登录数据与恢复](SECURITY.md)。请只管理本人获准使用的账号。工具不代管密码，不自动切号，与 OpenAI 无隶属关系。

## 本机 Codex 接口（0.1.5）

先运行本机的山岚正式窗口，收至托盘也可以。以下 PowerShell 示例使用 MSI 默认安装目录。自行编译时将路径改为 `.\out\Mistline.exe`。

```powershell
$mistline = Join-Path $env:LOCALAPPDATA 'Programs\Mistline\Mistline.exe'
$quota = & $mistline --quota | ConvertFrom-Json
if (!$quota.ok) { throw $quota.error }
$quota.accounts | Select-Object id,current,state,readAt,fiveHour,weekly
```

命令通过同一 Windows 用户和会话的本机命名管道读取山岚最近一次查询结果。不会主动刷新、打开窗口或把登录资料交给调用方。需要即时更新时在山岚按 F5，刷新结束后再读取。输出为单行 JSON，时间均为 Unix 秒。

- `asOf` 是取快照的时间，`refreshing` 表示查询进行中，`readAt` 是该账号最近成功读取的时间。只有 `currentKnown` 为真时才能从 `current` 判断当前本机登录。切换后仍需在客户端确认在线身份。
- `id` 是本机账号和工作区组合指纹的前 16 位。结果不含姓名、邮箱、备注、凭据或会话内容。指纹可关联多次查询，请勿公开。
- `fiveHour` 和 `weekly` 分别含 `leftPercent` 和 `resetsAt`。有效的 0 表示该窗口用尽。缺失、过期或不可用的窗口为 null。不能据此推断账号所有模型是否可用。
- `recent` 表示两个窗口均有近 6 分钟内的读数。`incomplete` 表示至少一个窗口缺失或已到重置时间。`unknown` 表示没有记录，`stale` 表示超过 6 分钟或本机时间异常，`failed` 表示当前实例上次查询失败。重开后无法恢复失败标记，请核对读数时间。

需要核对指定账号时，将对应的 16 位编号传给 `& $mistline --review-switch $id | ConvertFrom-Json`。仅在山岚空闲、账号列表可用时打开既有确认窗口。`confirmation_required` 仅代表已展示，按 Esc 取消。切换并重启会中断运行中的任务，请先保存工作并等任务结束。没有自动提交、切后重放或按额度轮换功能。

退出码 0 表示查询成功或已展示确认页，2 表示参数错误，3 表示请求被拒绝（如 busy、already_current、unknown_or_ambiguous、preflight_failed），4 表示无法连接或未收到完整响应。超时时先检查窗口，避免重复操作。演示模式不提供接口。

## 运行

使用 MSI 安装后可从开始菜单启动。按下方[构建说明](#从源码构建)自行编译的版本可运行 `out\Mistline.exe`，需要 .NET 8 Desktop Runtime。工具不注册开机启动，不修改 Codex 的菜单。关闭窗口退出程序，点「收至托盘」后可单击托盘图标调回窗口。

- 想先了解界面，可在首次打开时点「试用演示」，或运行 `Mistline.exe --demo`。演示仅使用内存中的虚构账号。
- 运行 `Mistline.exe --check` 可离屏加载演示窗口。退出码 0 表示窗口及六个模拟账号行已加载，此检查不读取实际登录。
- 实际使用需要已登录的官方 Codex 桌面端、默认的文件登录方式，以及位于 `%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe` 的官方签名 CLI。自定义主目录、系统凭据库、API Key 和第三方网关不在本版支持范围内。
- 「关联当前账号」读取当前的默认登录，在本机保存加密副本。请先退出其他账号切换器，以免多个工具同时管理同一登录。
- 「添加账号 → 登录另一个账号」会从官方 CLI 获取登录网址。打开默认浏览器或复制链接到本机其他浏览器，核对所选邮箱和工作区。请勿转发链接，使用后清空剪贴板。重新关联相同用户和工作区会更新原记录。
- 点击列标题切换排序，再点一次反向。综合剩余取 5 小时与每周剩余百分比中较小的值，无法换算成实际可用 Token。当前账号固定在顶部。缺失或过期数据排在有效数据之后，指向时间可查看预计重置时刻。额度每 5 分钟尝试刷新，手动刷新间隔至少 15 秒，最多同时查询两个账号。
- 账号姓名取自本机最近一次登录资料中的显示名称，无需重新添加账号。设置备注后同时显示备注和姓名。缺少姓名和备注时显示邮箱前缀。姓名只用于显示与搜索，同名账号仍按用户与工作区独立管理。
- 用 Ctrl + F 搜索，F5 刷新，Esc 取消或清空搜索。「•••」可查看工作区指纹、修改备注、移除本地记录。移除副本不会撤销服务端授权。
- **切换前请保存草稿，等待任务结束。** 山岚会在确认后启动隐藏的 PowerShell 进程来请求 Codex 退出：先向该进程的所有顶层窗口发送关闭请求（WM_CLOSE），让客户端有机会保存状态；3 秒内没有退出时，再用 `taskkill` 结束该进程树。待后台进程结束后更换登录并重开。若 Codex 已关闭，可以在切换后选择「打开 Codex」。
- 检测到 CodexSwitch 时，确认切换会请求其空闲退出。两款工具独立维护账号列表，交替使用可能导致旧切换器的当前槽位与原账号不一致。请优先使用一款。独立 CLI、正在切换的其他实例或无法识别的窗口会阻止操作。关闭请求后仍超时会结束 Codex 进程树，也不能保证任务接续。

## 代理设置

点底栏「代理 · 自动」打开设置。默认沿用官方 CLI 的自动代理行为。要固定使用 Clash，请选「手动指定」，填入 Clash 当前的 HTTP 或混合端口，例如 `7897` 等同于 `http://127.0.0.1:7897`。也可输入带端口的 HTTP 或 HTTPS 代理地址。请勿填写控制端口、纯 SOCKS 端口、订阅链接或密码。

点「测试连接」会通过指定代理向 ChatGPT 首页发送不含账号信息的 HTTPS 请求。收到响应只能证明该地址可达，仍需点「保存」后按 F5 验证额度。手动设置作用于山岚启动的查询和登录 CLI，不修改系统、浏览器、Clash 或 Codex 桌面端配置。最近 10 个地址可以从下拉列表重选，选中后点「移除」并保存即可删除。改回自动时会保留列表。

## Codex Token 统计

点搜索框旁的「Token 统计」。首次使用点「更新全部」，也可从单个账号的「••• → Token 统计」进入后点「更新账号」。这些操作独立于 5 分钟额度刷新，不会切换账号。可选今天、近 7 天、近 30 天、近 90 天和全部日期。

- **账号一览**和**每日用量**按用户与工作区读取 ChatGPT 账户的累计 Token 和每日用量。累计值来自账户接口，区间合计只覆盖返回的日期，按本机日期筛选，缺失不补零。数据可能有结算延迟。跨账号合计按已获取的记录相加，含上次成功的旧值，多个工作区可能计入同一人的记录。不能用该合计反推剩余额度或费用。
- **模型明细**独立扫描本机 Codex 当前与归档会话，按每轮记录的完整型号分组。点击模型名可看该型号每天的用量，底部「全部模型」可以更换型号或取消筛选。默认看官方订阅渠道（会话头 `model_provider=openai`），其他及未识别渠道另列。用量取相邻累计计数的增量，重复值不计，计数回退时从新累计值重新计算。请求数按非零增量事件计。缺失型号单列。日期按本机时区计算。
- 模型统计覆盖仍可读取的会话，可能包含多账号、子任务和分支中的历史记录。会话创建者无法确定每轮的实际登录身份，模型用量不归到单个账号，也不与账户累计相加。模型名按会话记录显示，无法确认服务端内部路由。
- **积分中心**读取运行中的 [Agent 积分中心](http://127.0.0.1:17895) 的本机统计接口，同样可筛选型号和日期。中心可能对历史数据补档、按比例分配模型用量或沿用旧账户缓存，数值可能与本机会话统计不同。
- 两个模型视图的总量都为未命中输入、缓存读取、缓存写入和输出之和，命中率为缓存读取除以未命中输入与缓存读取之和。将指针停在行上可查看完整数值。
- 账户查询可独立运行。使用「积分中心」前请先启动本机服务，服务不可用时仍可查看账号页。演示模式只显示虚构数据。

## 使用边界

每次切换仅更新默认登录文件。本地项目、设置及历史仍可能共享。需要隔离的个人与组织账号应使用独立 Windows 用户。请遵守服务和所在组织的使用规则，不要共享登录或绕过使用限制。

已在 Windows 上验证额度读取、模拟切换和写入失败后的回滚。已完成一次真实账号切换、客户端重启和目标账号在线额度查询。切换后请核对实际登录，运行中的会话不保证恢复。自行编译的程序默认未签名。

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

项目受到 [CodexSwitch](https://github.com/heekkll/CodexSwitch) 的启发，独立开发和维护。

Token 统计参考 Agent 积分中心 3.19.10（Sirius，MIT）的账户字段和统计口径，以 C# 独立实现，通过本机 HTTP 接口读取模型汇总。未打包该项目的代码或数据。

使用 C#、WPF 及 Windows 当前用户数据保护功能。界面中的山景、标记和图形由本项目的矢量路径绘制。代码以公开的 [Codex App Server 协议](https://developers.openai.com/codex/app-server/) 和 [登录存储说明](https://developers.openai.com/codex/auth/) 为接口依据。项目从空仓库独立实现，未引入其他切换器的源码、图标、构建脚本或安装包。CLI 由用户自行安装，不随本项目分发。

## 许可证

项目以 [MIT License](LICENSE) 发布。提交问题时请使用演示数据，勿上传登录文件、账号库、真实账号截图或授权链接。
