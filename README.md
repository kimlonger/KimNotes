# 小羊便签 KimNotes

免费开源的 Windows 桌面便签。WinForms 版提供本地便签、截图标注、贴图和待办提醒。

Free, open-source Windows sticky notes with local storage, screenshot annotation, image pinning, reminders, OCR and translation.

[官网](https://note.kimlulu.com/) · [编译 WinForms](docs/development.md)

| 桌面便签 | 截图与标注 | 待办提醒 |
|:---:|:---:|:---:|
| <img src="docs/desktop-preview.png" width="230" alt="桌面便签"> | <img src="docs/screenshot-selection-v1.4.18.png" width="350" alt="截图工具栏"> | <img src="docs/todos-v1.4.18.png" width="230" alt="待办清单"> |

## 功能

- **便签**：文字和图片、独立主题、置顶、自动保存与桌面布局记忆。
- **截图与贴图**：框选、标注、OCR、贴图，支持将截图插入便签和回看最近贴图。
- **待办**：支持每天、工作日和每周循环提醒。
- **文字识别与翻译**：截图识别和选中文字翻译，使用自己配置的百度服务凭据。

## 开始使用

支持 Windows 10 / 11，需要 .NET Framework 4.8。按编译说明生成 WinForms 版，运行 `KimNotes.exe`。

- 截图：`Ctrl + F1`
- 唤回最近贴图：`Ctrl + F2`
- 上一张 / 下一张贴图：`Ctrl + ←` / `Ctrl + →`

快捷键可在设置中修改。关闭所有便签后，程序仍在系统托盘运行。

便签、待办和贴图历史保存在本机。只有主动使用 OCR 或翻译时，才会向百度服务发送所选截图或文字。[配置个人凭据](docs/development.md#ocr-和翻译)

## 开发与反馈

`winform` 是本仓库的默认分支，使用 C# 和 .NET Framework 4.8。[开发与数据维护](docs/development.md) · [Issues](https://github.com/kimlonger/KimNotes/issues)

[LINUX DO 社区](https://linux.do) · [Apache License 2.0](LICENSE)
