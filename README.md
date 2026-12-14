# AG Windows Cleaner · Windows 桌面清理与优化

**下载一个 exe，双击就能用；扫出来的东西先列给你看，你点头才删。**

它面向不想装全家桶、也不想为了清个缓存去读十篇教程的人。打开是一块总览（磁盘余量、内存、CPU、可清理空间），点「智能清理」出清单，逐条勾选后才执行；侧栏另有深度清理、应用商店清理、右键清理、隐形软件、应用卸载、启动项管理、磁盘分析、系统优化、文件粉碎、设置，每一页只做一件事，深色/浅色主题随时切。

## 下载

最新版在 [Releases](../../releases/latest)，资产只有一个 `AG-Windows-Cleaner-<版本号>.exe`（约 1.1 MB，单文件、免安装）。

- **完全本机运行，零网络访问**：不联网、不上传任何清单、不收集任何使用数据，所有扫描和判断都在你自己的电脑上完成
- **不在系统里给自己注册任何东西**：不写开机启动、不装系统服务、不建计划任务、不注册文件关联、不留卸载登记项。只有你主动点过的「系统优化」「启动项管理」才会改动已有的系统条目，而且改之前先备份
- **运行依赖**：Windows 10 / 11 自带的 .NET Framework 4.8，不装 .NET SDK、不用 Node/Electron
- **配置与日志只写本地文件**：默认放在 `%USERPROFILE%\.config\agcleaner`；想让配置跟着 exe 走，在 exe 同目录放一个空的 `portable.txt`；想指定别的目录，设环境变量 `AGCLEANER_HOME`
- 未做代码签名，首次运行可能弹 SmartScreen，点「更多信息 → 仍要运行」即可；介意可从源码自行编译（见第七节）
- 繁體中文 / 中文 / English / Deutsch / Français / Русский / Español 七种界面语言，顶栏一键切换，选择会记住（英文说明见 [README.en.md](README.en.md)）
- 使用说明、变更记录、版权署名与许可证已编译进 exe：设置页「关于」卡片里的「说明与许可」直接查看，无需另带文档
- 代码开源（GPL-3.0），源码即本仓库

---

## 界面

| 深色 · 深度清理 | 浅色 · 深度清理 |
| --- | --- |
| ![深色](docs/screenshots/01-clean-dark.png) | ![浅色](docs/screenshots/02-clean-light.png) |

| 启动项管理 · 五类筛选 | 进度条（列表上方） |
| --- | --- |
| ![启动项](docs/screenshots/03-startup-dark.png) | ![进度](docs/screenshots/06-progress-light.png) |

---

## 一、快速开始

**直接运行**：双击 `AG-Windows-Cleaner.exe`。系统级清理（Windows 缓存、事件日志、更新缓存、深度清理）需要管理员权限，非管理员时这些项会被跳过或标注。

**安装到本机**：

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

安装到 `%LOCALAPPDATA%\AG Windows Cleaner\`，并创建桌面与开始菜单快捷方式。卸载：

```powershell
powershell -ExecutionPolicy Bypass -File uninstall.ps1
```

**切换主题**：标题栏右上角「浅色 / 深色 / 系统」按钮，选择会记住。

**切换语言**：标题栏右侧的语言按钮显示当前语言代码（繁中 / 中文 / EN / DE / FR / RU / ES），点开是七种语言的列表（繁體中文、中文、English、Deutsch、Français、Русский、Español），选中立即生效；设置页「关于」卡片右侧有同样的入口。选择会记住。

语言覆盖度：中、英、德、法、俄、西六套均为全量（每套 650 条词条，与英文一键对齐，无回落缺口）。四套小语种为作者自译，欢迎 native speaker 提 PR 校对。

---

## 二、页面

| 页面 | 能力 |
| --- | --- |
| 概览 | 磁盘剩余、可清理空间、内存、CPU 实时卡，健康评分与诊断建议，Top 进程 |
| 深度清理 | 14 类规则扫描 → 分类筛选 → 逐项勾选审阅 → 确认后执行 → 进度条 → 完整明细报告 |
| 应用商店清理 | WindowsApps 里已卸载应用的包目录；进页自动检查，一项一行可勾选，删除需接管系统目录权限，全选与清理前各弹一次确认 |
| 右键清理 | 文件、文件夹、文件夹空白处、桌面、驱动器、回收站、快捷方式、发送到以及常见扩展名上的右键项；只列第三方程序加的项和目标已不存在的失效项，系统自带的一律不列；勾选删除前把注册表项导出成 .reg 备份 |
| 隐形软件 | 应用列表里找不到、却还挂在右键/开机启动/服务上的程序；列出目录、体积和它在哪些地方露面，只做定位，不自动清理 |

上面三页在检查时都会显示进度圆环和百分比，环下写明当前正在做哪一步，扫完才收起圆环。
| 残留清理 | 孤儿安装目录（含 D/E 盘与盘根目录）、残留注册表键、无效卸载项、失效快捷方式、失效启动项、浏览器插件与外壳扩展残留；删除可恢复 |
| 文件粉碎 | 删不掉的文件、目录拖进独立窗口，先覆写内容再删除，不进回收站；只读文件自动清属性，拒访问自动接管权限重试；仍删不掉时依次停占用它的厂商服务、让占用程序正常退出、改名后删、以删除权限打开后删；被驱动保护的登记重启后删除；盘符根、Windows 目录、用户主目录等根本身一律拒绝 |
| 应用卸载 | 注册表枚举已装程序、体积估算、调用官方卸载器、卸载后残留扫描；卸载命令拆成程序与参数直接启动（不经 `cmd` 拼字符串），卸载器退出后重新核对卸载登记项，确认程序真不在系统里才报完成，没卸掉就直说没卸掉 |
| 启动项管理 | 用户启动项 / 计划任务 / 自动插件 / 应用软件服务 / 系统关键服务 / 已禁用 六类筛选，可隐藏已禁用项；每条按「必须保留 / 建议保留 / 可以关」三档写明结论，「一键优化」只关“可以关”那一档，禁用前备份，可一键还原 |

应用卸载、右键清理、隐形软件、启动项管理、应用商店清理这五个列表，行首会显示程序自己的图标（像任务管理器的进程列表）。取图标依次看程序登记里写的路径、安装目录里的主程序、卸载命令里的可执行文件；MSI 装但没登记图标的，再问 Windows Installer 要安装包里记的那张（Node.js、Python Launcher、AMD 驱动就是这样补上的）。仍然取不到的按 Windows 的规则补默认图标：MSI 程序用安装程序图标（和「应用和功能」里看到的一致），计划任务用任务计划程序的时钟，服务项用服务管理器的齿轮，注册表项用注册表编辑器图标，其余用通用占位图——每一行都有图标，标题也都从同一列开始。
| 磁盘分析 | 逐层下钻、大文件排行、删除进回收站，边扫描边出结果 |
| 系统优化 | DNS / ARP / TRIM / 更新缓存 / 临时文件 / 回收站 六项，管理员项会标注 |
| 历史记录 | 操作时间线、导出 CSV、清空 |
| 设置 | 回收站开关、GPU/项目/安装包扫描开关、临时文件天数（全部/1/3/7/14/30）、白名单、项目目录、界面语言切换、关于 |

---

## 三、清理规则

| 分类 | 主要内容 | 默认 |
| --- | --- | --- |
| 临时文件 | 用户临时目录、本地临时目录（默认清空未被占用的文件，可在设置里改成只清 N 天前） | 勾选 |
| 浏览器缓存 | Chrome / Edge / Brave / Vivaldi / 360 / 夸克 / Firefox 各 Profile 的 Cache、Code Cache、GPU 缓存、ShaderCache、Service Worker 脚本缓存、Crashpad、BrowserMetrics；其余 Chromium 浏览器自动发现 | 勾选 |
| 应用缓存 | 聊天办公软件缓存、Electron 类应用自动发现、所有 UWP 应用的 LocalCache / TempState、WebView2 缓存 | 勾选 |
| 系统痕迹缓存 | 缩略图与图标数据库、资源管理器图标缓存、远程桌面缓存、主题缩略图 | 勾选 |
| 系统缓存与日志 | Windows\Temp、更新下载缓存、Windows\Logs（含 CBS / DISM / WindowsUpdate）、事件日志、字体缓存、Installer/INF 日志、LogFiles、Minidump、Prefetch、WER、Panther、交付优化缓存与日志、诊断数据、更新协调日志、更新重启缓存、更新数据库日志、DriverStore\Temp、Defender 扫描历史、Intel 驱动安装缓存、零售演示、WDI 启动性能日志、OneDrive 日志、LocalService 临时目录、其他账号 Temp | 勾选（需管理员） |
| 系统深度清理 | Windows.old、`$WINDOWS.~BT` / `$WINDOWS.~WS`、WinSxS\Temp、搜索索引、Package Cache、MSI `$PatchCache$` | 不勾选 |
| 日志与错误报告 | 崩溃转储、系统级与用户级错误报告、MEMORY.DMP、Office 文件缓存、IE / INetCache、Adobe Reader 缓存、WPS 缓存、若干应用日志 | 勾选 |
| 大体积日志与转储 | 单文件大于 48 MB 且 3 天未更新的 .log / .etl / .dmp / .mdmp / .cab / .evtx / .wer，逐条显示最后写入时间与大小 | 不勾选 |
| 使用痕迹 | 最近使用的文档、通知中心历史 | 不勾选 |
| GPU 着色器缓存 | NVIDIA / AMD / Intel / DirectX 缓存 | 不勾选（设置开关） |
| 旧安装包 | 下载目录 14 天前、大于 5 MB 的 msi/exe/msix/appx | 勾选（设置开关） |
| 项目构建产物 | node_modules、target、dist、build、.next、venv 等 | 不勾选（设置开关） |
| 回收站 | 回收站内容 | 不勾选 |

---

## 四、残留清理的判定口径

| 类型 | 判定 | 处置 |
| --- | --- | --- |
| 孤儿安装目录 | 扫描所有固定磁盘的 Program Files / Program Files (x86) / Programs / 盘根目录与系统盘 AppData、ProgramData；目录无任何已安装程序引用，且满足其一：90 天无文件写入（高置信），或带真实卸载程序 uninst.exe 等（可能是刚卸载，需你确认）；体积大于 20 MB。厂商父目录被引用时往里看一层，只挑没被引用的子目录 | 移入回收站 |
| 残留注册表键 | HKLM / HKCU 的 SOFTWARE 下两层键，键值里出现已不存在目录的路径 | 直接删除，不留备份 |
| 无效卸载项 | 卸载命令指向的 exe 已不存在，InstallLocation 与 DisplayIcon 也都失效（msiexec 项自动跳过） | 直接删除，不留备份 |
| 软件空壳目录 | Program Files / ProgramData / AppData 下已卸载软件留下的目录；另含 `Program Files\Common Files\厂商` 这一层（按根目录只取一层时扫不到）；以及用户主目录 `C:\Users\<用户>` 这一层（WPS Cloud Files、WPSDrive、`.gemini`、`.dsh` 这类卸载后留在原地的目录）。彻底空的默认勾选；只剩配置或仍带程序文件的，要求该厂商在常规位置一个目录都不剩、且没有任何位置引用它，才标“需确认” | 空目录直接删除；其余移入回收站 |
| 盘根遗留目录 | 磁盘根目录下的一级目录（如 `C:\360Rec`）：没有卸载程序、不属于系统/用户常用目录、没有任何已装程序或进程引用，且 90 天未写入、不小于 10 MB（空目录直接列）。`C:\tmp`、`C:\d` 这类短名字与 `$` 开头的系统区不动 | 移入回收站 |
| 厂商子目录残留 | `ProgramData` / `AppData` 里厂商目录的下一层：父目录没有任何已装程序引用、子目录里只剩数据或缓存（无 exe/dll）且不小于 8 MB | 移入回收站 |
| 用户主目录残留 | 只认点开头的软件目录与名字带大写的产品目录；`Documents/Desktop/Downloads` 等系统文件夹、`.ssh`/`.gnupg`/`.kube`/`.git` 等凭据与版本库目录、`.config`/`.local`/`.cache` 等多工具共用目录一律跳过；目录名对得上已装程序（含前缀同源）或正在运行的进程、`.npm`/`.gradle`/`.vscode` 对应工具还在装的，也跳过。全部默认不勾选 | 移入回收站 |
| 厂商残留键 | `SOFTWARE\<厂商>` 整根子树里一个值都没有，磁盘上还留着该厂商目录，应用列表里也查不到 | 直接删除，不留备份 |
| 浏览器插件与外壳扩展残留 | 浏览器插件（BHO）、图标覆盖、App Paths、调试劫持（IFEO）、共享 DLL 计数、失效服务六类，登记项指向的文件已不存在才列；查不到指向文件的登记项一律不动 | 直接删除，不留备份 |
| 应用商店残留 | WindowsApps 里当前账户已卸载的包目录。判据：当前账户没装、不在更新或修复状态、也没登记在本机其他真实账户下。应用运行时框架一律排除；商店、解码扩展、Xbox 组件归到清单末尾并注明是系统组件 | 独立「应用商店清理」页，默认不勾；删除时先对选中的目录接管所有权并授予管理员写权限，删完复核目录是否消失，不可恢复 |
| 失效快捷方式 | 桌面与开始菜单的 .lnk 目标路径不存在 | 移入回收站 |
| 失效启动项 | Run 键指向的 exe 不存在 | 备份后禁用 |

`Common Files\microsoft shared` 属 Windows 自带（触摸键盘、手写、VSTO），固定列白名单，不会被当成残留。

浏览器 Cookie 与应用商店旧版本两类的删除代价比普通缓存大：Cookie 在清单里用警示红标出，页头右上角常驻提示，点「全选」会先弹确认框说明后果，框里有第三个选项「不清理 Cookie」，等于全选但跳过 Cookie；应用商店则整页独立，全选与清理前各确认一次。

判定是启发式的，所以默认全部不勾选，由你逐条确认。

---

## 五、安全设计

1. **受保护根目录**：`C:\Windows`、`C:\Program Files`、`C:\Program Files (x86)`、Defender 目录一律不删，只放行明确列举的子路径。`System32` 与 `WinSxS` 本体始终拒绝。
2. **敏感片段拦截**：`.ssh`、`.gnupg`、`.aws`、`.kube`、`.docker`、浏览器 Cookies / Login Data / Local Storage / IndexedDB、AI 会话记录等，清理时自动跳过。
3. **白名单**：默认保护 VS Code 扩展、NuGet/Cargo 缓存、JetBrains 等，设置页可增删。
4. **先审阅后删除**：扫描只出清单，不自动执行。
5. **可恢复**：用户级项目默认进回收站；注册表项删除前 `reg export` 备份到 `.config\agcleaner\backup`；启动项禁用前备份，可还原。
6. **占用文件**：被服务占用的文件登记为重启后删除（`MoveFileEx`），并如实计入释放量。
7. **审计**：每次操作写入 `operations.log`，历史记录页可导出 CSV。

---

## 六、命令行

```
AG-Windows-Cleaner.exe                              正常启动
AG-Windows-Cleaner.exe --shot a.png 1 45000 [light|dark|system] [zh|en]    离屏渲染截图（自检用）
AG-Windows-Cleaner.exe --scan scan.txt              输出分类扫描结果
AG-Windows-Cleaner.exe --orphans orphans.txt        输出残留扫描结果
AG-Windows-Cleaner.exe --shred s.txt <path...>      粉碎指定文件或目录（输出文件数、目录数、字节数、失败项）
AG-Windows-Cleaner.exe --selftest s.txt             安全护栏与删除链路自检
AG-Windows-Cleaner.exe --dlgshot d.png              离屏渲染“清理完成”报告框
AG-Windows-Cleaner.exe --guard <path...>            输出路径判定（可删/受保护/白名单/敏感/可信/存在）
AG-Windows-Cleaner.exe --startup s.txt              导出启动项清单与逐字符编码（排查显示问题）
```

---

## 七、构建

本机不需要 .NET SDK，用系统自带的 csc.exe 即可（源码规避了 C# 6+ 语法）：

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1 -Icon
```

产物为 `dist\AG-Windows-Cleaner.exe`；图标由 `src\makeicon.ps1` 从 `assets\raw.png` 生成 `assets\app.ico`。

源码结构：

```
src/
  Theme.cs        深色/浅色两套配色与绘制工具
  Controls.cs     自绘控件库与 ThemeSync（切换配色时同步刷新控件底色）
  MainForm.cs     窗口骨架、侧栏、页面路由、主题切换
  ShredForm.cs    文件粉碎窗口
  Dlg.cs          模态对话框
  Program.cs      入口、命令行与自检
  Core/           安全护栏、清理引擎、残留检测、注册表残留扫描、文件粉碎、应用枚举、启动项、磁盘分析、系统优化
  Pages/          10 个页面
```

---

## 八、已知限制

- 事件日志、字体缓存、搜索索引被系统服务占用，部分需要重启才真正释放
- 未纳入：休眠文件 `hiberfil.sys`、系统还原点、DISM 组件存储清理（都需要改动系统设置或执行系统命令，不在图形界面里静默执行）
- 启动项里的系统服务只读展示，不做启停（改服务启动类型属于系统级变更，界面不代劳）
- 计划任务的启用/禁用通过 `schtasks` 完成，与系统自带任务计划程序一致
- 未做代码签名，首次运行可能触发 SmartScreen
- 界面按 96 DPI 设计，200% 缩放下偏小

---

## 九、许可与来源

GPL-3.0，见 `LICENSE` 与 `NOTICE.md`。项目为独立命名、独立图标，与上游项目不存在隶属、赞助或背书关系。
