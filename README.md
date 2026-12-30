# 小羊便签 KimNotes

免费的 Windows 单机便签。打开就能写，无需账号，断网也能截图、标注、贴图、安排提醒和搜索便签。

Offline, source-available sticky notes for Windows (free for noncommercial use). Write rich text, pin and annotate screenshots, set reminders, and recognize text with an installed Windows OCR language pack.

[官网](https://note.kimlulu.com/) · [编译 WinForms](docs/development.md)

| 桌面便签 | 截图与标注 | 待办提醒 |
|:---:|:---:|:---:|
| <img src="docs/offline/note.png" width="230" alt="桌面便签"> | <img src="docs/offline/capture.png" width="350" alt="截图工具栏"> | <img src="docs/offline/todo.png" width="230" alt="待办清单"> |

[夜蓝主题](docs/offline/note-night.png) · [文字样式面板](docs/offline/format.png)

## 功能

- **写便签**　同一张便签可以混排不同字号、颜色、粗体和删除线。右键打开「文字样式」，调整选中文字，或切换圆点、数字、中文编号、括号编号和清单。再次标注同一段可以恢复原来的颜色和粗细。
- **选颜色**　提供 10 套主题。在便签右上角的「…」中，可单独调整主题和整张便签的透明度。五种预设色在深色主题下会提亮。自选色保留指定色值，预览后取消会还原。设置里的正文字号和正文颜色用于新建便签。
- **截图与贴图**　框选时用放大镜对准像素，支持矩形、渐粗箭头、画笔、文字和马赛克。取色时跟随鼠标显示局部放大图和十六进制色值，单击锁定后可复制。贴图可滚轮缩放、保存、插入便签或从历史找回。
- **待办与提醒**　查看全部或今日待办，搜索内容，处理逾期事项。支持每天、工作日和每周提醒，同一时间到期的事项分开提醒。
- **本机识字**　使用 Windows 已安装的文字识别语言包。识别结果写入新便签并复制到剪贴板。没有可用语言包时会给出提示。

## 开始使用

支持 Windows 10 / 11，需要 .NET Framework 4.8。按[编译说明](docs/development.md)生成 WinForms 版，运行 `KimNotes.exe`。关闭所有便签后，程序仍在系统托盘运行。

| 操作 | 默认快捷键 |
| --- | --- |
| 截图 | `Ctrl + F1` |
| 唤回最近贴图 | `Ctrl + F2` |
| 上一张 / 下一张贴图 | `Ctrl + ←` / `Ctrl + →` |
| 加粗 / 一键标注 | `Ctrl + B` / `Ctrl + Shift + H` |
| 缩小 / 放大字号 | `Ctrl + [` / `Ctrl + ]` |
| 编号 / 默认列表 | `Ctrl + Shift + 7` / `Ctrl + Shift + 8` |

在设置里可以更改全局热键。在「便签样式」里可选择换行时是否沿用格式与列表，也可以选择让新便签沿用上次手动调整的大小。

## 离线与数据

单机程序不调用在线识别、翻译、账号、同步或更新服务。便签、待办、设置和贴图历史默认保存在本机。无痕模式下的贴图历史只保留在内存中。手动导出的文件和复制到系统剪贴板的内容由你管理。

## 开发与反馈

`winform` 是本仓库的 WinForms 单机分支（默认分支 `wpf` 为 WPF 源码），使用 C# 和 .NET Framework 4.8。[开发与数据维护](docs/development.md) · [Issues](https://github.com/kimlonger/KimNotes/issues)

[LINUX DO 社区](https://linux.do) · [PolyForm Noncommercial License 1.0.0](LICENSE)（仅限非商业用途免费使用，禁止用于商业项目）
