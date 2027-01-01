# Contributing

Bug reports, fixes and translations of the interface are welcome. For a new feature or a change to file
formats, open an issue first so that we can agree on the direction.

## Set up

Install the .NET SDK named in `global.json` and Python 3. Then run the same checks as CI.

```sh
dotnet test
dotnet test -c Release
python3 tools/check-style.py
```

[AGENTS.md](AGENTS.md) describes the layout, the design rules and the C# conventions. They apply to everyone,
with or without a coding agent.

## Engine changes

CI does not run Unity or Godot. If you change `unity/`, `godot/` or `samples/`, run the sample checks for the
engines you have and say in the pull request which ones you ran.

```sh
python3 tools/check-hosts.py unity
python3 tools/check-hosts.py godot
```

The scripts look for the macOS default locations. Set `UNITY_EDITOR` and `GODOT_BIN` for other paths.

Editor code shared by both engines lives in `unity/com.locc.unity`. Edit it there and run
`python3 tools/editor-shared.py`.

## Pull requests

- Keep one topic per pull request.
- Add a test that fails without the change.
- Update both `README.md` and `README.zh-CN.md` when behavior changes.
- Do not include real API keys, private game text or Studio addresses in tests, logs or screenshots.

Contributions are accepted under the [MIT license](LICENSE.txt).
