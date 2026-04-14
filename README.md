# AutoTranslator

Windows 桌面应用，用于批量处理 **PE 资源**（`.exe` / `.dll` / `.dlo` 等）的汉化：通过 [Resource Hacker](http://www.angusj.com/resourcehacker/) 命令行提取/写回资源，再结合**机器翻译**或**本地 LLM**（OpenAI 兼容接口）翻译 `.rc` 中的用户可见字符串。核心逻辑拆在独立类库中，便于复用与测试。

> 仓库与历史文档中亦使用 **ResourceTranslator** 命名空间/曾用名；设置会从旧路径一次性迁移。

---

## 功能一览

| 项目 | 说明 |
|------|------|
| 资源类型 | 按 `-mask` 依次处理：`STRINGTABLE` → `DIALOG` → `MENU` → `VERSIONINFO` |
| 输入 | 多选 PE 文件 |
| 输出 | 与输入同目录，`原名_zh` + 原扩展名（如 `app.exe` → `app_zh.exe`） |
| 翻译引擎 | 阿里云机器翻译、腾讯云机器翻译、LM Studio（`/v1/chat/completions` 兼容） |
| 备份 | 处理前将**原始输入**复制为 `.bak_yyyyMMdd_HHmmss` |
| 日志 | Serilog 写入程序目录 `logs/AutoTranslator.log`，界面约最近 2000 行 |
| 设置 | `%LocalAppData%\AutoTranslator\settings.json` |

---

## 环境与依赖

| 要求 | 说明 |
|------|------|
| .NET SDK | **8.0** |
| 运行时目标 | `net8.0-windows`，WPF |
| Resource Hacker | 本机安装，在界面中指定 `ResourceHacker.exe` 路径 |

---

## 快速开始

### 解决方案入口（`ResourceTranslator.slnx`）

仓库根目录的 **`ResourceTranslator.slnx`** 为解决方案文件，包含 **AutoTranslator** 与 `src/` 下三个类库。推荐在仓库根一次性构建：

```bash
dotnet build ResourceTranslator.slnx -c Release
```

若只需主程序，也可直接构建工程文件：

```bash
dotnet build AutoTranslator/AutoTranslator.csproj -c Release
```

主程序输出一般在：`AutoTranslator\bin\Release\net8.0-windows\`

### VS Code（`.vscode/`）

| 文件 | 作用 |
|------|------|
| `launch.json` | C# 调试：预执行 `build` 任务后启动 `AutoTranslator.dll` |
| `tasks.json` | `build`、`publish`、`watch`（均指向 `AutoTranslator/AutoTranslator.csproj`） |

在 VS Code 中可用 **Run and Debug**（或 **F5**，视快捷键绑定）配合上述配置调试。

### 应用图标小工具（`tools/GenerateAppIcon/`）

独立控制台项目（**未**纳入 `ResourceTranslator.slnx`）：读取 `AutoTranslator/Assets/logo.jpg`，居中裁切为方形、圆角渲染，合并为多尺寸（256 / 48 / 32 / 16）后写入 **`AutoTranslator/Assets/app.ico`**。更换 Logo 后在仓库根执行：

```bash
dotnet run --project tools/GenerateAppIcon/GenerateAppIcon.csproj
```

### 运行主程序

1. 启动生成的 `AutoTranslator.exe`（或按上一节在 IDE 中调试）。  
2. 配置 **Resource Hacker** 路径与 **翻译提供商**（云 API 或 LM Studio）。  
3. 选择待处理文件并开始任务；需要时可用 `.bak_*` 恢复原始文件。

---

## 项目结构

```
ResourceTranslator.slnx               # 解决方案入口（WPF + 三个类库）
AutoTranslator/AutoTranslator.csproj    # WPF 客户端（.NET 8 Windows）
src/
├── ResourceTranslator.Core/          # 模型、编排、RC 解析与翻译管线
├── ResourceTranslator.RH/            # Resource Hacker CLI 封装
└── ResourceTranslator.Translators/   # 各翻译实现 + 工厂
tools/GenerateAppIcon/                # 从 logo.jpg 生成 app.ico（独立项目）
.vscode/                              # VS Code 调试与 dotnet 任务
```

### 分层职责（简要）

- **Core**：`ITranslator`、`IResourceHackerCli`、`IAppLogger` 等抽象；`ResourceTranslationOrchestrator` 编排单/多文件任务；`RcTranslator` 负责从 `.rc` 提取双引号字符串、分段（保留转义）、去重批量翻译与写回转义；`TextEncodingUtil` 按 BOM/默认编码读写；`ResourceTranslationJobSettings` 含 mask、语言对、并行度、批次大小等。  
- **RH**：`ResourceHackerCli` 通过子进程调用 `extract` / `compile` / `addoverwrite`。  
- **Translators**：`TranslatorFactory` + 阿里云、腾讯云、OpenAI 兼容聊天翻译等实现。  
- **AutoTranslator**：`MainViewModel`（CommunityToolkit.Mvvm）绑定文件、路径、API、进度与日志；关闭时可保存设置。

### 依赖关系

```mermaid
flowchart TB
    subgraph UI[AutoTranslator WPF]
        VM[MainViewModel]
    end
    subgraph Core[ResourceTranslator.Core]
        Orch[ResourceTranslationOrchestrator]
        Rc[RcTranslator]
    end
    subgraph RH[ResourceTranslator.RH]
        Cli[ResourceHackerCli]
    end
    subgraph Tr[ResourceTranslator.Translators]
        Factory[TranslatorFactory]
        Impl[ITranslator 实现]
    end
    VM --> Orch
    VM --> Cli
    VM --> Factory
    Orch --> Cli
    Orch --> Rc
    Rc --> Impl
    Factory --> Impl
```

---

## 处理流程（单文件）

对每种 mask 各跑一轮；每轮以**上一轮写回后的二进制**为输入（首轮为原始路径）：

1. **extract**：RH 导出 `extracted_<mask>_<idx>.rc`。  
2. **读入**：`TextEncodingUtil.ReadAllTextWithAutoEncoding`。  
3. **翻译**：`RcTranslator.TranslateRcAsync` 扫描双引号字面量，按转义切分可译段，过滤后去重、按 `TranslationBatchSize`（默认 30）批量调用 `ITranslator.TranslateBatchAsync`，再 `EscapeRcStringInner` 写回。  
4. **compile**：译文 `.rc` → `.res`。  
5. **addoverwrite**：写回二进制；中间文件可用 `原名_zh.ext.tmp_<mask>_<idx>`，最后一轮得到 `原名_zh.ext`。非首轮会清理上一轮临时文件，**不删除用户原始输入**。  

开始前对**原始输入**做时间戳备份。多文件由 `TranslateFilesAsync` 按 `MaxParallelFiles` 限流（当前 UI 固定为 1）；进度经 `IProgress<OverallProgress>` 上报，结果汇总为 `TranslationReport`。

---

## 设置项（`UserSettings`）

| 字段 | 用途 |
|------|------|
| `resourceHackerPath` | `ResourceHacker.exe` 路径 |
| `translatorProviderKey` | `alibaba` / `tencent` / `lmstudio` |
| `accessKeyId` / `accessKeySecret` | 阿里云 / 腾讯云凭证 |
| `lmStudioBaseUrl` | 例如 `http://localhost:1234/v1`；工厂会规范到 `.../v1/chat/completions` |
| `lmStudioModel` | 本地模型名 |
| `lmStudioApiKey` | 可选，非空则 Bearer 发送 |

云厂商 URL 在 `MainViewModel.GetServiceUrlByProvider` 中使用官方端点；LM Studio 由用户填写 Base URL。

---

## 限制与合规

- **RC 语法**：主要处理标准双引号内可见文案；复杂宏或非常规写法可能需要人工核对。  
- **编码**：尽量保持「读出什么编码、写回什么编码」；具体仍受 RH 与源文件影响。  
- **许可**：修改第三方二进制可能违反其许可，请在合法授权范围内使用。  
- **质量**：机翻与本地 LLM 可能出现术语不一、译文过长导致对话框布局问题，重要场景建议人工校对。

---

## 源码索引

| 主题 | 路径 |
|------|------|
| 编排、备份与输出路径 | `src/ResourceTranslator.Core/ResourceTranslationOrchestrator.cs` |
| RC 解析与批量翻译 | `src/ResourceTranslator.Core/RcTranslator.cs` |
| 抽象与任务设置 | `src/ResourceTranslator.Core/Abstractions.cs` |
| RH 命令行 | `src/ResourceTranslator.RH/ResourceHackerCli.cs` |
| UI 与任务启动 | `AutoTranslator/MainViewModel.cs` |
| 设置 | `AutoTranslator/UserSettingsStore.cs`、`UserSettings.cs` |
| 图标生成 | `tools/GenerateAppIcon/Program.cs` |
| VS Code 调试与任务 | `.vscode/launch.json`、`.vscode/tasks.json` |

---

*若实现与文档不一致，以源码为准。*
