# ResourceTranslator / AutoTranslator

基于 **Resource Hacker** 命令行与 **机器翻译 / 本地 LLM** 的 Windows PE 资源（`.exe` / `.dll` / `.dlo`）批量汉化工具。桌面端为 WPF 应用 **AutoTranslator**，核心逻辑拆分为可复用的类库。

---

## 功能概览

| 能力 | 说明 |
|------|------|
| 资源类型 | 按 Resource Hacker 的 `-mask` 依次处理：`STRINGTABLE`、`DIALOG`、`MENU`、`VERSIONINFO` |
| 输入格式 | 多选 PE 可执行文件或库 |
| 输出规则 | 与输入同目录，文件名为 `原名_zh` + 原扩展名（例如 `app.exe` → `app_zh.exe`） |
| 翻译引擎 | 阿里云机器翻译、腾讯云机器翻译、LM Studio（OpenAI 兼容 Chat Completions） |
| 安全与可追溯 | 处理前对原文件做带时间戳的 `.bak_yyyyMMdd_HHmmss` 备份 |
| 日志 | Serilog 写入程序目录下 `logs/AutoTranslator.log`，界面同步显示最近约 2000 行 |
| 配置持久化 | JSON 存于本机 `%LocalAppData%\AutoTranslator\settings.json`（曾用名 `ResourceTranslator` 会一次性迁移） |

---

## 解决方案结构（架构）

```
ResourceTranslator.slnx
├── AutoTranslator/              # WPF 客户端（.NET 8 Windows）
├── src/
│   ├── ResourceTranslator.Core/     # 领域模型、编排器、RC 解析与翻译管线
│   ├── ResourceTranslator.RH/       # Resource Hacker CLI 封装
│   └── ResourceTranslator.Translators/  # 各翻译提供商实现 + 工厂
└── tools/GenerateAppIcon/       # 辅助：生成应用图标（可选）
```

### 分层职责

1. **ResourceTranslator.Core**  
   - 定义 `ITranslator`、`IResourceHackerCli`、`IAppLogger` 等抽象。  
   - `ResourceTranslationOrchestrator`：单文件与多文件任务编排、进度聚合。  
   - `RcTranslator`：从 `.rc` 文本中提取双引号字符串、分段（保留转义序列不译）、去重批量调用翻译、写回并做 RC 内转义。  
   - `TextEncodingUtil`：按 BOM / 系统默认编码读写 `.rc`，写回时尽量保持原编码。  
   - `ResourceTranslationJobSettings`：mask 列表、语言对、并行度、批次大小等。

2. **ResourceTranslator.RH**  
   - `ResourceHackerCli` 实现 `IResourceHackerCli`，通过 `Process` 调用用户指定的 `ResourceHacker.exe`：  
     - `extract`：二进制 → `.rc`  
     - `compile`：`.rc` → `.res`  
     - `addoverwrite`：将 `.res` 按 mask 写回输出二进制  

3. **ResourceTranslator.Translators**  
   - `ITranslatorProvider` + `TranslatorFactory` 按 Key 创建 `ITranslator`。  
   - 云厂商：`AlibabaTranslator`、`TencentTranslator`（HTTP + 签名，批次内可并发限流）。  
   - 本地：`OpenAiCompatibleChatTranslator`（LM Studio 等 `/v1/chat/completions`）。

4. **AutoTranslator**  
   - `MainViewModel`（CommunityToolkit.Mvvm）：文件选择、RH 路径、API 配置、启动/取消、进度与日志绑定。  
   - 关闭窗口时可静默保存设置。

### 依赖关系（简图）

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

## 核心实现逻辑

### 单文件流水线（每种 mask 一轮）

对配置中的每一种资源类型（顺序固定为 STRINGTABLE → DIALOG → MENU → VERSIONINFO）：

1. **提取**：以当前二进制为输入（第一轮为原始 `inputPath`，后续为上一轮写回后的临时/最终二进制），调用 RH `extract`，得到 `extracted_<mask>_<idx>.rc`。  
2. **解析**：`TextEncodingUtil.ReadAllTextWithAutoEncoding` 读入 RC 文本。  
3. **翻译**：`RcTranslator.TranslateRcAsync`：  
   - 扫描所有双引号字符串字面量（处理反斜杠转义与未成对引号）。  
   - 将字面量内部按转义 token（`\n`、`\xNN`、`\"`、八进制等）切分为「可译文本段」与「必须原样保留段」。  
   - 可译段经 `IsProbablyTranslatable` 过滤（需含字母或数字，减少纯符号调用 API）。  
   - 全文件去重后按 `TranslationBatchSize`（默认 30）分批调用 `ITranslator.TranslateBatchAsync`。  
   - 按原顺序拼回字符串，对译文做 `EscapeRcStringInner`（换行、`"`、`\` 等）。  
4. **编译**：译文写入 `translated_*.rc`，RH `compile` → `.res`。  
5. **写回**：RH `addoverwrite` 生成下一版二进制；中间轮使用 `原名_zh.ext.tmp_<mask>_<idx>`，最后一轮得到 `原名_zh.ext`。  
6. 非首轮时删除上一轮的临时二进制（不删除用户原始输入）。

处理开始前将**原始输入文件**完整复制为 `.bak_时间戳`，便于失败或结果不满意时恢复。

### 多文件调度

- `TranslateFilesAsync` 对文件列表按 `MaxParallelFiles`（UI 当前固定为 1）用 `SemaphoreSlim` 限制并发。  
- 每张文件的进度通过 `IProgress<OverallProgress>` 上报：总文件数、完成/成功/失败数、当前文件与 `ResourceTranslationStep`（Extracting / Parsing / Translating / Compiling / WritingBack / Done）。  
- 结果汇总为 `TranslationReport`，单条为 `FileTranslationOutcome`（路径、成功与否、错误信息、耗时）。

---

## 运行环境与构建

- **.NET SDK**：8.0  
- **目标**：`net8.0-windows`，WPF  
- **外部依赖**：本机需安装 [Resource Hacker](http://www.angusj.com/resourcehacker/)，并在界面中指定 `ResourceHacker.exe` 路径。  

构建示例（在解决方案目录下）：

```bash
dotnet build ResourceTranslator.slnx -c Release
```

可执行文件通常在 `AutoTranslator\bin\Release\net8.0-windows\`（具体以 SDK 输出为准）。

---

## 配置项说明（`UserSettings`）

| 字段 | 用途 |
|------|------|
| `resourceHackerPath` | Resource Hacker 可执行文件路径 |
| `translatorProviderKey` | `alibaba` / `tencent` / `lmstudio`（与内置 Provider 一致） |
| `accessKeyId` / `accessKeySecret` | 阿里云 / 腾讯云 API 凭证 |
| `lmStudioBaseUrl` | 默认可为 `http://localhost:1234/v1`；工厂会规范化为 `.../v1/chat/completions` |
| `lmStudioModel` | 本地加载的模型名 |
| `lmStudioApiKey` | 可选，非空时以 Bearer 发送 |

云厂商服务端 URL 在 `MainViewModel.GetServiceUrlByProvider` 中写死为官方端点；LM Studio 由用户填写 Base URL。

---

## 限制与注意事项

- **RC 语法假设**：仅处理标准双引号字符串内的用户可见文案；复杂宏或非常规写法可能需人工核对。  
- **编码**：提取的 `.rc` 编码依赖 RH 与源文件；工具尽量「读什么编码、写什么编码」。  
- **法律与许可**：对第三方软件做资源修改可能违反其许可协议，请仅在合法授权场景使用。  
- **翻译质量**：机器翻译与本地 LLM 均可能产生术语不一致或长度溢出（对话框布局），重要产品建议人工校对。

---

## 相关文件索引

| 主题 | 主要代码位置 |
|------|----------------|
| 编排与备份/输出路径 | `src/ResourceTranslator.Core/ResourceTranslationOrchestrator.cs` |
| RC 字符串解析与批量翻译 | `src/ResourceTranslator.Core/RcTranslator.cs` |
| 抽象与任务设置 | `src/ResourceTranslator.Core/Abstractions.cs` |
| RH 命令行 | `src/ResourceTranslator.RH/ResourceHackerCli.cs` |
| UI 与任务启动 | `AutoTranslator/MainViewModel.cs` |
| 设置读写 | `AutoTranslator/UserSettingsStore.cs`、`UserSettings.cs` |

---

*文档与仓库代码同步描述；若实现变更，请以源码为准。*
