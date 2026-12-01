# shadowsocks-go GUI

一个使用 **.NET 11 + Avalonia UI 12.2.0** 编写的跨平台图形前端，用于管理
[database64128/shadowsocks-go](https://github.com/database64128/shadowsocks-go) v1.15.x 核心。

GUI 以自身功能为中心：不负责构建核心，也不在运行时读取 ss-go 源码。ss-go 的全部配置字段、
下拉选项与中英双语帮助都在开发阶段内置到代码中；每个配置文件仍是一份原样的 ss-go JSON，
未知字段会保留。

## v1.3.0 更新

- 全套升级到 **.NET 11**：`TargetFramework` 改为 `net11.0`，通过 `global.json` 锁定 SDK `11.0.100`；Avalonia 保持 `12.2.0`。
- 新增 GitHub Actions 发布流水线：发布 Release 后自动构建 Windows、Linux、macOS 的 x64/arm64 自包含单文件。
- Windows 同时提供 `.zip` 和供 GUI 自更新使用的 `.tar.zst`；Linux/macOS 提供 `.tar.gz`；自动生成 `SHA256SUMS.txt`。

## 下载

Windows x64 自包含单文件版可从
[GitHub Releases](https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/latest) 下载：
`ShadowsocksGoGui-v1.3.0-windows-x64.tar.zst`。解压后直接运行 `ShadowsocksGoGui.exe`，无需安装 .NET 运行时。
`tar.zst` 可用 7-Zip 24.09+ 或 `zstd` + `tar` 解压。

v1.3.0 同时提供 Windows x64/arm64、Linux x64/arm64、macOS x64/arm64 资产：

- Windows：`.zip` 和 `.tar.zst`
- Linux / macOS：`.tar.gz`
- 校验文件：`SHA256SUMS.txt`

macOS 资产未签名/未公证，首次运行可能需要右键选择“打开”；Linux 需要常规桌面图形库。

> 打包格式从下一个 Release 起统一为 `.tar.zst`：Windows、Linux、macOS 都不再生成 `.zip` 或 `.tar.gz`。v1.3.0 已发布资产仍保留现有格式。

## 功能

- **概览 / Home**：选择并启动/停止当前配置文件，查看服务器、客户端、路由和 API 监听器概况；
  如果配置启用了 REST API，会定时请求 `/api/ssm/v1/servers` 与各服务器的 `stats`，展示上下行流量、
  数据包、TCP/UDP 会话数和按用户统计；支持清空计数、复制/清空核心日志。
- **配置文件 / Profiles**：任意数量 profile 的增删改、复制、重命名、导入、导出；按 section 编辑
  `servers`、`clients`、`clientGroups`、`dns`、`router`、`api`、`certs` 等所有字段；服务器/客户端/
  规则条目默认折叠，展开后按需构建表单；路由规则里的客户端从已定义客户端和客户端组的下拉框选择。
- **域名与 IP 规则 / Domain & Prefix Sets**：维护全局域名集和 IP 前缀集，支持在线下载常用规则源、
  从本地文件导入、新建空规则集、编辑来源与预览；下载时自动把 v2ray 的
  `domain:`/`full:`/`regex:` 归一化为 ss-go 的 `suffix:`/`domain:`/`regexp:`。
- **订阅 / Subscriptions**：支持 SIP008 JSON、Base64 节点列表和 `ss://` 链接；在线更新、全部更新、
  节点可用性标记，以及把节点添加为客户端、合并为客户端组或直接新建 profile。
  ss-go v1.15 只实现 Shadowsocks 2022，经典 AEAD 节点会标记为不可用。
- **设置 / Settings**：核心路径（留空时自动在数据目录 `core/`、程序目录和 `PATH` 中查找）、
  版本检测、GitHub Releases 更新检查与自动下载、GUI 自身更新（下载 `tar.zst`、校验 SHA-256、
  替换当前 exe 并重启）、界面语言（简体中文/English）、主题、日志级别、
  流量刷新间隔、删除前确认、启动时检查订阅更新等。
- **托盘与开机启动 / Tray & startup**：可启用托盘图标并在关闭窗口后继续后台运行；支持登录 Windows
  后自动启动（当前用户 `Run` 注册表，仅便携 exe）、启动时最小化到托盘，并可指定一个固定配置或
  沿用上次关闭时的配置作为启动配置，也可在启动后自动连接。托盘右键菜单可直接切换配置；
  如果核心正在运行，会先停止并用新配置重启。再次启动程序会唤醒已运行的窗口，不会重复启动核心。
  更新到新版本并正常启动后，会自动删除同目录下的上一个版本备份 `ShadowsocksGoGui.exe.old`。

## 构建与运行

需要 **.NET 11 SDK**（仅安装 .NET Runtime 不够）。

```powershell
dotnet restore
dotnet build src/ShadowsocksGoGui/ShadowsocksGoGui.csproj
dotnet run --project src/ShadowsocksGoGui/ShadowsocksGoGui.csproj
```

单元测试（覆盖配置读写、订阅解析、规则映射与版本比较）：

```powershell
dotnet test tests/ShadowsocksGoGui.Tests/ShadowsocksGoGui.Tests.csproj
```

发布（以 Windows x64 为例，框架依赖模式）：

```powershell
dotnet publish src/ShadowsocksGoGui/ShadowsocksGoGui.csproj `
  -c Release -r win-x64 --self-contained false -o publish/win-x64
```

如需自包含单文件，可把 `--self-contained false` 改为 `true` 并加上 `-p:PublishSingleFile=true`。
macOS/Linux 可用对应的 RID，例如 `osx-arm64`、`linux-x64`。

## 自动发布

从 v1.3.0 起，`.github/workflows/release.yml` 在 GitHub Release 发布后自动构建以下自包含单文件版本，并上传到该 Release：

- Windows x64 / arm64
- Linux x64 / arm64
- macOS x64 / arm64

构建目标只区分操作系统和 CPU 架构（x64/arm64）；`x86-64-v2/v3/v4` 不是 .NET RID，不单独打包。

从下一个 Release 起，所有平台统一产出 `.tar.zst`：Windows 的 `.tar.zst` 继续供 GUI 自更新使用，Linux/macOS 也改为 `.tar.zst`，不再生成 `.zip` 或 `.tar.gz`。工作流会生成汇总的 `SHA256SUMS.txt`。macOS 资产未签名/未公证，首次运行可能需要右键选择“打开”；Linux 需要常规桌面图形库。

Release tag 必须指向包含该工作流的提交，工作流会按 tag 去掉前缀 `v` 后覆盖 exe 的版本号。

## 核心程序

首次使用时在 **设置 → 核心程序** 中指定 `ss-go` 可执行文件，或点击“下载最新版”从
GitHub Releases 获取。也可以把可执行文件放到数据目录的 `core/` 下，GUI 会自动找到。
支持的 CLI 参数包括 `-confPath`、`-testConf`、`-fmtConf`、`-version` 等；GUI 启动核心时会带上
`-confPath`、`-logLevel` 和 `-zapConf console-nocolor`，并把标准输出/错误实时显示在概览页。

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
settings.json             # GUI 设置（不写入 ss-go 配置）
```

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
