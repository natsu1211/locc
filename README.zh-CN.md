# locc

[English](README.md) | 简体中文

locc 是面向 Unity 和 Godot .NET 的离线游戏本地化工具链。原文和译文是 Git 里的 JSON 文件，`locc` 检查译文、编译语言包，并生成带类型的 C# 访问器。

- **两个引擎共用一份数据。** 支持 Unity UGUI、TextMeshPro 和 Godot 的 Label、RichTextLabel。
- **自带翻译工作台。** Studio 在本机浏览器里编辑、校对和导入导出，不需要服务器。
- **复数、性别和参数写在文本里。** 使用 MessageFormat 2 语法，编译时检查。
- **AI 翻译可选。** 可以用自己的订阅或 API Key。检查、构建和游戏运行都不联网。
- **改名不丢绑定。** 场景和 Prefab 按 UUID 引用消息。

目前支持日文、英文、德文、简体中文、繁体中文和韩文。

## 安装

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)，以及 Unity 6000.3 工程，或带一个 C# 项目的 Godot 4.7 .NET 工程。关闭游戏编辑器，在游戏根目录执行两条命令。

```sh
dotnet tool install Locc.Cli
dotnet locc setup
```

第二条命令会识别引擎，询问原文语言和目标语言，然后写入引擎插件、设置和数据目录。先加 `--dry-run` 可以只查看改动。在脚本里用 `--source ja --targets en,zh-Hans` 指定语言。

| 写入的内容 | Unity | Godot | 提交到 Git |
| --- | --- | --- | --- |
| 工具版本 | `dotnet-tools.json` | `dotnet-tools.json` | 是 |
| 引擎插件 | `Packages/com.locc.unity/` | `addons/locc/` | 是 |
| 设置 | `LoccSettings.json` | `project.godot`、游戏的 `.csproj` | 是 |
| 原文和译文 | `LocalizationData/` | `LocalizationData/` | 是 |
| 访问器和语言包 | `Assets/LoccGenerated/` | `Generated/`、`catalogs/` | 可忽略 |

插件目录由 `setup` 管理，其中的改动会被覆盖。

### 克隆和更新

```sh
# After a fresh clone, before opening the editor
dotnet tool restore
dotnet locc setup

# To a new version
dotnet tool update Locc.Cli
dotnet locc setup
```

## 第一条译文

1. 打开项目窗口。Unity 在 **Tools → Locc → Project**，Godot 在 **Project → Tools → Locc Project…**。
2. 点 **New Message**，新建 Key 为 `menu.play`、原文为 `開始` 的消息。保存后会生成访问器和语言包。
3. 绑定到控件。
   - **Unity：** 在 Text 或 TextMeshProUGUI 上添加 **Localized Text** 组件。
   - **Godot：** 在 Label 或 RichTextLabel 下添加一个 Node，挂载 `addons/locc/Runtime/LocalizedLabel.cs`。
4. 在 Inspector 点带放大镜的按钮，选择 `menu.play`。下方可以切换语言、填写参数并预览。
5. 点 **Open in Studio** 填写译文，再点「完成翻译」。
6. 回到项目窗口点 **Generate accessors and catalogs**，在 Inspector 中重新加载。

窗口提示工具不可用时，按 **Copy command** 复制命令，在游戏根目录执行后点 **Retry**。

## 在代码里使用

先加载语言，再使用访问器。下面的调用都在主线程执行。

```csharp
// Unity
await Locc.Uni.LocManager.SetLocaleAsync("en");
label.Bind(Locc.Uni.LocManager.Current, Locc.L.Shop.BuyConfirm(3)); // label is a LocalizedText

// Godot
await GetNode<Locc.Gdt.LocHost>("/root/LocHost").Localizer.LoadAsync("en");
binder.Bind(Locc.L.Shop.BuyConfirm(3)); // binder is a LocalizedLabel
```

切换语言后，已绑定的控件会自动刷新。加载失败时保留原来的语言。

其他 .NET 程序可以引用 `Locc.Runtime`，自己实现 `ICatalogSource` 来读取语言包。

```csharp
using Locc;

var localizer = new Localizer(source);
await localizer.LoadAsync("en");
var typed = localizer.Format(L.Menu.Play());
var dynamic = localizer.Format("shop.buy_confirm", new LocArgs(new LocArg("count", 1234L)));
```

找不到消息或参数不对时，返回 `[menu.play]` 这样的占位文本，并触发 `Localizer.Diagnostic` 事件。

## 编写消息

一条消息由 Key、原文、参数和说明组成。可以在引擎编辑器、Studio 或命令行里编辑，也可以直接修改 `LocalizationData/messages/` 下的 JSON。

```json
{
  "schemaVersion": 1,
  "namespace": "shop",
  "messages": {
    "buy_confirm": {
      "id": "0190b8d2-7c1f-4c57-9a43-5b0f0c0e6a11",
      "text": "{$count}個購入する",
      "desc": "购买确认按钮",
      "args": { "count": { "type": "int", "examples": [1, 3] } }
    }
  }
}
```

`id` 由工具分配，改名时保持不变。参数类型有 `string`、`int`、`enum` 和嵌套消息 `message`。英文译文可以按数量选择句子。

```text
.input {$count :integer}
.match $count
one {{Buy {$count} item}}
*   {{Buy {$count} items}}
```

- 必须有一个全部为 `*` 的分支。
- 用反斜杠转义 `{`、`}`、`|` 和反斜杠本身。
- 数字只支持 64 位整数。小数、日期和货币请先格式化成字符串再传入。
- 富文本标签可用 `{#game:em}…{/game:em}`、`{#game:color value=rare}…{/game:color}`、`{#game:icon name=confirm/}` 和 `{#game:br/}`，需要先在 `loc.json` 的 `markup` 中启用。

## Studio

```sh
dotnet locc studio
```

在浏览器打开终端打印的完整地址，按 Ctrl+C 结束。地址含本次会话的凭证，请不要分享。在游戏目录之外使用时，加 `--project 数据目录`。

- **保存与完成：** 「保存」和自动保存只保存草稿。点「完成翻译」才算定稿，可以发布。
- **独立校对：** 默认关闭。需要翻译和校对分开时，在左下角打开，或执行 `dotnet locc project review on`。
- **注释：** 供译者和校对者共享，不会发给 AI，也不会进入游戏。
- **候选译文：** 已有译文时，AI 或导入的新译文会进入候选，由人决定是否采用。
- **原文变化：** 原文改动后，旧译文会标记为过期。

### 没有游戏工程的译者

安装 .NET 10 SDK，取得数据目录，然后执行以下命令。

```sh
dotnet tool install --global Locc.Cli
locc studio --project /path/to/LocalizationData
```

没有 .NET SDK 的译者可以使用 Excel。在 Studio 导出 XLSX 工作簿，译者只修改 `Translations` 表的 C 列，再导入回原项目。

## 导入和导出

```sh
dotnet locc export --format xlsx --locale en --out en.xlsx
dotnet locc import --format xlsx --input en.xlsx --dry-run
dotnet locc export --format json --out project.zip
dotnet locc import --format json --input messages.json --dry-run
```

- **XLSX** 只能导入 locc 导出的工作簿。
- **JSON** 只补充缺少的内容，遇到冲突时整份文件不导入。已有表格可以先用脚本转成 JSON，格式参考 `samples/Import/`。迁移的译文一律是草稿，需要人工定稿。
- 整个项目的 ZIP 包含内部注释和审批记录，分享前请先确认范围。

## 构建与发布

```sh
dotnet locc check
```

`check` 默认按 `release` 规则检查，要求必需语言的译文都已定稿，且没有过期。开发时可以加 `--profile dev`，允许使用草稿。

引擎打包时默认按 `release` 检查，不通过就报错。Unity 会中止打包。Godot 无法中途停止导出，看到 locc 错误时请丢弃导出的文件，在 CI 中检查退出码。

没有引擎的构建机可以直接生成语言包：`locc build --project LocalizationData --profile release --out generated`。

## AI 翻译

先预览范围，去掉 `--dry-run` 才会调用模型。

```sh
dotnet locc ai translate --provider claude-code --locale en --dry-run
dotnet locc ai check-source --provider codex --dry-run
dotnet locc ai review --provider anthropic --locale en --dry-run   # needs separate review
```

也可以在 Studio 的「AI 作业」中选择任务和服务。AI 只生成草稿或候选，不会替人定稿。

| 方式 | `--provider` | 准备 |
| --- | --- | --- |
| 订阅 | `claude-code`、`codex` | 先执行 `claude auth login` 或 `codex login` |
| API | `anthropic`、`chatgpt`、`google-ai`、`openrouter` | 填写 `apiKey` 和 `model` |
| 自定义 API | `custom-api` | 填写兼容 OpenAI Chat Completions 的 `baseUrl` 和 `model`，远程地址还需要 `apiKey` |
| 自定义命令 | `custom-cli` | 填写程序的绝对路径。程序从标准输入读提示，向标准输出写 JSON |

密钥写在 `~/.config/locc/providers.json`，不要放进项目。只保留需要的条目，示例见 `samples/providers.example.json`。

```json
{
  "anthropic": { "apiKey": "", "model": "claude-haiku-5-5" },
  "custom-api": { "baseUrl": "http://localhost:11434/v1", "model": "local-model" }
}
```

发送的内容包括原文、说明、术语、相邻文本和相关角色资料。不想外发的命名空间写进 `loc.json` 的 `ai.confidentialNamespaces`。项目简介可以放在 `context/project.md`，各语言的风格说明放在 `context/style/en.md`。每次作业默认最多调用 32 次。

## 命令一览

`locc --help` 列出全部命令，`locc message set --help` 这样的写法显示一条命令的选项。在游戏目录里可以省略 `--project`。会写文件的命令都支持 `--dry-run`。命令的结果是一份 JSON，成功时退出码为 0。

| 命令 | 用途 |
| --- | --- |
| `setup` | 接入游戏，或在更新工具后更新引擎插件 |
| `studio` | 启动翻译工作台 |
| `status`、`check`、`build` | 查看进度、检查能否发布、生成语言包 |
| `import`、`export` | 导入和导出 JSON、XLSX |
| `project init` `review` `format` | 新建项目、开关独立校对、整理文件格式 |
| `message get` `add` `set` `move` `sync` | 查看、添加、修改、改名，以及从上游表格同步原文 |
| `translation edit` `complete` `approve` `reopen` `clear` | 起草、定稿、校对、退回和清空译文 |
| `translation accept` `reject` | 采用或丢弃候选译文 |
| `translation resolve` `confirm-context` `keep` | 处理问题、确认上下文变化、在原文含义不变时保留译文 |
| `ai translate` `review` `check-source` `eval` `clean` | AI 翻译、校对、检查原文、评测和清理缓存 |

`message set` 默认直接修改。脚本要避免覆盖别人的改动时，先保存 `message get` 的输出，再用 `--expected` 传入，原文已变化时会拒绝写入。

下面的例子从零走到发布。

```sh
locc project init --project Demo --source ja --targets en
locc message add menu.play --project Demo --text '開始'
locc translation complete menu.play --project Demo --locale en --text 'Play' --by your-name
locc build --project Demo --profile release --out generated
```

## 参与和反馈

提交代码前请看 [CONTRIBUTING.md](CONTRIBUTING.md)。发现安全问题时，请按 [SECURITY.md](SECURITY.md) 私下报告。

## 许可

locc 使用 MIT 许可证，见 `LICENSE.txt`。随附的 Unicode 数据使用 Unicode License v3，见 `UNICODE-LICENSE.txt`。
