# locc

English | [简体中文](https://github.com/natsu1211/locc/blob/main/README.zh-CN.md)

locc is an offline localization toolchain for Unity and Godot .NET games. Source text and translations are JSON files in Git. The `locc` tool checks them, compiles catalogs and generates typed C# accessors.

- **One set of data for both engines.** Works with Unity UGUI and TextMeshPro, and with Godot Label and RichTextLabel.
- **A translation workbench is included.** Studio runs in your local browser for editing, review, import and export. It needs no server.
- **Plurals, gender and parameters live in the text.** Messages use MessageFormat 2 and are checked at compile time.
- **AI translation is optional.** Use your own subscription or API key. Checks, builds and running games never use the network.
- **Renaming keeps bindings.** Scenes and prefabs refer to messages by UUID.

Supported languages are Japanese, English, German, Simplified Chinese, Traditional Chinese and Korean.

## Install

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and either a Unity 6000.3 project or a Godot 4.7 .NET project with one C# project file. Close the game editor and run two commands in the game root.

```sh
dotnet tool install Locc.Cli
dotnet locc setup
```

The second command detects the engine, asks for the source and target languages, and writes the engine adapter, the settings and the data directory. Add `--dry-run` to see the changes first. In scripts, pass the languages with `--source ja --targets en,zh-Hans`.

| Written | Unity | Godot | Commit to Git |
| --- | --- | --- | --- |
| Tool version | `dotnet-tools.json` | `dotnet-tools.json` | Yes |
| Engine adapter | `Packages/com.locc.unity/` | `addons/locc/` | Yes |
| Settings | `LoccSettings.json` | `project.godot`, the game's `.csproj` | Yes |
| Source text and translations | `LocalizationData/` | `LocalizationData/` | Yes |
| Accessors and catalogs | `Assets/LoccGenerated/` | `Generated/`, `catalogs/` | Can be ignored |

`setup` owns the adapter folder and overwrites changes made there.

### Clone and update

```sh
# After a fresh clone, before opening the editor
dotnet tool restore
dotnet locc setup

# To a new version
dotnet tool update Locc.Cli
dotnet locc setup
```

## Your first translation

1. Open the project window. In Unity it is **Tools → Locc → Project**, in Godot **Project → Tools → Locc Project…**.
2. Choose **New Message** and create a message with the key `menu.play` and the source text `開始`. Saving generates the accessors and catalogs.
3. Bind it to a control.
   - **Unity:** add the **Localized Text** component to a Text or TextMeshProUGUI.
   - **Godot:** add a Node under a Label or RichTextLabel and attach `addons/locc/Runtime/LocalizedLabel.cs`.
4. In the Inspector, use the button with the magnifier to choose `menu.play`. You can switch the language, fill in parameters and preview the result below it.
5. Choose **Open in Studio**, enter the translation and choose **Finish translation**.
6. Return to the project window, choose **Generate accessors and catalogs** and reload in the Inspector.

If the window reports that the tool is unavailable, choose **Copy command**, run the command in the game root and choose **Retry**.

## Use it in code

Load a language first, then use the accessors. Make these calls on the main thread.

```csharp
// Unity
await Locc.Uni.LocManager.SetLocaleAsync("en");
label.Bind(Locc.Uni.LocManager.Current, Locc.L.Shop.BuyConfirm(3)); // label is a LocalizedText

// Godot
await GetNode<Locc.Gdt.LocHost>("/root/LocHost").Localizer.LoadAsync("en");
binder.Bind(Locc.L.Shop.BuyConfirm(3)); // binder is a LocalizedLabel
```

Bound controls refresh when the language changes. If loading fails, the previous language stays active.

Other .NET programs can reference `Locc.Runtime` and implement `ICatalogSource` to read the catalogs.

```csharp
using Locc;

var localizer = new Localizer(source);
await localizer.LoadAsync("en");
var typed = localizer.Format(L.Menu.Play());
var dynamic = localizer.Format("shop.buy_confirm", new LocArgs(new LocArg("count", 1234L)));
```

A missing message or a wrong parameter produces a placeholder such as `[menu.play]` and raises the `Localizer.Diagnostic` event.

## Write messages

A message has a key, source text, parameters and a description. Edit it in the engine, in Studio or on the command line, or change the JSON under `LocalizationData/messages/` directly.

```json
{
  "schemaVersion": 1,
  "namespace": "shop",
  "messages": {
    "buy_confirm": {
      "id": "0190b8d2-7c1f-4c57-9a43-5b0f0c0e6a11",
      "text": "{$count}個購入する",
      "desc": "Label of the purchase button",
      "args": { "count": { "type": "int", "examples": [1, 3] } }
    }
  }
}
```

The tool assigns `id`, which stays the same when you rename the message. Parameter types are `string`, `int`, `enum` and `message` for nested messages. An English translation can choose a sentence by count.

```text
.input {$count :integer}
.match $count
one {{Buy {$count} item}}
*   {{Buy {$count} items}}
```

- One variant must consist only of `*`.
- Escape `{`, `}`, `|` and the backslash itself with a backslash.
- Numbers are 64-bit integers. Format decimals, dates and currency yourself and pass them as strings.
- Rich text tags are `{#game:em}…{/game:em}`, `{#game:color value=rare}…{/game:color}`, `{#game:icon name=confirm/}` and `{#game:br/}`. Enable them under `markup` in `loc.json` first.

## Studio

```sh
dotnet locc studio
```

Open the complete address printed in the terminal, and press Ctrl+C to stop. The address contains the credential of this session, so do not share it. Outside a game directory, add `--project DATA_DIRECTORY`.

- **Save and finish:** Save and auto-save only keep a draft. **Finish translation** makes the text final and ready to release.
- **Separate review:** Off by default. If translation and review are separate steps, turn it on in the lower left corner or run `dotnet locc project review on`.
- **Comments:** Shared by translators and reviewers. They are not sent to AI services and do not ship with the game.
- **Candidates:** When a translation already exists, new text from AI or an import becomes a candidate, and a person decides whether to use it.
- **Source changes:** After the source text changes, existing translations are marked as outdated.

### Translators without the game project

Install the .NET 10 SDK, get the data directory and run these commands.

```sh
dotnet tool install --global Locc.Cli
locc studio --project /path/to/LocalizationData
```

Translators without the .NET SDK can use Excel. Export an XLSX workbook from Studio, change only column C of the `Translations` sheet and import the file into the original project.

## Import and export

```sh
dotnet locc export --format xlsx --locale en --out en.xlsx
dotnet locc import --format xlsx --input en.xlsx --dry-run
dotnet locc export --format json --out project.zip
dotnet locc import --format json --input messages.json --dry-run
```

- **XLSX** import accepts only workbooks exported by locc.
- **JSON** import only adds what is missing. If anything conflicts, nothing in the file is imported. Convert existing tables to JSON with a script. `samples/Import/` shows the format. Migrated translations are always drafts that a person has to finish.
- A ZIP of the whole project contains internal comments and approval records. Check what it includes before you share it.

## Build and release

```sh
dotnet locc check
```

`check` applies the `release` rules by default. Every required language needs finished translations that are not outdated. During development, `--profile dev` accepts drafts.

Player builds also apply the `release` rules by default and report an error when they fail. Unity stops the build. Godot cannot stop an export, so discard the exported files when you see a locc error, and check the exit code in CI.

Build machines without an engine can generate the catalogs directly: `locc build --project LocalizationData --profile release --out generated`.

## AI translation

Preview the scope first. Models are called only without `--dry-run`.

```sh
dotnet locc ai translate --provider claude-code --locale en --dry-run
dotnet locc ai check-source --provider codex --dry-run
dotnet locc ai review --provider anthropic --locale en --dry-run   # needs separate review
```

You can also choose the task and service under **AI jobs** in Studio. AI writes only drafts and candidates and never finishes a translation for you.

| Kind | `--provider` | Preparation |
| --- | --- | --- |
| Subscription | `claude-code`, `codex` | Run `claude auth login` or `codex login` first |
| API | `anthropic`, `chatgpt`, `google-ai`, `openrouter` | Set `apiKey` and `model` |
| Custom API | `custom-api` | Set `baseUrl` and `model` of a service compatible with OpenAI Chat Completions. Remote addresses also need `apiKey` |
| Custom command | `custom-cli` | Set the absolute path of a program that reads the prompt from standard input and writes JSON to standard output |

Keep keys in `~/.config/locc/providers.json`, not in the project. Include only the entries you need. `samples/providers.example.json` shows all of them.

```json
{
  "anthropic": { "apiKey": "", "model": "claude-haiku-5-5" },
  "custom-api": { "baseUrl": "http://localhost:11434/v1", "model": "local-model" }
}
```

Requests contain source text, descriptions, terminology, neighboring text and related character notes. List namespaces that must not leave your machine under `ai.confidentialNamespaces` in `loc.json`. You can describe the project in `context/project.md` and the style of each language in files such as `context/style/en.md`. A job makes at most 32 calls by default.

## Commands

`locc --help` lists every command, and `locc message set --help` shows the options of one command. Inside a game directory you can omit `--project`. Every command that writes files supports `--dry-run`. Commands print one JSON result and exit with 0 on success.

| Command | Purpose |
| --- | --- |
| `setup` | Add locc to a game, or update the adapter after updating the tool |
| `studio` | Start the translation workbench |
| `status`, `check`, `build` | Show progress, check whether the project can be released, generate catalogs |
| `import`, `export` | Import and export JSON and XLSX |
| `project init` `review` `format` | Create a project, turn separate review on or off, normalize the files |
| `message get` `add` `set` `move` `sync` | Show, add, change or rename messages, or sync source text from an upstream table |
| `translation edit` `complete` `approve` `reopen` `clear` | Draft, finish, approve, reopen or remove a translation |
| `translation accept` `reject` | Use or discard a candidate |
| `translation resolve` `confirm-context` `keep` | Handle a problem, confirm a changed context, or keep translations when the meaning did not change |
| `ai translate` `review` `check-source` `eval` `clean` | Translate, review, check source text, evaluate a model, clear the cache |

`message set` changes the message immediately. To avoid overwriting someone else's change in a script, save the output of `message get` first and pass it with `--expected`. The command then refuses to write if the message has changed.

This example goes from an empty directory to a release build.

```sh
locc project init --project Demo --source ja --targets en
locc message add menu.play --project Demo --text '開始'
locc translation complete menu.play --project Demo --locale en --text 'Play' --by your-name
locc build --project Demo --profile release --out generated
```

## Contributing and feedback

Read [CONTRIBUTING.md](https://github.com/natsu1211/locc/blob/main/CONTRIBUTING.md) before you send a change. Report security problems privately as described in [SECURITY.md](https://github.com/natsu1211/locc/blob/main/SECURITY.md).

## License

locc is available under the MIT license in `LICENSE.txt`. The included Unicode data uses the Unicode License v3 in `UNICODE-LICENSE.txt`.
