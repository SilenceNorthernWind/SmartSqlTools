<div align="center">
   <img alt="SmartSqlTools" src="Img/icon.png">
	<h1 align="center" style="color:#4da7fd"><b>SmartSqlTools</b></h1>
</div>
<div align="center">
<h4 align="center">数据库管理 · 网页采集 · Tools3000 本地助手</h4>
<span align="center" style="letter-spacing:1.8px" >元数据文档 · 数据采集 · 下载器 · 跨机远程控制</span>
</div>
<br>
<p align="center">
<img alt="visual studio 2019" src="https://img.shields.io/badge/visual studio-2019/2022-blue.svg?logo=Visual%20studio&logoColor=bc8af3">
<img alt="csharp" src="https://img.shields.io/badge/language-csharp-yellow.svg?logo=csharp">
<img alt="license" src="https://img.shields.io/badge/license-apache-red.svg?logo=apache&logoColor=red">
</p>
<p align="center">
<img alt="框架" src="https://img.shields.io/badge/框架-WPF-success.svg?logo=dotnet&logoColor=violet">
<img alt=".Net" src="https://img.shields.io/badge/版本-.Net 4.7.2-success.svg?logo=nuget&logoColor=24acf2">
<img alt="支持系统" src="https://img.shields.io/badge/系统支持-win10/11-success.svg?logo=windows&logoColor=24acf2">
</p>

![首页](Img/Banner_01.png)

### 🚩 项目介绍

SmartSqlTools 源自 **SmartSqlT** Git 开源项目（原 SmartSQL 的衍生版本），在保留原有数据库文档能力的基础上，持续扩展采集、下载、本地助手与跨机远程控制。解决方案、项目、程序集与命名空间均已统一为 `SmartSqlTools`。

原有的 `LICENSE`、`NOTICE` 与各源文件版权头保持不变。

支持 `SqlServer`、`MySQL`、`Oracle`、`PostgreSQL`、`SQLite` 等数据库的元数据浏览与文档导出，文档格式覆盖 `Word`、`Excel`、`PDF`、`Html`、`Xml`、`Json`、`MarkDown`、`CHM`。

在此基础上，本版本新增了以下能力：

- **网站数据采集**：基于 `DotnetSpider` 实现网页采集、清洗与去重，采集结果可标记收藏，并直接写入已连接的业务数据库。
- **开发工具箱**：内置 CSV 转换、ZIP 压缩解压等常用开发辅助工具。
- **下载器**：HTTP(S) 多线程分段、FTP 断点续传、`.torrent` 种子文件与磁力链接统一进入同一队列，支持剪贴板链接捕获与文件拖拽。
- **磁盘清理与空间分析**：移植 BitBroom 的 61 条分类清理规则、两阶段路径守卫、云占位文件保护、模拟清理/回收站/永久删除三种模式，并提供磁盘类型统计、大文件、重复文件与空间占用分析。
- **跨机远程控制**：SecureP2PTransport（PSK + TLS 1.2，SChannel 不可用时自动降级为 PSK-AES-256-CBC）、Magic+Version+Length+HMAC 帧、公钥指纹交换与 6 位验证码、加密通道内双向审批；配对一次后可信设备免审批直连，支持 Oink 式 KVM 键鼠直控、局域网 UDP 发现、文件夹/拖拽传输与断线保护。

### 💎 数据库支持
- ✅ SqlServer
- ✅ MySQL
- ✅ Oracle
- ✅ PostgreSQL
- ✅ SQLite
- ✅ 达梦
- - [x] DB2
- - [x] TIDB
- - [x] 瀚高
- - [x] kingbase

### 📖 主要功能

#### 文档的内容都包含什么？
- `表` 序号 | 列名 | 主键 | 自增 | 数据类型 | 长度 | 允许NULL值 | 默认值 | 备注说明
- `视图` 视图内容SQL脚本
- `存储过程` 存储过程内容SQL脚本

#### 支持导出哪些文档格式？
![CHM文档](Img/docImg/icon/chm.png) | ![Excel文档](Img/docImg/icon/excel.png) | ![Word文档](Img/docImg/icon/word.png) | ![PDF文档](Img/docImg/icon/pdf.png)
--|--|--|--
![Html文档](Img/docImg/icon/html.png) | ![Xml文档](Img/docImg/icon/xml.png) | ![Json](Img/docImg/icon/json.png) | ![MarkDown](Img/docImg/icon/markdown.png)

#### 更新表列的注释，有哪些方式？
- 通过 `文件`➡`导入备注`，选择文件导入进行更新批注(注释)：
    - 	[x] pdm 由`PowerDesigner`设计数据库时产生。
    - 	[x] xml 由`Visual Studio`设置 实体类库的项目属性，勾选`XML文档文件`后生成项目时产生。
    - 	[x] xml 由`SmartSQL`的 XML导出而产生。

#### 什么是分组管理
- 可以对数据库中的表、视图、存储过程进行自定义分组
- 可以对分组对象进行文档批量导出

#### 网站采集

右侧导航的 `网站` 页用于采集指定网站的列表数据。

- **站点配置**：每个站点独立保存入口地址、列表项 XPath、标题/作者/摘要/详情链接等字段的 XPath，支持新增、修改、删除，多个站点之间可随时切换。
- **采集与清洗**：基于 `DotnetSpider` 抓取页面，按 XPath 提取结构化字段，自动做空白归一化、相对链接转绝对链接。
- **去重**：以 `标题 + 链接` 的 MD5 指纹做判重，重复条目不会重复入库，界面会显示本次去重数量。
- **收藏**：采集结果可标记收藏，配合 `只看收藏` 过滤快速定位关注条目。
- **写入业务库**：选择已建立连接的数据库连接与目标库，将采集到的结构化记录以表的形式写入（保留原有数据，重复执行按指纹跳过）。

#### 开发工具箱

工具箱内按分类提供常用开发辅助能力，与数据库功能相互独立。本次新增：

- **CSV 转换**：CSV 与表格互转。支持自定义分隔符（逗号 / 分号 / 制表符 / 竖线）、首行是否作为表头，可导入本地 CSV 文件（自动识别 UTF-8 / GBK 编码），编辑后一键转为表格预览，或把表格内容导出为 CSV。
- **ZIP 压缩解压**：选择文件或整个文件夹压缩为 zip，选择 zip 解压到指定目录，并可查看压缩包内的条目列表、原始大小与压缩后大小。
- **GitHub 发布下载**：通过 GitHub REST API 读取仓库 Release 列表与资产清单，展示资产名称、大小、类型和 `browser_download_url`；下载采用分片并发、断点续传与实时进度回调；支持填写 Token 访问私有仓库，并内置常用镜像线路测速，自动选用最快线路。
- **Tools3000 本地助手**：入口在左侧导航“网站”下方，提供剪贴板历史、文件索引、截图索引、输入监听、下载、远程控制、扩展与设置八个页签。
  - 模块开关、全局热键、索引目录与本地库路径统一放在 `Tools3000Config.json`（带 `SchemaVersion` 版本号、原子写入与 `.bak` 备份），旧版 `Tools3000Config.xml` 在首次启动时自动迁移；目录不可写时回落到 `%APPDATA%\SmartSQL`。配置迁移链参考 PowerToys SettingsUtils。
  - 剪贴板历史与文件/截图索引复用现有 `SQLiteHelper` 数据访问层写入本地库，业务库仍然只读元数据。
  - 剪贴板通过 `AddClipboardFormatListener + WM_CLIPBOARDUPDATE` 捕获文本、文件列表与图片，做 SHA-256 去重并按上限自动清理非收藏记录。
  - 文件索引优先使用 `FSCTL_ENUM_USN_DATA` 读取 MFT（盘符根目录且需要管理员权限），不可用时自动回落到目录扫描；索引结果支持搜索、收藏、双击标签/备注编辑。参考 Everything 与 Flow Launcher：可一键索引所有本地固定磁盘（跳过隐藏/系统文件与 junction），目录与文件同时入索引；支持分号分隔多个索引目录，按配置的小时间隔在启动后后台自动更新，索引完成会刷新启动器共享缓存。
  - 启动与托盘参考 Flow Launcher：设置页可开启开机自启（写入当前用户 `Run` 启动项并带 `--minimized`）、启动时最小化、最小化/关闭到托盘、显示或隐藏托盘图标；托盘左键切换主窗口，右键提供启动器、区域截图、剪贴板、设置与退出。程序使用 Mutex + 命名管道保证单实例，第二次启动会把 `--launcher` 等参数转交给已运行实例；主窗口与启动器均支持 `--minimized` 隐藏启动。
  - 正文检索使用 SQLite FTS5（trigram）建立本地全文索引，覆盖常见文本/源码后缀与 `.docx`，单个文件默认最大 512 KB、最多 5000 篇，可在设置中调整。
  - 全局热键通过 `RegisterHotKey + WM_HOTKEY` 注册，默认 `Ctrl+Alt+C / Ctrl+Alt+F / Ctrl+Alt+S / Ctrl+Alt+Space / Ctrl+Alt+A` 分别定位剪贴板、文件索引、截图索引、快速启动与区域截图；热键触发时会自动切到左侧“本地助手”。WM_HOTKEY 回调会先切回 Dispatcher 队列再执行截图/启动器等阻塞动作，避免在消息钩子里嵌套 `ShowDialog` 导致“按键没反应”。设置页的热键输入框支持点击后直接按下组合键录入并立即生效，Esc / Backspace 清空。
  - 搜索结果、剪贴板与索引均可导出为 Excel（复用 EPPlus）或 Markdown 文档。
  - 输入监听基于 `WH_KEYBOARD_LL` 低级键盘钩子，默认关闭，仅在内存展示按键与前台窗口，不落盘、不上传。
  - 快速启动器参考 WinShun / GeekDesk / Everything：Ctrl+Alt+Space 唤起，顶部为搜索框与“全部 / 文件 / 内容 / 应用 / 设置 / 动作”范围切换，第二行为文件类型胶囊（文件夹、文档、图片、视频、音频、压缩包、程序、代码、其他）。支持中文拼音全拼与首字母（如“ndbg”匹配“年度报告”）、英文单词首字母、`"短语"`、`!排除`、`ext:pdf,docx`、`*.pdf`、`size:>10mb`、`dm:7d`（最近 7 天）、`type:图片`、`|` 或分组等语法；结果按名称 / 全拼 / 首字母 / 路径评分排序，正文命中来自 FTS5。文件索引由跨窗口共享的后台缓存加载（最多 30 万条，中文标题的拼音在后台预热），打开即搜，底栏实时显示当前索引条数与加载状态；文件夹结果可直接打开或定位到父目录。结果右键支持打开、打开所在位置、复制路径、复制文件名与属性。底栏支持最匹配 / 最新 / 最早排序，Enter 打开、Ctrl+Enter 定位、Tab 切换范围、Alt+P 预览、空格预览、Esc 关闭。外观可在设置页选择跟随系统 / 浅色 / 深色，浅色卡片与深色卡片分别采用 WinShun 的配色令牌，窗口启用 DWM 圆角。
  - 区域截图改为“先冻结整屏到窗口，再在冻结画面上拖选”，窗口位置与尺寸在 `OnSourceInitialized` 里按虚拟屏幕与 DPI 换算确定，避免首帧按默认尺寸绘制导致鼠标事件落在窗口外；支持多显示器虚拟屏幕与高 DPI。左键拖选提交、右键/Esc 取消、Enter 确认；GIF 录制复用同一选择层。图像处理使用系统 GDI+，不额外引入 SkiaSharp。
  - 空格键预览参考 QuickLook：图片、文本、`.docx` 与文件元信息，Esc 关闭、Enter 打开。
  - 下载器参考 IDM / NovaDown / OB2：HTTP(S) 直链自动探测 `Content-Length` 与 `Range`，大于 4 MB 时按 8 段并发下载；FTP 使用 `FtpWebRequest` 支持被动模式、二进制传输与 `ContentOffset` 断点续传；`.torrent` 与本机/远程种子文件、`magnet:` 磁力链接统一进入同一任务队列。浏览器下载链接可从剪贴板自动捕获（可配置自动开始），任务列表支持拖拽种子或链接。磁力/BT 由内置引擎处理：解析 btih（hex/Base32）、通过 HTTP(S)/UDP tracker 发现 peer、用 BEP10 扩展协议与 ut_metadata 拉取种子元数据、按 16 KB 块请求并逐 piece SHA-1 校验，支持多文件与断点续传。未实现 DHT、PEX、协议加密与上传，因此冷门种子可能因缺少做种者而失败，界面会给出明确原因。
  - 磁盘清理参考 BitBroom：内置 6 大类 61 条规则（临时文件、浏览器缓存、开发缓存、系统日志、更新残留、回收站等），扫描与清理两阶段都通过 `CleanupPathGuard`（拒绝盘符根/用户目录/Windows 关键目录/Program Files/重解析点与 `..`，系统盘根仅放行白名单，删除前二次校验候选文件），默认跳过 OneDrive 云占位文件。支持模拟清理、回收站与永久删除；删除批量走 `SHFileOperation`，每批限制路径数量与总长度。另有磁盘分析（类型占比/大文件）、重复文件（大小预筛 + 头 128 KB + 全文件 SHA-256）与空间占用建议，所有结果可导出。
  - 远程控制参考 ShareDesk / Oink：传输层为 `SecureP2PTransport`，在裸 TCP 之上先做 PSK + `SslStream`（TLS 1.2）；SChannel 不可用时自动降级为 PSK 派生的 AES-256-CBC，仍保留 HMAC 与身份校验。所有协议帧带 `Magic(SST1) + Version + Length + HMAC-SHA256`，密钥由 PSK、双方随机数与公钥派生，不再使用明文 TCP。首次配对交换 RSA 公钥指纹与 TLS 证书指纹，两端显示同一个 6 位验证码供人工核对。设备身份公钥持久化后指纹跨会话稳定，可信设备库（`%APPDATA%\SmartSQL\RemoteTrust.json`，PSK 用 DPAPI 加密）按指纹记住对端，配对时勾选“记住此设备”后下次自动放行，实现 Oink 式“配对一次、之后直连”。Require approval 为双向审批（双方都发送决定并读取对方决定），并且升级为加密通道内交换。控制端接收 JPEG 屏幕帧（1600 宽、约 9 fps）并回传鼠标/键盘事件；`Ctrl+Alt+K` 或工具栏开启 KVM 直控后，本机键盘、鼠标按键与滚轮全部转发到被控端，鼠标移动仍保留本机光标并按虚拟桌面比例映射，碰到本机屏幕左右边缘 300 ms 自动释放，`Ctrl+Alt+Q` 强制释放。剪贴板支持文本、图片与文件双向同步；文件传输既可选择文件，也可整文件夹或直接拖拽到远程窗口，保留相对目录结构并显示进度，接收端逐段清洗 `..`/盘符/非法字符且最多保留 8 层，收到的文件写入 `下载\SmartSqlTools接收` 并放入剪贴板文件列表。局域网发现通过 UDP 固定探测串广播设备名、端口与指纹，控制端可一键扫描并填入地址。被控端多显示器布局自动下发，鼠标移到画面左右边缘可切换到相邻屏幕；可选 WASAPI 环回把被控端系统声音回传到控制端播放；被控端全屏/演示时注入的输入直接落到前台全屏窗口。被控端 Esc×5 急停、控制端 `Ctrl+Alt+Q` 全局返回；进入 UAC / 锁屏安全桌面时受系统隔离无法注入，程序会主动断开并把控制权交回本机。
  - 远程页会检测当前进程是否 elevated：非管理员时显示黄色提示条“部分管理员窗口不可控”，并提供“以管理员重启”按钮（`ProcessStartInfo.Verb = runas`，用户取消 UAC 时给出提示）。
  - 登录、`Win+L` 等系统安全桌面无法注入属于 Windows 设计约束；远程会话会保持，解锁后恢复操作。
  - 系统集成参考 PowerToys：`ThemeWatcher` 同时监听 `WM_SETTINGCHANGE(ImmersiveColorSet)` 与 `SystemEvents.UserPreferenceChanged`，去抖后切换启动器明暗主题；设置页可注册资源管理器右键菜单（目录/背景/磁盘“用 SmartSqlTools 搜索此位置”、文件“用 SmartSqlTools 预览”），只写 `HKCU\Software\Classes` 静态谓词，关闭时完整注销；全局热键管理器支持同一窗口挂多个实例并使用递增 ID，避免 Ctrl+Alt+Q/K 互相覆盖。
  - 鼠标手势基于 `WH_MOUSE_LL` 右键拖拽方向序列。当前离线依赖中没有 NLua，脚本动作使用本机 C# 片段编译执行，可在手势设置中编辑。
  - 跨设备互传提供同一局域网下的 HTTP 服务：手机/电脑浏览器打开地址或扫描二维码即可上传下载。AWDL 为苹果私有协议、MTA v2 无公开规范，应用层无法在 Windows 上可靠实现，因此未包含这两套协议；传输为明文，仅限可信网络。

### 🎉 功能介绍

#### Dashbord
![数据库连接](Img/sshot-Dashbord.png)

#### 工具箱
![工具箱](Img/MainTool.png)

#### 数据库连接

![数据库连接](Img/sshot-ConnectType.png)|![数据库连接](Img/sshot-Connect.png)
--|--

> 连接管理中可以对当前添加的连接进行`添加`、`修改`和`删除`等操作。

> 目前支持对`SQLServer`、`MySQL`、`Oracle`、`PostgreSQL`、`达梦`...等6种数据库的支持。

> 对`DB2`、`TIDB`、`瀚高`等其他关系型数据库的支持正在进行中。

#### 分组管理
![分组管理](Img/sshot-Group.png)|![分组管理](Img/sshot-GroupObject.png)
--|--

>  在此可以对数据库中的`表`、`视图`、`存储过程`实现自定义分组，方便管理

>  同时支持对分组进行排序，将鼠标放在需排序的分组上，当箭头变成➕就可以拖动排序了

>  对`常用的分组`可置为默认`展开`，`不常用的分组`置为默认`不展开`

#### 快捷查询
| ![快捷查询](Img/sshot-Objects.png) | ![快捷查询](Img/sshot-View.png) |
|--|--|
| ![快捷查询](Img/sshot-Proc.png) | ![快捷查询](Img/sshot-Column.png) |

> 支持左侧菜单快速检索对象

> 同时支持右侧主界面快速检索`表`、`列`、`视图`等信息

> 最大亮点是支持双击`备注说明`列对应单元格快速设置对象注释信息

> 对`视图`、`存储过程`支持一键查看内容结构、一键复制

#### 导入导出

![导入备注](Img/sshot-Import.png)|![导出文档](Img/sshot-Export.png)
:--:|:--:

> 支持对`表`、`视图`、`存储过程`进行导出成多种格式的离线文档

> 支持对`XML`格式的文档进行导入`表`、`列`、`视图`、`存储过程`注释

#### 设置

![设置](Img/sshot-Setting.png)

> 支持搜索时设置根据前缀模糊搜索和全量模糊搜索

> 支持对右侧主界面设置多选项卡和单选项卡设置

### 📰 文档截图

#### CHM文档
![CHM文档](Img/docImg/chm.png)|![CHM文档](Img/docImg/chmd.png)
|--|--|

#### Html文档
![Html文档](Img/docImg/html.png)|![html文档](Img/docImg/htmlt.png)
|--|--|

#### Word文档
![Word文档](Img/docImg/word.png)|![Word文档](Img/docImg/wordh.png)
|--|--|

#### Excel文档
![Excel文档](Img/docImg/excel.png)|![Excel文档](Img/docImg/excelp.png)
|--|--|

#### PDF文档
![PDF文档](Img/docImg/pdf.png)|![PDF文档](Img/docImg/pdfn.png)
|--|--|

### 🛠 技术栈

| 分类 | 组件 | 版本 |
|--|--|--|
| 运行平台 | .NET Framework / WPF | 4.7.2 |
| UI 框架 | HandyControl | 3.3.0 |
| 控件库 | AvalonEdit、AvalonDock、SharpVectors | - |
| ORM | SqlSugar、FreeSql、sqlite-net-pcl | - |
| 网页采集 | DotnetSpider | 5.1.2 |
| 数据处理 | CsvHelper | 30.0.1 |
| GitHub API | Octokit | 9.1.2 |
| 文件下载 | Downloader | 3.1.2 |
| HTTP / 重试 | Flurl.Http、Polly | 3.2.4 / 7.2.4 |
| 系统交互 | Win32 P/Invoke（RegisterHotKey / USN / 键盘钩子 / SendInput） | - |
| 远程传输 | SecureP2PTransport：PSK + SslStream（TLS 1.2），不可用时 PSK-AES-256-CBC；帧 HMAC-SHA256；DPAPI 可信设备库 | 内置 |
| 磁盘清理 | BitBroom 风格规则目录 / 路径守卫 / 回收站 / 重复文件 / 磁盘分析 | 内置 |
| 系统集成 | PowerToys 风格主题监听、Shell 谓词注册、版本化 JSON 设置迁移 | 内置 |
| 压缩解压 | System.IO.Compression | 内置 |
| 文档导出 | DocX、NPOI、iTextSharp | - |

### ❓ 常见问题

-  [SmartSQL 使用常见问题列表](Question.md)

### 📄 开源协议

本项目基于 [Apache License 2.0](LICENSE) 协议开源。

### 🙏 来源与致谢

- 项目来源：**SmartSqlT** Git 开源项目（原 SmartSQL 衍生版本）。本次将可执行程序集更名为 `SmartSqlTools`，原 `LICENSE`、`NOTICE`、版权头与第三方许可保持不变。
- Tools3000 本地助手参考了 Tools3000、GeekDesk、QuickLook、ScreenToGif 等开源项目的交互思路；离线环境下以 Windows 原生 API（P/Invoke、GDI+、SQLite FTS5）实现。
- 下载器的分段与断点续传思路参考 o-down、FM Download Manager、IDM、NovaDown、OB2；磁力/BT 部分参考 BEP3/BEP9/BEP10/BEP15 规范自研实现（Bencode、tracker、ut_metadata、piece 校验），未引入 MonoTorrent 等第三方依赖。
- 远程控制以 ShareDesk 为参考主干，交互对齐 Windows 上的 Oink；传输层使用 SecureP2PTransport（TLS 1.2 + 预共享密钥，SChannel 不可用时降级为 PSK-AES），替代其明文 TCP，并增加 Magic+Version+Length+HMAC 帧、公钥指纹交换、6 位验证码与加密通道内双向审批。剪贴板图片/文件、多显示器布局与边缘切屏、WASAPI 声音回传为 Windows 原生实现。
- 磁盘清理的规则分类、路径守卫、扫描/清理两阶段模型与安全策略参考 [BitBroom](https://github.com/pwnapplehat/BitBroom)（MIT）；主题实时监听、全局热键、资源管理器 Shell 谓词与设置版本迁移参考 [PowerToys](https://github.com/microsoft/PowerToys)（MIT）。本项目按 MIT 许可移植上述设计，并使用 .NET Framework 4.7.2 原生 API 重写，未直接引入 CsWin32（其生成代码面向现代 .NET / 新式项目，不适用于本仓库的旧式 csproj）。
- 数据库元数据、文档导出、网页采集等原有能力来自 SmartSqlT / SmartSQL 及其依赖的开源组件（FreeSql、EPPlus、DotnetSpider、HandyControl 等），遵循各自许可证。
