# Toolbox 工具箱

Windows 桌面端多功能工具集合，基于 WPF (.NET Framework 4.8)。

主程序采用单窗口侧边栏导航，集成 24 个工具页面，分为常用工具、其他工具和系统工具三类。其中 13 个功能支持 `Toolbox.exe cli <命令>` 调用，结果以 JSON 输出，便于脚本化。

## 界面预览

![预览 1](screenshots/file1.png)

![预览 2](screenshots/file2.png)

![预览 3](screenshots/file3.png)

## 功能一览

**常用工具**（9）

- 文件签名检查：扫描文件或目录的数字签名、签名者与签名时间
- 时间戳 ↔ 日期互转
- Unicode 编码转换
- 查看文件信息：大小、文件版本、产品信息
- 查看文件属性：文件名、大小、MD5、路径
- 目录大小递归统计
- JSON 格式化 / 压缩 / 校验
- 二维码生成（ZXing）
- HTTP 服务器：局域网 HTTP / HTTPS 文件共享

**其他工具**（11）

- 翻译工具（微软翻译）
- 网络 / IP：地址、DNS、ping、防火墙规则、网卡过滤
- cURL 命令执行（bash / cmd 格式）
- 截图工具：全屏 / 区域截图、全局快捷键、OCR、贴图
- OCR 识别：本地 PP-OCRv4 模型，首次使用自动下载
- 图片信息查看（EXIF / JPEG）
- 内存优化
- 系统菜单：右键菜单管理（参考 SysMenuExtender）
- 日历计算：公历 / 农历 / 藏历 / 回历、节气、黄历等
- 软件图标删除：管理「此电脑」和资源管理器侧边栏中的第三方图标，支持备份与删除
- 文件解锁：查看文件 / 目录被哪些进程占用，支持结束占用进程，或改名释放并安排重启后删除

**系统工具**（4）

- 系统工具：快速打开命令行、PowerShell、注册表、服务、任务计划、设备管理器、网络、防火墙、组策略、Hosts、控制面板等，含刷新图标缓存
- 右键管理：按分组开关资源管理器右键菜单项，支持目录背景、桌面背景、所有对象三类场景，兼容 Win7 / Win10 / Win11；Win11 可一键恢复经典一级菜单
- 开发依赖：下载 VC++ 运行库、.NET Framework、JDK、Python、Git
- 实用工具：下载常用绿色 / 安装版工具

## 主题

顶栏「置顶」左侧可切换浅色 / 深色主题，选择保存在 `%APPDATA%\Toolbox\theme.txt`。界面、右键菜单、托盘菜单、消息弹窗、截图操作栏与贴图窗口、系统菜单弹窗均跟随主题。

## 截图与 OCR

触发截图（`Ctrl+Alt+S`）后冻结所有屏幕，悬停自动识别窗口、控件或列表项边界（资源管理器支持单元格），拖动可手动框选，单击锁定选区。锁定后弹出操作栏：复制图片、识别文字、贴到屏幕、保存、矩形标记、重新框选、关闭，均带快捷键与悬停提示；矩形标记可拖动画出红色边框，随截图一起复制、保存或贴图。

「贴到屏幕」生成置顶贴图窗口，可拖动、缩放、右键菜单操作，支持多张；`Ctrl+Alt+O` 为快速 OCR 并复制。两组快捷键可在截图页分别配置与停用。OCR 使用本地模型，支持取消，失败或取消时保留原剪贴板内容。

## 右键管理

按「目录背景」「桌面背景」「所有对象」分组展示菜单项，打开开关即写入注册表，关闭即移除，修改后重新打开右键菜单生效。菜单命令通过 `%APPDATA%\Toolbox\Scripts\` 下的 VBScript 执行，不依赖 mshta。

## 开发依赖与实用工具

- 开发依赖：VC++ 运行库（2005–2022）、.NET Framework（4.0 / 4.5 / 4.8）、Oracle JDK 8u361、Python（2.7.18 / 3.15.3）、Git for Windows（2.56.1.2）
- 实用工具：Process Hacker、WinDbg、Process Explorer、DebugView、Resource Hacker、ContextMenuManager、Spy++、OpenHashTab、Autoruns、Fiddler、7-Zip、Notepad++、Everything、SwitchHosts、WinRAR、Snipaste、SmartContextMenu、NDM、NetSetMan、Microsoft Edge、Google Chrome、LocalSend

支持自定义下载目录、取消下载与速度显示；下载完成自动校验（微软数字签名或 SHA-256），ZIP 自动解压并打开目录。清单与校验值保存在 `ToolboxApp/Resources/` 下的 JSON 文件中。

本工具仅提供工具名称与下载来源说明，不提供破解、激活或商业软件侵权副本；所有第三方软件的版权归各自作者所有，请通过官方渠道获取并遵守其许可协议。

## 运行环境

- Windows 10 / 11（x64），Win7 亦已适配
- .NET Framework 4.8 运行时
- 以管理员权限运行，用于系统管理与 HTTP / HTTPS 监听

## 构建

```bash
dotnet build -c Release          # Release 构建

publish_dir.bat                  # 多文件发布到 publish\MultiFile
publish_single.bat               # 单文件发布到 publish\SingleFile
```

输出程序集为 `Toolbox.exe`，单文件版约 6 MB。

## CLI 用法

```bash
Toolbox.exe cli help
Toolbox.exe cli timestamp --ts 1700000000
Toolbox.exe cli qrcode --text "https://..." --output qr.png
Toolbox.exe cli ocr --path screenshot.png
```

支持的命令：`help` / `file-sign-check` / `timestamp` / `unicode` / `file-info` / `file-attr` / `dir-size` / `json-format` / `qrcode` / `translate` / `ocr` / `image-info` / `firewall` / `systool`

## 项目结构

```
ToolboxApp/
├── App.xaml(.cs)               # 全局样式、单实例
├── MainWindow.xaml(.cs)        # 导航、页面注册、托盘
├── Program.cs                  # 入口（GUI / CLI）
├── Cli/CliHandler.cs           # CLI 子命令
├── Utils/                      # OCR、cURL、翻译、截图、文件共享、下载校验等
├── Views/                      # 常用 / 其他 / 系统工具页面
└── Resources/                  # 图标、OCR 字典、依赖与工具清单
```

## 技术栈

- .NET Framework 4.8 / WPF / C#
- 传统 code-behind 模式，页面懒加载缓存，单实例运行
- 主要依赖：Newtonsoft.Json、ZXing.Net、tyme4net、Microsoft.ML.OnnxRuntime、Costura.Fody

## 致谢 / 第三方组件

- [PaddleOCR / PP-OCRv4 模型](https://github.com/PaddlePaddle/PaddleOCR)（Apache 2.0，经 rapidocr_onnxruntime 分发）
- [ONNX Runtime](https://github.com/microsoft/onnxruntime)（MIT）
- [ZXing.Net](https://github.com/micjahn/ZXing.Net)（Apache 2.0）
- [tyme4net](https://www.nuget.org/packages/tyme4net/)（MIT）
- [Costura.Fody](https://github.com/Fody/Costura)（MIT）
- [SysMenuExtender](https://github.com/andrewsabin/SysMenuExtender)（GPL-3.0，代码位于 `ToolboxApp/Views/SysMenu/`）
- [OpenArk](https://github.com/BlackINT3/OpenArk)（实用工具页参考）

## 支持与打赏

如果这个工具箱帮到了你，欢迎扫码请作者喝杯咖啡，支持项目后续维护与更新。

<table>
  <tr>
    <td align="center" width="240">
      <img src="screenshots/donate-wechat.png" height="280" alt="微信支付"/><br/>
      <sub>微信支付</sub>
    </td>
    <td align="center" width="240">
      <img src="screenshots/donate-alipay.jpg" height="280" alt="支付宝"/><br/>
      <sub>支付宝</sub>
    </td>
  </tr>
</table>

## License

本项目代码以 [MIT License](LICENSE) 授权发布。第三方组件和按需下载的工具适用各自的许可。

## 更新日志

### v1.2.0

- 其他工具新增「文件解锁」：查看文件 / 目录被哪些进程占用，支持结束占用进程、改名释放并安排重启后删除
- cURL：超大响应截断显示并放到后台整理，避免切换页面卡顿；输入输出框自动换行、去掉横向滚动条
- 文件签名检查列表去掉文件路径列，宽度重新分配给文件名与签名者
- README 增加打赏二维码

### v1.1.0

- 新增浅色 / 深色主题切换，界面、右键菜单、托盘、弹窗与截图组件同步跟随
- 截图新增矩形标记，可随截图一起复制、保存或贴图
- 其他工具新增「软件图标删除」，支持备份与删除「此电脑」/ 侧边栏的第三方图标
- 修复截图「隐藏主窗口」失效与切换主题后标题栏不即时刷新等问题
