<div align="center">
  <a href="https://note.kimlulu.com/">
    <img src="docs/wpf/logo.png" width="104" height="104" alt="小羊便签 Logo" />
  </a>

  <h1>小羊便签 · KimNotes</h1>

  <p>
    <strong>轻量原生的 Windows 桌面便签</strong><br />
    仅 ~1.5 MB · 集便签、截图贴图、OCR、待办提醒、工作总结与加密互传于一体
  </p>

  <p>
    <a href="https://github.com/kimlonger/KimNotes/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/kimlonger/KimNotes?style=flat-square&color=2F6FEB&label=release" /></a>
    <a href="https://github.com/kimlonger/KimNotes/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/kimlonger/KimNotes/total?style=flat-square&color=0E8A8A&label=downloads" /></a>
    <a href="LICENSE"><img alt="License PolyForm Noncommercial 1.0.0" src="https://img.shields.io/badge/license-PolyForm--Noncommercial--1.0.0-E05D44?style=flat-square" /></a>
    <a href="https://github.com/kimlonger/KimNotes/releases/latest"><img alt="Windows 10 / 11" src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?style=flat-square" /></a>
    <a href="https://github.com/kimlonger/KimNotes/tree/wpf"><img alt=".NET 4.8 WPF & WinForms" src="https://img.shields.io/badge/.NET%204.8-WPF%20%26%20WinForms-512BD4?style=flat-square" /></a>
  </p>

  <p>
    <a href="https://github.com/kimlonger/KimNotes/releases/latest"><strong>立即下载</strong></a> ·
    <a href="https://note.kimlulu.com/">官方网站</a> ·
    <a href="https://note.kimlulu.com/guide/">图文使用说明书</a> ·
    <a href="https://github.com/kimlonger/KimNotes/issues">反馈建议</a>
  </p>
</div>

<br />

## 简介

**小羊便签（KimNotes）** 是用 C# 原生编写的 Windows 桌面便签（公开源码、个人非商用免费），提供 **WPF** 与 **WinForms** 两个版本。

不需要同时挂四五个常驻托盘工具——打开即可记录灵感、框选截屏贴图、安排待办提醒、汇总工作日报或在局域网加密传文件。默认离线优先、无广告、无会员收费墙，所有便签、待办与图片清晰存放在本机目录，随时可备份迁移。

<div align="center">

| 暗夜主题便签 | 半透明 & 小羊鼠标穿透 | 动态卷起 & 便签内搜索 |
| :---: | :---: | :---: |
| <img src="docs/wpf/desktop-note.png" width="250" alt="暗夜主题桌面便签" /> | <img src="docs/wpf/opacity-sheep.png" width="250" alt="半透明便签与小羊鼠标穿透按钮" /> | <img src="docs/wpf/fold-search.png" width="250" alt="双击标题栏动态卷起与便签内搜索" /> |

| 独立待办清单 | 新增待办与提醒 | 8 位取件码加密互传 |
| :---: | :---: | :---: |
| <img src="docs/wpf/todo-reminder.png" width="250" alt="独立待办清单" /> | <img src="docs/wpf/todo-create.png" width="250" alt="新增待办弹窗" /> | <img src="docs/wpf/file-transfer.png" width="250" alt="局域网与跨网加密文件互传" /> |

| 设置中心（浅色 / 深色自动适配） | 工作总结（按日 / 周 / 月汇总） |
| :---: | :---: |
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/wpf/settings-todo-dark.png" /><source media="(prefers-color-scheme: light)" srcset="docs/wpf/settings-todo.png" /><img src="docs/wpf/settings-todo.png" width="400" alt="设置中心与待办默认提醒配置" /></picture> | <img src="docs/wpf/work-summary.png" width="400" alt="工作总结窗口" /> |

</div>

## 功能亮点

- **原生轻量** — C# / .NET Framework 4.8 原生构建，安装包仅 1~1.5 MB；空闲自动释放图形资源，关闭窗口主动回收内存。
- **独立换肤与排版** — 内置 10 套主题皮肤，每张便签独立配色、置顶、调背景透明度并记忆尺寸；支持富文本重点标注、列表、插图滚轮缩放与划词翻译。
- **防打扰桌面交互** — 双击标题栏动态卷起成细条、贴边自动收起并展示正文前四字；调透明后顶部浮现小羊开关，一键开启/关闭鼠标穿透，配合便签内搜索（<kbd>Ctrl</kbd>+<kbd>F</kbd>）与全局显隐（<kbd>Ctrl</kbd>+<kbd>3</kbd>）更顺手。
- **截图、取色与贴图** — 框选截屏内置放大镜像素级取色及矩形/箭头/画笔/文字/马赛克标注；贴图支持高清平滑滚轮缩放、透明度调节、小羊鼠标穿透与历史唤回翻页。
- **文字识别（OCR）** — WPF 版内置在线 OCR 与图片/划词翻译；WinForms 版调用 Windows 已安装语言包纯离线识字。
- **独立待办与提醒** — 便签选中文字一键转待办，支持普通/重要/紧急优先级、重复规则、弹窗/铃声提醒，以及在设置页预设新建默认提醒与优先级。
- **工作总结** — 按日 / 周 / 月或自定义区间自动汇总便签图文与待办记录，支持区间素材编辑与自定义模板（WPF 版）。
- **加密文件互传** — 便签底栏一键打开，8 位取件码加密传输多文件与文件夹，支持局域网与 IPv6 直连提速、后台收发（WPF 版）。
- **数据安全与隐私** — 停笔约 2 秒原子落盘自动保存并保留 `.bak` 备份；支持自定义目录、便签历史恢复与无痕模式，WPF 版另提供可选多端账号云同步。

## 下载与版本选择

本仓库同时提供 **WPF** 与 **WinForms** 两个版本，均支持 **Windows 10 / 11**（系统默认自带 .NET Framework 4.8）。两套版本的安装目录与数据目录完全独立，可按需选择或共存。

| 版本 | 特点 | 安装版 | 免安装绿色版 | 源码分支 |
| :--- | :--- | :--- | :--- | :--- |
| **WPF 版** (`v1.4.28`) | 完整功能：透明穿透、工作总结、文件互传、在线 OCR/翻译、可选云同步 | [Setup.exe (1.46 MB)](https://github.com/kimlonger/KimNotes/releases/download/v1.4.28/KimNotes-v1.4.28-Setup.exe) | [ZIP (1.59 MB)](https://github.com/kimlonger/KimNotes/releases/download/v1.4.28/KimNotes-v1.4.28.zip) | [`wpf`](https://github.com/kimlonger/KimNotes/tree/wpf) |
| **WinForms 版** (`v1.4.28`) | 纯离线单机：零网络请求、Windows 本机语言包识字、轻量极简 | [Setup.exe (1.04 MB)](https://github.com/kimlonger/KimNotes/releases/download/v1.4.28/KimNotes-v1.4.28-WinForms-Setup.exe) | [ZIP (1.02 MB)](https://github.com/kimlonger/KimNotes/releases/download/v1.4.28/KimNotes-v1.4.28-WinForms.zip) | [`winform`](https://github.com/kimlonger/KimNotes/tree/winform) |

> [!TIP]
> - 全部发行包与 `.sha256` 校验文件均可在 [Releases](https://github.com/kimlonger/KimNotes/releases/latest) 页面核对下载。
> - 安装程序暂未购买商业代码签名，若 Windows SmartScreen 弹出提示，点击「**更多信息 → 仍要运行**」即可。
> - 极少数精简系统若双击绿色版无反应，可运行同目录的「`双击exe无法启动 请尝试双击此脚本检测.cmd`」快速排查环境。

<details>
<summary><strong>⌨️ 默认快捷键一览（WPF 版，均可在设置中自定义，升级不覆盖旧配置）</strong></summary>

<br />

| 操作 | 默认快捷键 |
| :--- | :--- |
| 快速截屏 | <kbd>Ctrl</kbd> + <kbd>1</kbd> |
| 切换鼠标穿透 | <kbd>Ctrl</kbd> + <kbd>2</kbd> |
| 一键显隐便签 | <kbd>Ctrl</kbd> + <kbd>3</kbd> |
| 打开最近便签 | <kbd>Ctrl</kbd> + <kbd>N</kbd> |
| 便签内搜索 | <kbd>Ctrl</kbd> + <kbd>F</kbd> |
| 唤回贴图 | <kbd>Ctrl</kbd> + <kbd>↑</kbd> |
| 上一张 / 下一张贴图 | <kbd>Ctrl</kbd> + <kbd>←</kbd> / <kbd>Ctrl</kbd> + <kbd>→</kbd> |

</details>

<details>
<summary><strong>🛠️ 从源码构建（WPF / WinForms）</strong></summary>

<br />

准备 Visual Studio 2019 / 2022、.NET Framework 4.8 目标包及 NuGet CLI，在仓库根目录打开开发者命令提示符：

**WPF 版（`wpf` 分支）**

```powershell
git checkout wpf
nuget restore packages.config -PackagesDirectory packages
msbuild KimNotes.sln /p:Configuration=Release
```

**WinForms 单机版（`winform` 分支）**

```powershell
git checkout winform
nuget restore packages.config -PackagesDirectory packages
msbuild KimNotes.csproj /p:Configuration=Release
```

更多本地配置（`desktop-endpoints.local.json`、`baidu-credentials.local.json`）、回归测试套件与数据维护说明详见 [开发与数据维护](docs/development.md)。

</details>

<details>
<summary><strong>📁 默认数据目录与备份</strong></summary>

<br />

- **WPF 版**：默认位于 `%AppData%\KimNotes\`，可在「设置 → 保存位置」分别自定义便签、待办与贴图目录。
- **WinForms 版**：默认位于 `%AppData%\KimNotes-WinForms\`，与 WPF 版数据互相独立。
- 正文与配置写入均采用同目录原子替换并保留 `.bak` 备份；手动迁移前请同时保留 `.rtf` 与同名 `.rtf.meta.json`。

</details>

## 交流与许可

- 📖 使用文档：[小羊便签图文使用说明书](https://note.kimlulu.com/guide/)
- 🐛 问题与建议：[GitHub Issues](https://github.com/kimlonger/KimNotes/issues) · [LINUX DO 社区](https://linux.do)
- 📄 许可协议：本项目采用 [PolyForm Noncommercial License 1.0.0](LICENSE)（个人学习与非商业用途免费使用；**严禁任何商业项目与商业用途**，如需商业授权请联系作者）。欢迎 Star、Fork 与反馈建议。
