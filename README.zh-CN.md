# shadowsocks-go GUI

> **简体中文** | [English](README.md)

一个使用 **.NET 11 + Avalonia UI 12.2** 编写的跨平台图形前端，用于管理
[database64128/shadowsocks-go](https://github.com/database64128/shadowsocks-go) v1.15.x 核心。

GUI 以自身功能为中心：不负责构建核心，也不在运行时读取 ss-go 源码。ss-go 的全部配置字段、
下拉选项与中英双语帮助都在开发阶段内置到代码中；每个配置文件仍是一份原样的 ss-go JSON，
未知字段会保留。

## v1.7.0-rc.6 更新（预发布）

- **窗口 / 任务栏 / 托盘节日像素图标同步**：抽出共享的 `SeasonalPixelArt` 像素图数据源并新增纯托管 64×64 RGBA PNG 生成器（`SeasonalIconFactory`），激活节日主题或 5 连点钻石彩蛋时，窗口图标、任务栏图标与托盘图标（及悬停提示）同步切换，关闭后自动恢复为默认 `Assets/app.png`。

## v1.7.0-rc.5 更新（预发布）

- **全平台 Native AOT 发布**：将 `release.yml` 切换为对应原生系统 runner（`windows-latest`、`windows-11-arm`、`ubuntu-latest`、`ubuntu-24.04-arm`，以及 `macos-15-intel` 交叉编译 `osx-arm64` 以规避 ARM64 macOS 排队），六个平台统一输出 `.NET 11` Native AOT 便携包，并清理 macOS `.dSYM` 符号目录。

## v1.7.0-rc.4 更新（预发布）

- **稳定版 / Beta（含 RC）双更新通道**：在 **设置 → GUI 更新** 新增 **更新通道** 下拉项。稳定版继续查询 `/releases/latest`；Beta / 预发布通道查询 `/releases?per_page=20`（跳过草稿并按 SemVer 选最高版本，包含 `rc/beta/alpha` 及同版本正式版），并在 `api.github.com` 不可达时自动回退解析 `releases.atom`。
- **SemVer 2.0 预发布比较与完整版本显示**：升级 `AppUpdateService.IsNewer` 正确比较预发布版本号（如 `1.7.0 > 1.7.0-rc.10 > 1.7.0-rc.2 > 1.6.7`，忽略 `+commit` 构建元数据），并新增 `CurrentVersionFull` 在设置页完整显示预发布版本号。

## v1.7.0-rc.3 更新（预发布）

- **Minecraft 风格节日彩蛋与隐藏彩蛋**：按日期自动触发圣诞节（12 月 24–26 日）、万圣节（10 月 31 日）、春节（农历除夕至元宵节）、中秋节、端午节、愚人节与元旦主题（基于 `ChineseLunisolarCalendar` 准确判定农历与闰月），包含 12×12 像素风矢量图标、轻量环境像素粒子、可点击切换的倾斜标语徽章，以及连点标题 5 次的隐藏钻石彩蛋。
- **支持关闭与预览**：在 **设置 → 外观与语言 → 节日彩蛋（MC 风格）** 新增下拉项，可随时在自动、关闭或任意指定节日之间即时切换并持久化。

## v1.7.0-rc.2 更新（预发布）

- **`win-x64` 与 `linux-x64` 切换为 Native AOT**：构建与发布工作流中 `win-x64` 和 `linux-x64` 改用 `.NET 11` Native AOT（`PublishAot=true`、`OptimizationPreference=Speed`、`IlcFoldIdenticalMethodBodies=true`、`StripSymbols=true`）；其余平台（`win-arm64`、`linux-arm64`、`osx-x64`、`osx-arm64`）继续保留全裁剪单文件构建（除交叉发布的 `osx-x64` 外启用 ReadyToRun）。
- **零反射架构与全裁剪**：关闭反射 JSON 序列化（`JsonSerializerIsReflectionEnabledByDefault=false`），开启 `IsTrimmable=true`、`TrimMode=full`、编译绑定及多项裁剪/运行时特性开关，并移除 `CommunityToolkit.Mvvm`。
- **源生成 JSON、类型化元数据与零分配辅助**：新增 `CfgMetadata`、`AppJsonContext` 与 `HostPort`，消除配置序列化、校验与 `FormBuilder` 绑定中的运行时反射，并在日志过滤与版本解析中改用 `GeneratedRegex` 与 `SearchValues`。
- **性能、安全与界面优化**：`AtomicFile` 单趟流式复制并计算 SHA-256；`CoreService` 立即检测启动早期崩溃；`SafeHttp` 增加 HTTPS→HTTP 重定向降级拦截与有界路线池；`ConfigDiff` 脱敏 ECH 密钥并构建 O(1) 祖先索引；`HomePage` 日志优化突发批量处理；统一列表项悬停/选中样式。
- **依赖升级**：Avalonia 升级至 `12.2.2`，`System.Security.Cryptography.ProtectedData` 升级至 `11.0.1`，`Microsoft.NET.Test.Sdk` 升级至 `18.13.0`，`xunit.runner.visualstudio` 升级至 `4.0.2`。

## v1.6.7 更新

- **全平台统一 `*-portable.tar.zst`，应用内单趟内存流式解压与零拷贝就地自更新**：保持全平台 `*-portable.tar.zst` 最小体积与 v1.6.6 自更新兼容（Windows 11 资源管理器原生即可一步解压到位），同时升级 `AppUpdateService` 与 `CoreService` 的解压链路，通过 `DecompressionStream → BoundedReadStream → TarReader` 单趟流式直出，彻底消除中间 `.tar` 文件落盘；GUI 自更新直接解压到程序同目录 `ShadowsocksGoGui.new`，替换阶段纯同卷原子改名不再二次拷贝。

## v1.6.6 更新

- **优化启动速度与内存占用，不再向 `%TEMP%\.net` 解压原生库**：发布构建关闭 `EnableCompressionInSingleFile` 与 `IncludeNativeLibrariesForSelfExtract`。托管程序集以未压缩方式直接内存映射运行（不再启动时解压到私有内存），Avalonia/SkiaSharp 原生库（Windows 下为 `av_libglesv2.dll`、`libHarfBuzzSharp.dll`、`libSkiaSharp.dll`，Linux/macOS 为对应 `.so`/`.dylib`）直接置于程序同目录，消除临时目录重复解压。
- **便携多文件自更新器与旧版防误覆盖保护**：发布包文件名统一调整为 `*-portable.tar.zst`，避免 v1.6.5 及以前版本的自更新器只替换单个 `ShadowsocksGoGui.exe` 遗漏 DLL 导致更新后无法启动（从 <=v1.6.5 升级请手动下载解压一次新便携包）。同时升级 `AppUpdateService`，完整支持多文件便携包校验、原子化替换、备份（`ShadowsocksGoGui.old`）、失败回滚与启动后自动清理。

## v1.6.5 更新

- **规则集、GeoIP、订阅与核心下载接入多路线自动回退与重试**：升级 `SafeHttp`，在遇到代理隧道返回 500、连接中断等瞬态传输异常时先重试一次，仍失败则按 `core`（核心代理）→ `system`（系统代理）→ `direct`（直连）自动回退，不再因单个代理节点偶发 500 直接报错中断。
- **GitHub 规则与 GeoIP 下载自动镜像回退**：从 `raw.githubusercontent.com` 下载规则集或 `Country.mmdb` 失败时，自动回退尝试 GitHub Releases 与 `cdn.jsdelivr.net` 镜像，并继续严格校验 `gob` / MMDB / 非 HTML 完整性。

## v1.6.4 更新

- **原生支持 `shadowsocks-go` 官方 `gob` 二进制域名集（`database64128/shadowsocks-go-domain-sets`）**：
  - 完整支持 `gob` 二进制域名集的在线下载、多文件批量导入、文件头校验（`BuilderGob`）、原子落盘与元信息预览；文本域名集同步保留 `# shadowsocks-go domain set capacity hint` 容量提示。
  - 导入时自动区分 `gob` 与文本并剥离 `ss-go-gob-` / `ss-go-` 文件名前缀；在配置页选入或同步规则集时自动写入正确的 `type: "gob"` / `"text"`。
  - 在线规则源按「shadowsocks-go 官方域名集（13 个 gob 全集）」「IP 前缀集（CIDR）」「其他经典 v2ray 文本（折叠）」分组，并实时显示「已添加」「推荐」徽章。
- **新增 GeoIP 国家数据库（`Country.mmdb`）管理**：
  - 在「域名与 IP 规则」页新增 GeoIP 卡片（统一存放于 `rules/geoip/Country.mmdb`），支持从 `Loyalsoldier/geoip` 下载/更新（可选 `Country.mmdb`、精简 `Country-only-cn-private.mmdb` 或 `GeoLite2-Country.mmdb`）、导入本地 `.mmdb`（含 MaxMind 文件头校验）以及一键写入当前配置路径。
- **一键推荐分流框架与全部更新**：
  - 新增「一键下载推荐规则包」（`category-ads-all`、`private`、`cn`、`geolocation-!cn@cn`、`private` 前缀集与 `Country.mmdb`）、「套用分流框架到当前配置」（自动补齐 `ads` → `reject`、`direct` → `private`/`cn`/`CN` GeoIP、`cn-verify-ip` → `geolocation-!cn@cn` 经 `system` DNS 校验 `CN` GeoIP，不覆盖已有服务器、客户端、密钥或自定义路由）与「更新全部规则」。

## v1.6.3 更新

- **修复新建配置与弹窗交互问题**：
  - 「新建配置文件」默认预填不重名名称（`my-profile`）并自动聚焦全选，其他输入弹窗也补齐自动聚焦与必填项红框/文字提示，彻底修复未改名称时点「创建」无反应的问题。
  - 修复按钮文字左对齐及取消/确定按钮高度不一致的问题；不可缩放弹窗改为自适应内容高度并隐藏多余的最小化/最大化按钮。
  - 修复原始 JSON 弹窗按钮显示 `ui.applyRaw` 原始键名的问题，改为弹窗内就地校验 JSON 语法，输错时不再关闭弹窗丢失编辑内容。
- **配置文件页与表单编辑器修复**：
  - 解析失败的损坏配置文件现在可直接在界面中用「原始 JSON」修复、重命名或删除；左侧长名称自动省略，不再把「当前」「无法解析」徽章挤出可视区域。
  - 修复重命名正在运行的配置文件后「待生效改动」提示条与差异追踪失效的问题。
  - 新增/删除/调整服务器、客户端、路由卡片顺序时保留其他卡片展开状态并自动展开新建项；路由前缀集下拉补齐全局规则库选项并自动声明 `router.prefixSets`；CA 证书路径列表新增「选择文件」按钮。
- **默认 MTU 改为 `1492` 并新增常见 MTU 预设下拉框**：
  - 模型、配置模板、编辑器默认项及订阅节点的默认 MTU 统一调整为 `1492`。
  - 服务器与客户端的 MTU 字段升级为常见中国/国际互联网 MTU 预设下拉框（含 `1500` / `1492` / `1480` / `1452` / `1440` / `1420` / `1400` / `1280` / `0` 及「自定义数值…」）。

## v1.6.2 更新

- **修复 `shadowsocks-go` 核心日志级别识别**：适配 `shadowsocks-go` v1.15.x `-zapConf console-nocolor` 的空格分隔 `WARN`/`ERROR`/`FATAL`/`INFO`/`DEBUG` 格式（同时兼容 `console-notime` 及新版 `tslog`/`slog` 格式），在不改动核心日志输出格式的前提下修复首页日志警告/错误着色与级别筛选。
- **新增核心日志简易排查提示**：
  - 对照 `shadowsocks-go` 核心真实输出日志内置中英双语提示，覆盖 DNS 超时/失败、SS-2022 系统时间偏差超过 30 秒、密钥/uPSK/重放校验失败、路由拒绝、出站/入站连接异常、UDP/MTU 超限以及启动端口占用/配置/规则集加载失败等常见场景。
  - 概览页日志区新增可忽略的顶部「最近异常提示条」（带出现次数统计）、命中行的行内轻提示与悬停说明（不影响原始脱敏日志复制），且过滤框支持按提示关键词检索。
  - 核心启动秒退时自动扫描末尾错误输出并在状态栏直接带出原因提示。

## v1.6.1 更新

- **修复打开配置页误报「配置已修改」的问题**：修复 `FormBuilder` 规则集下拉框和文本框在首次渲染时无条件触发变更事件导致自动保存并弹出重启提示条的问题；同时引入运行中配置 JSON 快照比对，无实质改动的保存/同步或改完恢复原值都不会再误报。
- **待生效改动高亮与差异查看**：
  - 与当前运行中核心不一致的字段、规则集行、折叠的卡片（服务器/客户端/DNS/路由）和高级分组会自动高亮并显示「已修改」角标，改回原值或重启核心后自动清除。
  - 概览页与配置页的重启提示横幅现在会直接列出改动了哪些字段，并新增「查看改动」按钮，可弹窗查看按颜色区分的改前/改后明细（密钥字段自动脱敏）。

## v1.6.0 更新

- **核心异常退出自动重启看门狗**：核心进程意外退出时支持可选的自动重启（指数退避、稳定运行后自动重置计数、达到上限停止以防死循环），并在界面弹出明显的异常退出提醒条。
- **修改运行中配置后的「重启生效」提示条**：编辑并保存当前正在运行的活动配置时，概览页和配置页会显示「重启核心以应用更改」横幅，支持一键重启生效。
- **自定义 Windows 系统代理绕过列表与一键重置**：支持在设置中自定义系统代理绕过列表（`ProxyOverride`，附带回环与内网段默认值），并新增「立即重置系统代理」按钮，可随时清理残留的系统代理配置。
- **概览页日志查看器增强**：支持按关键词与日志级别（`debug` / `info` / `warn` / `error`）实时筛选、暂停/继续自动滚动（并显示暂停期间的新增行数），以及虚拟化按级别着色的可选中日志列表。
- **Bug 修复、安全与性能优化**：修复核心生命周期与进程树清理、单实例唤醒竞态、原子写文件、Windows 保留文件名路径校验、严格 IP/CIDR/PSK 校验、订阅存储异常保护、HTTP 超时/重试及 UI 资源释放与重入等问题；优化日志脱敏、流量轮询与界面渲染的内存分配和主线程开销。

## v1.5.2 更新

- 修复 v1.5.0 起「检查更新」报 `GitHub API request failed` 的问题：核心未运行（或当前配置没有可用 HTTP 监听）时，GUI 的联网请求现在会回退到 Windows 系统代理，再不行才直连；不再像 v1.5.0 那样忽略系统代理直接连 GitHub。浏览器能打开 GitHub 而 GUI 更新失败的网络（公司代理、局域网代理或其他本地代理客户端）由此恢复。
- 更新检查与下载按路线依次尝试并自动回退：核心 HTTP 监听 → 系统代理 → 直连；某一跳连接失败即换下一跳，失败原因写入 `logs/gui.log`。
- `api.github.com` 不可用（被阻断或触发限流）时，改为从 `github.com/.../releases/latest` 的跳转地址读取最新 tag，按固定命名拼出 Windows 资产地址，并用发布的 `SHA256SUMS.txt` 校验后安装。
- 「检查更新」失败时不再只显示笼统的 `GitHub API request failed`，改为显示真实原因（超时、无法解析主机、HTTP 状态码，以及各代理路线的失败摘要）。
- 修复最新发布尚未上传资产时解析 JSON 空引用导致的误报失败。

## v1.5.1 更新

- 修复「设置 → GUI 更新」里的当前版本一直显示 `0.0.0`：版本号正则原先声明在 `CurrentVersion` 之后，静态初始化时还没赋值，读取失败后回退成了 `0.0.0`。v1.4.2 以来的版本都受影响。
- 随之修复自更新误判：以前认为任何发布（包括已安装的同一个版本）都比当前新，会反复提示「下载并安装」；现在按真实版本比较。
- 启动时的 User-Agent 恢复为 `ShadowsocksGoGui/<真实版本>`；版本读取出现意外异常时会写入 `logs/gui.log`，不再静默吞掉。

## v1.5.0 更新

- **订阅文件加密**：`subscriptions.json` 里的节点密码与 PSK（含 `iPSKs`）在 Windows 上用当前账户的 DPAPI 加密后落盘；文件被复制到其他机器或账户下无法解密，程序会明确报错，而不是当成空订阅。
- **存储失败时 fail closed**：订阅文件解密失败或损坏时，界面停止写入订阅，不会用空列表覆盖原文件；把文件恢复回去就能继续用。
- **日志脱敏**：界面日志框和「复制日志」都会把 `targetAddress`、`username` 换成占位符，截图或贴日志不会带出访问目标。
- **核心日志按天落盘**：`logs/core/ssgo_YYYYMMDD.out.log` 与 `.err.log`，命名与以前用 WinSW 托管时一致；默认保留 30 天，可在设置里改成 7/14/90 天或永久，界面可直接打开该目录。
- **启动时的订阅检查更克制**：等核心代理就绪后再检查，避免启动瞬间直连，也不会在离线时反复失败。
- **GUI 的联网请求走核心代理**：更新检查等请求不再依赖系统代理缓存。
- **核心更新更严格**：优先用 asset digest 校验，缺失时回退 `SHA256SUMS.txt`，两者都拿不到就拒绝安装；解压包与可执行文件都有大小上限。
- **配置往返更完整**：未知字段原样保留，`unixListeners` 的 `owner`/`group` 支持数字 UID/GID；修复删除正在运行的 profile 后的状态残留与核心进程句柄泄漏。
- CI 增加 Windows 测试矩阵。

## v1.4.4 更新

- Windows 系统代理同步现在只使用当前配置的本地 HTTP 监听，写入简单的 `host:port`；不再写 `http=...;https=...;socks=...` 高级格式，也不再回退 SOCKS5，Windows 设置页可以正常显示和编辑。
- 当前配置没有可用 HTTP 监听时不会启用系统代理，并恢复原设置。

## v1.4.3 更新

- 点击配置列表只会打开对应编辑器，不再把该配置设为当前配置，也不会重启核心或修改系统代理。
- 当前启用的配置显示绿色“当前”标记；未启用的配置显示“启用此配置”按钮，只有点击它才会切换当前配置和核心。
- 保存未启用的配置只写入对应 JSON 文件；新建、导入和复制的配置只打开编辑器，不会自动启用。
- 编辑器中的下拉选项和默认值改为按正在编辑的配置计算，不再使用当前启用配置的数据。

## v1.4.2 更新

- 配置文件、设置、规则集和订阅改为原子写入，并保留 `.bak` 恢复备份；删除或重命名 profile 时会清理备份，删除失败会明确提示，不再静默保留文件。
- 核心更新先暂存并用 `-version` 验证，通过后才替换正式核心；GUI 自更新在拿不到 SHA-256 摘要或校验文件时拒绝安装。
- 订阅支持 SIP008 JSON 和 Shadowsocks Go 客户端配置 URL，保留 `iPSKs`、Padding、TCP/UDP、MTU 与拨号参数；不再导入 SIP002 `ss://` 链接和 Base64 节点列表。
- 修正配置校验错误 key，以及 profile 相对路径使用的核心目录基准。

## v1.4.1 更新

- 新增可选的 Windows 系统代理同步：核心启动后，把当前用户的系统代理指向当前配置的 HTTP 监听端口（没有 HTTP 时使用 SOCKS5）；停止核心或退出程序时恢复原代理，切换配置时保持开启。
- 首页流量统计默认选中当前配置的 HTTP 服务器，不再固定选第一个服务器；手动切换后刷新不会重置。
- 包含 v1.4.0 的开机启动工作目录修复与 `build` 工作流。

## v1.4.0 更新

- 修复 Windows 开机启动时核心找不到 GeoLite2 数据库的问题：启动核心时把工作目录固定为核心 exe 所在目录，`maxmind-geoip/Country.mmdb` 这类相对路径现在能正确解析。
- 配置校验使用同一个核心目录作为相对路径基准；路由需要 GeoIP 匹配而数据库缺失时，会明确报错。
- 新增 `build` GitHub Actions 工作流：推送到 `master` 或提交 PR 时构建 win-x64 自包含单文件，并上传 artifact。

## 下载

Windows x64 自包含便携版可从
[GitHub Releases](https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/latest) 下载：
`ShadowsocksGoGui-v1.6.7-windows-x64-portable.tar.zst`。将压缩包内全部文件（`ShadowsocksGoGui.exe` 与同目录原生 `.dll`）解压到同一文件夹后运行 `ShadowsocksGoGui.exe`（Windows 11 自带资源管理器支持一步直接解压 `.tar.zst`，旧系统可用 `tar --zstd -xf` 或 7-Zip 24.09+），无需安装 .NET 运行时。原生库随程序同目录存放（不再每次解压到 `%TEMP%\.net`），且已关闭单文件本体压缩（托管程序集直接内存映射加载，避免启动解压耗时与额外内存开销）。

发布页同时提供 Windows x64/arm64、Linux x64/arm64、macOS x64/arm64 便携资产：

- Windows / Linux / macOS：`*-portable.tar.zst`
- 校验文件：`SHA256SUMS.txt`

macOS 资产未签名/未公证，首次运行可能需要右键选择“打开”；Linux 需要常规桌面图形库。

## 功能

- **概览 / Home**：选择并启动/停止当前配置文件，查看服务器、客户端、路由和 API 监听器概况；
  如果配置启用了 REST API，会定时请求 `/api/ssm/v1/servers` 与各服务器的 `stats`，展示上下行流量、
  数据包、TCP/UDP 会话数和按用户统计；支持清空计数、复制/清空核心日志。
- **配置文件 / Profiles**：任意数量 profile 的增删改、复制、重命名、导入、导出；按 section 编辑
  `servers`、`clients`、`clientGroups`、`dns`、`router`、`api`、`certs` 等所有字段；服务器/客户端/
  规则条目默认折叠，展开后按需构建表单；路由规则里的客户端从已定义客户端和客户端组的下拉框选择。
- **可靠性 / Reliability**：profile、规则集、设置和订阅的写入采用原子替换，并保留 `.bak` 备份用于恢复；
  删除或重命名 profile 时会一并清理备份。GUI 自更新在拿不到资产摘要或校验文件时拒绝安装。
- **域名与 IP 规则 / Domain & Prefix Sets**：维护全局域名集和 IP 前缀集，支持在线下载常用规则源、
  从本地文件导入、新建空规则集、编辑来源与预览；下载时自动把 v2ray 的
  `domain:`/`full:`/`regex:` 归一化为 ss-go 的 `suffix:`/`domain:`/`regexp:`。
- **订阅 / Subscriptions**：支持 SIP008 JSON 订阅和 Shadowsocks Go 客户端配置（包括
  `shadowsocks-uri-generator` 生成的 `clients` 格式）；在线更新、全部更新、节点可用性标记，
  以及把节点添加为客户端、合并为客户端组或直接新建 profile。
  ss-go v1.15 只实现 Shadowsocks 2022，经典 AEAD 节点会标记为不可用。
- **设置 / Settings**：核心路径（留空时自动在数据目录 `core/`、程序目录和 `PATH` 中查找）、
  版本检测、GitHub Releases 更新检查与自动下载、GUI 自身更新（下载 `*-portable.tar.zst`、校验 SHA-256、
  单趟内存流式解压并就地替换当前程序文件后重启）、界面语言（简体中文/English）、主题、日志级别、
  流量刷新间隔、删除前确认、启动时检查订阅更新等。
- **托盘与开机启动 / Tray & startup**：可启用托盘图标并在关闭窗口后继续后台运行；支持登录 Windows
  后自动启动（当前用户 `Run` 注册表，仅便携 exe）、启动时最小化到托盘，并可指定一个固定配置或
  沿用上次关闭时的配置作为启动配置，也可在启动后自动连接。可选同步 Windows 系统代理：使用
  当前配置的 HTTP 监听端口（SOCKS5 不写入 Windows 系统代理）；停止核心或退出程序时恢复原代理，
  切换配置时保持开启。
  托盘右键菜单可直接切换配置；
  如果核心正在运行，会先停止并用新配置重启。再次启动程序会唤醒已运行的窗口，不会重复启动核心。
  更新到新版本并正常启动后，会自动删除同目录下的上一个版本备份（`ShadowsocksGoGui.old` 及旧版遗留的 `ShadowsocksGoGui.exe.old`）。

## 构建与运行

需要 **.NET 11 SDK**（仅安装 .NET Runtime 不够）。

```powershell
dotnet restore
dotnet build src/ShadowsocksGoGui/ShadowsocksGoGui.csproj
dotnet run --project src/ShadowsocksGoGui/ShadowsocksGoGui.csproj
```

单元测试（覆盖配置读写与原子替换、订阅解析、规则映射、版本比较）：

```powershell
dotnet test tests/ShadowsocksGoGui.Tests/ShadowsocksGoGui.Tests.csproj
```

发布（以 Windows x64 为例，框架依赖模式）：

```powershell
dotnet publish src/ShadowsocksGoGui/ShadowsocksGoGui.csproj `
  -c Release -r win-x64 --self-contained false -o publish/win-x64
```

如需自包含便携版（全裁剪 + ReadyToRun 预编译 + 未压缩单文件托管包 + 同目录原生库，不解压到临时目录），可把 `--self-contained false` 改为 `true` 并加上 `-p:PublishSingleFile=true -p:PublishTrimmed=true -p:PublishReadyToRun=true -p:IncludeNativeLibrariesForSelfExtract=false -p:EnableCompressionInSingleFile=false`。
macOS/Linux 可用对应的 RID，例如 `osx-arm64`、`linux-x64`（跨操作系统交叉发布时省略 `-p:PublishReadyToRun=true`）。

## 自动发布

从 v1.3.0 起，`.github/workflows/release.yml` 在 GitHub Release 发布后自动构建以下自包含便携版本，并上传到该 Release：

- Windows x64 / arm64
- Linux x64 / arm64
- macOS x64 / arm64

构建目标只区分操作系统和 CPU 架构（x64/arm64）；`x86-64-v2/v3/v4` 不是 .NET RID，不单独打包。

发布工作流所有平台统一产出 `*-portable.tar.zst`（关闭单文件本体压缩与原生库自解压，避免启动解压到内存及 `%TEMP%\.net`）：Windows 的 `*-portable.tar.zst` 供单趟流式 GUI 自更新使用，Linux/macOS 也使用 `*-portable.tar.zst`。工作流会生成汇总的 `SHA256SUMS.txt`。macOS 资产未签名/未公证，首次运行可能需要右键选择“打开”；Linux 需要常规桌面图形库。

Release tag 必须指向包含该工作流的提交，工作流会按 tag 去掉前缀 `v` 后覆盖 exe 的版本号。

## 核心程序

首次使用时在 **设置 → 核心程序** 中指定 `ss-go` 可执行文件，或点击“下载最新版”从
GitHub Releases 获取。也可以把可执行文件放到数据目录的 `core/` 下，GUI 会自动找到。
ss-go 提供 `-confPath`、`-testConf`、`-fmtConf`、`-version` 等 CLI 参数；GUI 使用其中的
`-confPath`、`-testConf` 和 `-version`，启动核心时会带上 `-confPath`、`-logLevel` 和
`-zapConf console-nocolor`，并把标准输出/错误实时显示在概览页。

## 数据目录

默认位于系统应用数据目录下的 `ShadowsocksGoGui`：

- Windows：`%APPDATA%\ShadowsocksGoGui`
- macOS/Linux：通常为 `~/.config/ShadowsocksGoGui`

目录结构：

```text
profiles/                 # 每个 profile 一份 ss-go JSON
rules/domains/            # 域名规则集
rules/prefixes/           # IP 前缀规则集
rules/library.json        # 规则集元数据
subscriptions/            # 订阅与解析出的节点
core/                     # 自动下载的 ss-go 可执行文件
logs/gui.log              # GUI 自身日志
logs/core/                # 核心标准输出/错误，按天滚动（见下）
settings.json             # GUI 设置（不写入 ss-go 配置）
```

### 核心日志

默认开启，按天写入，命名与当初用 WinSW 托管 `shadowsocks-go` 时一致：

```text
logs/core/ssgo_20260804.out.log   # 核心标准输出 + GUI 生命周期行（[gui] started/stopping…）
logs/core/ssgo_20260804.err.log   # 核心标准错误
```

- 追加写、UTF-8（无 BOM）、LF 换行，跨零点自动切换到当天文件，核心重启也会接着写。
- 默认保留 30 天，可在设置 → 运行 → 「核心日志保留」改成 7/14/90 天或永久保留；过期文件在启动时和跨天时清理。
- **文件里是核心的原始输出**，含每个连接的目标地址与用户名；界面和剪贴板仍是脱敏后的内容。
  目录权限为仅当前用户可访问（Unix `0700`，Windows 去掉继承的 ACE），请勿把文件直接贴到公开场合。
- 输出量由日志级别决定：默认 `warn` 只记警告和错误，要看到连接明细请在设置里把日志级别调到 `info`。
- 关闭开关后不再生成新文件，已有文件保留。旧版 WinSW 的日志不会自动迁移。

## 规则集格式

- 域名规则：`domain:example.com`（精确）、`suffix:example.com`（后缀）、`keyword:foo`、
  `regexp:^ads\.`。
- IP 前缀规则：标准 CIDR，例如 `1.2.3.0/24`、`2001:db8::/32`。
- 注释以 `#` 开头；下载后的文件统一为 UTF-8（无 BOM）、LF 换行。

## 项目结构

```text
src/ShadowsocksGoGui/
  Models/          # ss-go 配置模型、协议常量
  Services/        # 配置读写、核心进程、REST API、规则集、订阅、校验
  Localization/    # 中英文字符串与字段帮助
  Ui/
    Schema.cs      # 字段/分组 schema
    ChoiceHub.cs   # 各类下拉数据源
    FormBuilder.cs # 通用表单构建器
    Pages/         # 五个功能页
    MainWindow.cs  # 标签页与全局状态
```

## 说明

- 这不是 ss-go 的官方项目，仅提供图形配置与运行管理。
- Windows 版目前未做 Authenticode 签名，首次运行可能触发 SmartScreen；请只从官方 Release 下载，并核对 `SHA256SUMS.txt`。
- 删除 profile、规则集或订阅前可在设置中开启确认弹窗。
- 自动保存：配置文件在有效修改后短暂防抖保存；关闭窗口时也会保存当前 profile。
