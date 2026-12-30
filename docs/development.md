# 开发与数据维护

## 编译运行

当前 Windows 客户端使用 C#、WPF 和 .NET Framework 4.8。NuGet 依赖包括 Newtonsoft.Json 和 LiteNetLib。迁移过程及兼容验证见 [WPF 迁移方案](wpf-migration.md)。

1. 在 Visual Studio 2019 或 2022 安装 .NET Framework 4.8 目标包。在仓库根目录执行 `nuget restore packages.config -PackagesDirectory packages`，再通过 `KimNotes.sln` 构建 WPF 客户端。
2. 需要在构建中启用 OCR / 翻译时，在项目根目录自行创建 `baidu-credentials.local.json`。

   ```json
   {
     "TRANSLATE_APP_ID": "你的翻译 App ID",
     "TRANSLATE_SECRET": "你的翻译密钥",
     "OCR_API_KEY": "你的 OCR API Key",
     "OCR_SECRET": "你的 OCR Secret Key"
   }
   ```

   此文件已被 Git 忽略。WPF 构建时将它写入 EXE，使用户安装后可以直接使用百度 OCR 和翻译。构建前可用 `KimNotesBaiduCredentialsFile` 指定配置路径。

3. 在 Visual Studio 中打开 `desktop/KimNotes.Windows/KimNotes.Windows.csproj`，或在开发者命令提示符中执行以下命令。

   ```powershell
   msbuild desktop\KimNotes.Windows\KimNotes.Windows.csproj /p:Configuration=Release
   ```

### 桌面端服务地址

需要账号同步、官网入口、更新检查或跨网互传时，把 `desktop-endpoints.example.json` 复制为项目根目录的 `desktop-endpoints.local.json`，再填写实际地址：

- `websiteRoot` 是官网的 HTTPS 根地址，用于官网、注册、资料、更新和取件链接。
- `apiBase` 是桌面便签 API 的完整 HTTPS 基址，包含路径前缀。
- `rendezvousEndpoint` 可指定 UDP 配对服务器的 `主机:端口`。省略时使用官网主机和端口 `43763`。

本地配置已加入 Git 忽略规则。构建时会把地址嵌入 EXE。地址变更后需要重新编译。无此文件的构建可离线新建、编辑和保存便签；账号同步、更新等服务功能需要配置地址。为联网分发包构建时可要求配置文件存在：

```powershell
msbuild desktop\KimNotes.Windows\KimNotes.Windows.csproj /p:Configuration=Release /p:RequireDesktopEndpoints=true
```

### 官网与更新

桌面构建在本仓完成。发布时向独立维护的官网交付安装 ZIP、版本号、字节数及 SHA-256。联网功能使用已配置的官网与共享 API 地址。

Windows 安装版默认安装到 `%LOCALAPPDATA%\Programs\KimNotes`，用户可在安装向导中选择其他目录。安装程序会在桌面和开始菜单添加快捷方式。发现新版后，客户端从官网 `downloads/release.json` 读取 ZIP 的文件名、字节数和 SHA-256，校验后保存并关闭当前便签，再在原安装目录应用升级。发布时先让官网下载包和校验清单可用，再更新 `update.json` 中的版本。安装工具使用 `tools/KimNotes-Setup.nsi`，便签数据沿用当前用户的原有目录。

覆盖安装时，安装程序会先请目标目录里的便签保存并退出。正在编辑的内容无法保存或程序未能及时退出时，安装向导会请用户从托盘退出后重试。便签启动约 15 秒后首次检查更新，此后运行期间每小时检查一次。发现新版时，弹窗显示 `update.json` 的 `summary`，最多三条。

## 数据存放与备份

默认数据目录为 `%AppData%\KimNotes\`。便签、待办和贴图的目录可在「设置 → 保存位置」中分别修改，截屏也保存在贴图目录。

| 文件 / 目录 | 用途 |
|---|---|
| `config.txt` | 截图热键、默认应用主题、存储路径、开机启动、无痕模式和提醒方式 |
| `notes\` | 默认便签正文目录，RTF 格式 |
| `notes\*.rtf.meta.json` | 每张便签的主题配色，备份 / 迁移时需与正文一起保留 |
| `open-notes.json` | 上次打开的已保存便签列表 |
| `screenshot-history\` | 可唤回的最近截图缓存，独立于用户导出的图片 |
| `images\` | 默认截图保存目录 |
| `index.json` | 便签全文搜索索引 |
| `todos/todos.json` | WPF 默认待办清单。提醒记录、待办详情及各自的备份与清单同目录。已有 `todosPath` 的用户继续使用配置中的目录 |
| `todos/reminders-fired.json` | 默认待办目录中的提醒去重记录 |

正文、配置与 JSON 使用同目录临时文件原子替换，覆盖时保留上一份 `.bak`。数据损坏时可从有效备份恢复。更换便签目录并选择迁移时，应用复制原目录的全部便签及其配色、备份和恢复副本。目标目录里内容不同的同名便签由原目录版本覆盖，原文件保留。

旧版升级时，已有待办路径配置的用户继续使用原位置。未配置的用户首次启动时，应用先把待办、详情、提醒记录和备份复制到 `todos\`，校验通过后才切换目录。目标中已有冲突的待办数据时，继续使用原位置，下次启动重试。

登录后，当前便签目录中的便签可同步到当前账号，待办按账号归属同步。切换账号时，客户端会提示沿用当前目录可能将便签和附图同步到新账号，并显示便签、待办和贴图的保存位置。选择空的总目录后，默认使用其中的 `notes`、`todos` 和 `images`，确认前可单独改用其他空目录。原目录文件及待同步记录保留。便签内附图随便签同步，独立贴图与截屏保存在本机。各账号的云端记录独立保存。恢复备份时，请一并恢复便签目录和 `%AppData%\KimNotes\cloud\`。

无痕模式之外，清空已经保存的便签会正常保存空内容。请在手动迁移或清理数据前备份整个数据目录与自定义便签目录。

### 版本统计

客户端首次上报时在 `%LOCALAPPDATA%\KimNotes\client-activity.id` 保存一个随机标识，安装版和免安装版共用。已登录时随账号校验上报，未登录时随公告请求上报。统计字段仅包含随机标识、运行中的文件版本和安装方式。服务端计算标识摘要，登录时通过会话关联账号。不会为统计单独发起网络请求。

无痕模式下跳过统计。如需单独关闭，退出应用后在 `%APPDATA%\KimNotes\config.txt` 中设置 `clientActivityEnabled=False`，再启动应用。测试时标识保存到 `KIMNOTES_DATA_DIR` 指定的隔离目录。

### 自动保存

停笔约 2 秒后自动保存。持续输入时，首次未保存的修改满约 15 秒也会触发保存。输入法组词和拖动窗口期间暂缓，写入失败约 5 秒后重试。配置缺失或损坏时，可从带有效保存位置的 `config.txt.bak` 恢复。目录或账号暂不可用时保留窗口记录，恢复访问后可重新打开原便签。

## 回归验证

```powershell
powershell -ExecutionPolicy Bypass -File tests\run.ps1
```

默认脚本构建 WPF Release，并用独立的 Windows PowerShell 进程和临时目录运行各组测试。覆盖账号切换、同步与历史、保存与恢复、列表、截图、贴图、快捷键、待办、互传和升级等场景。已有构建产物时，传入 `-Executable` 可跳过编译。以下命令仅验证同步和历史。

```powershell
.\tests\run.ps1 -Executable .\desktop\KimNotes.Windows\bin\Release\KimNotes.WpfPreview.exe -Suite wpf-account-switch,wpf-history
```

跨版本待办迁移和安装目录变更需要旧版程序或 NSIS，分别使用 `tests/wpf-todo-directory-upgrade.ps1` 和 `tests/wpf-installer-relocation.ps1`。需要对照旧 WinForms 实现时，在含提交 `4eb3f2a` 的仓库中执行以下命令，将当时的源码和配套回归脚本导出到临时目录。该目录与当前工作区独立。

```powershell
$legacy = .\tests\export-winforms.ps1
nuget restore "$legacy\packages.config" -PackagesDirectory "$legacy\packages"
& "$legacy\tests\run.ps1"
```

几何与渲染模拟不替代真实多屏混合 DPI、输入法、长期挂机及在线接口验证。

### Windows 发包检查

使用默认数据目录且已开启「开机启动」时，手动成功打开新包的 `KimNotes.exe` 会将开机启动项设为新包的完整路径，并带上 `--startup`。同版本的新包从不同目录手动打开时，会先请运行中的便签保存并退出，再接管；重复打开同一路径会唤醒当前窗口。首次登记时建立启动项，原 WinForms 启动项在新版登记后移除。

正式包和内测包发出前，使用 Windows PowerShell 对本次要分发的 EXE 运行启动回归。

```powershell
powershell.exe -NoProfile -STA -File tests\wpf-startup-handoff.ps1 -Executable '<本次发包的 KimNotes.exe 路径>'
```

用 Windows 测试账号在两个不同目录解压旧包和新包。开启开机启动，在新包实际接管后核对 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下 `KimNotes.WpfPreview` 的路径，再重新登录 Windows 核对进程来自新目录。也要复测「开机启动」关闭的场景。GitHub Actions 每次推送运行同一脚本进行验证。

升级时，支持交接的旧版会先写盘并正常退出。旧版拒绝退出、超时或无法确认保存时，保留旧进程和原开机启动项，先在旧版保存并从托盘退出，再打开新版。

### 安装版更换目录

安装器默认沿用原安装目录。选择新目录后，安装器会记录原安装位置，已有的开机启动项也会跟到新位置。完成页默认勾选「打开小羊便签」。如果取消勾选，清理会等到第一次从新目录成功启动后执行。

清理前会核对原程序与卸载器的身份和修改时间。旧目录里的配套文件只有与新包内容相同时才会删除。占用中的文件留到下次成功启动时重试。程序不会递归删除旧目录，也不会扫描免安装版。

用包含完整发包文件的目录和 NSIS 编译器运行隔离测试。可选的 `-PreviousPayload` 用于传入上一版解压目录。

```powershell
powershell.exe -NoProfile -STA -File tests\wpf-installer-relocation.ps1 -Payload '<本次发包目录>' -MakeNsis '<makensis.exe 路径>' -PreviousPayload '<上一版目录>'
```

## 使用说明

- 关闭所有窗口后仍会常驻托盘。托盘右键可新建便签、打开便签列表 / 待办清单 / 设置，或退出程序；左键唤回已打开的便签，没有已打开便签时新建。
- Windows 11 可能将新托盘图标放入任务栏 `^` 溢出区，可自行拖至可见区域。
