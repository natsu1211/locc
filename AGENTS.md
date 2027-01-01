# locc

An offline game localization toolchain. Authors edit JSON and MessageFormat 2 text in Git,
the CLI checks and compiles it, and Unity or Godot loads the result through a shared runtime.

## Layout

| Path | Contents |
| --- | --- |
| `src/Locc.Runtime` | netstandard2.1 library that games ship. Loads catalogs and formats messages |
| `src/Locc.Tooling` | MF2 parser, project files, validation, compiler, code generation, AI jobs, XLSX and JSON exchange |
| `src/Locc.Studio` | Local web workbench. `Web/` is plain JavaScript without a build step |
| `src/Locc.Cli` | The `locc` tool. `Setup/` installs the adapter into a game |
| `unity/com.locc.unity`, `godot/addons/locc` | Engine adapters. The CLI package carries both |
| `spec` | Test data and contracts read by tests: JSON schema, Unicode vectors, public API snapshots |
| `samples` | Sample data, both sample games and import examples |
| `tools` | Generators and checks |

## Documents

- Track only the documents that readers of the repository need. `README.md` and `README.zh-CN.md` are for users
  and say the same thing, so change both. `CONTRIBUTING.md` and `SECURITY.md` are for contributors. This file is
  for agents. Write everything a user needs in the README.
- Design notes, plans and validation records stay local in `docs/` and `spec/**/*.md`, which Git ignores.
  Read them when they exist, but never link to them or depend on them from tracked files.
- Commit verified changes in cohesive increments. Do not push or publish unless requested.

## Design rules

- Files in Git are the only source of truth. There is no server or database.
- A message keeps its UUID when its key changes. Scenes, prefabs and translations refer to the UUID.
- Translations record the source revision and context they were written for. Release builds accept only
  approved, current text for required languages. Project settings cannot lower that gate.
- AI and imports never approve text and never overwrite human work. They write drafts or candidates.
- The CLI and Studio share one write path that compares expected contents before writing.
- `setup` owns the adapter folder. The tool and adapter versions must match. The editors resolve the
  project tool once with `dotnet tool run locc -- tool-info` and then start that DLL directly.
- Only explicit `locc ai` commands use the network.
- `CommandSpec.All` in `src/Locc.Cli` defines every command. Parsing, validation and `--help` all read it.

## C# conventions

The settings in `.editorconfig` also apply to tests, samples and generated C#.

- Under `src/` and `tests/`, use the same `Locc.<Component>` name for
  each project directory and its `.csproj` stem, e.g. `src/Locc.Cli/Locc.Cli.csproj`.
  Keep the CLI executable named `locc`.
- Use UTF-8 with BOM, four spaces, Allman braces and one statement per line.
  Always brace control flow, including guards. Leave a blank line between members.
- Write explicit using directives outside the namespace, with System first.
  Use block namespaces in shared code, tooling, tests and Unity. Godot scripts
  use file-scoped namespaces. Use `Locc`, `Locc.Tooling`, `Locc.Cli`,
  `Locc.Uni` and `Locc.Gdt` to keep engine namespaces unambiguous.
- Use PascalCase for types, members, constants and local functions, camelCase for
  locals and parameters, `_camelCase` for private instance fields and
  `s_camelCase` for private static fields. Prefer `var` for initialized locals.
- Use ordinary constructors and named fields for state. Prefer small, named
  methods with explicit control flow. Reserve expression bodies for trivial
  properties and forwarding methods. Split independent types into their own files.
- Validate input at the boundary that owns it. Trust established contracts
  inside the code. Avoid redundant guards, speculative fallbacks and catch-all
  handling that hides failures.
- Write public API XML docs, code comments, diagnostics, logs and test names in
  English. Explain non-obvious constraints and trade-offs. Name NUnit tests `Operation_Scenario_Outcome`
  or `Operation_Outcome` and assert observable behavior with `Assert.That`.
- Keep third-party notices with the relevant data or code. Do not copy
  another project's copyright header into original locc sources.
- Save Unity asset metadata alongside authored assets and Godot script UIDs
  alongside their scripts. Keep generated host copies and catalogs out of Git.

## Boundaries and checks

- Runtime targets netstandard2.1 and C# 9. Keep engine APIs, I/O, reflection,
  MF2 parsing and external packages out of it. Pass catalog bytes through
  `ICatalogSource`. Keep build and check offline and deterministic.
- `spec/*-api.txt` are the public API snapshots of the runtime, both adapters and the generated accessors.
  Update them together with any public change. From 1.0.0 a breaking change needs a new major version.
- Run `dotnet build`, `dotnet test`, `dotnet test -c Release` and
  `python3 tools/check-style.py`.
  Update tests and the README with each behavior change. Report editor,
  exported player, IL2CPP and NativeAOT results separately.
- Validate locked data with `python3 tools/import-vectors.py` and
  `python3 tools/cldr-gen/generate.py --check`. Generate the sample artifacts
  before opening either host or building NativeSmoke. Use local temporary
  projects to exercise editing and approval. Do not mark the sample drafts approved.
- Shared editor code lives in the Unity adapter. After changing it run `python3 tools/editor-shared.py`.
  After changing labels in `tools/editor-labels.py`, run that script.

| Check | Covers | Needs |
| --- | --- | --- |
| `tools/check-hosts.py [native\|unity\|godot]` | Sample games in the editors, exported players, NativeAOT | Close the sample projects first |
| `tools/check-nuget.py FEED VERSION` | Contents of both packages and a .NET consumer | Packed feed |
| `tools/check-install.py FEED VERSION` | Install, clone, update and downgrade in temporary games | Packed feed, Godot packages in the NuGet cache |
| `tools/check-install.py ... --players both --cross` | Real editors and players from the packed feed | Unity 6000.3.23f1, Godot 4.7.2 .NET |
| `tools/check-studio.cjs` | Studio in a real browser | Release build, Chrome, `playwright-core` on `NODE_PATH` |

Set `UNITY_EDITOR` and `GODOT_BIN` when the engines are not in their default locations. Create a feed
with `dotnet pack src/Locc.Runtime -c Release -o FEED` and the same command for `src/Locc.Cli`.

## Release

`.github/workflows/ci.yml` tests pull requests on Linux, Windows and macOS and checks Studio in Chrome. It does not
run Unity or Godot.

Set the version in `Directory.Build.props`, `unity/com.locc.unity/package.json` and
`godot/addons/locc/plugin.cfg`, then run `python3 tools/editor-shared.py`. Pushing a new `vX.Y.Z` tag starts
`.github/workflows/publish-nuget.yml`, which tests, packs and uploads to nuget.org. It needs a nuget.org
trusted publishing policy for this repository and workflow file, and the `NUGET_USER` secret with the
nuget.org user name. A manual run only builds the packages. Published versions cannot be replaced.
