# Terracotta 联机核心

DPL 不修改、不重新实现 Terracotta。启动器只负责：

1. 首次运行时把内置的 Terracotta 二进制解压到 `%AppData%\DPL\terracotta\`；
2. 以独立进程启动它（`--hmcl2 <port-file>` / `--hmcl <port-file>`），通过本地 HTTP API 创建 / 加入房间；
3. 退出时停止该进程。

## 已内置版本

当前目录已内置 Terracotta v0.4.2（Windows x86_64）：

- `terracotta.exe`
- `VCRUNTIME140.DLL`（Terracotta Windows 发行包自带的运行库，必须与 exe 同目录）

构建时它们会被嵌入程序集，首次运行由 `TerracottaBinaryProvider` 解压到
`%AppData%\DPL\terracotta\`。

## 进程模式说明

Terracotta 没有 `--host` / `--guest` 这类命令行角色参数。它启动后是一个本地 HTTP 服务，
DPL 使用 `--hmcl2 <port-file>`（Windows；其他平台为 `--hmcl <port-file>`）启动未经修改的
二进制，从 `<port-file>` 读取端口，再通过 `/state/scanning` 创建房间、
`/state/guesting` 加入房间并轮询 `/state` 获取状态。这属于进程间通信，不修改 Terracotta。

## 放置二进制

构建前把对应平台的官方二进制放到本目录：

- Windows：`DPL/Resources/Terracotta/terracotta.exe`
- Linux / macOS：`DPL/Resources/Terracotta/terracotta`

`DPL.csproj` 会在文件存在时把它作为 `EmbeddedResource` 编进程序集，首次运行自动解压。
如果没有内置，也可以把二进制直接放到运行目录的 `terracotta/` 文件夹，或手动放到：

```text
%AppData%\DPL\terracotta\terracotta.exe
```

## 下载

- Terracotta Releases：https://github.com/burningtnt/Terracotta/releases
- PCL 社区分支：https://github.com/PCL-Community/Terracotta-lib

## 许可

Terracotta 使用 AGPL-3.0。DPL 仅通过进程间通信与未经修改的二进制交互，
并在“联机”页面底部标注：

> 联机核心：Terracotta (AGPL-3.0)
>
> 本联机功能基于 Terracotta 项目 (AGPL-3.0)。DPL 仅通过进程间通信与未经修改的 Terracotta 二进制交互。

分发时请同时遵守 AGPL-3.0 对二进制分发的要求（提供对应源码获取方式）。
