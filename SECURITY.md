# Security

Only the latest release receives security fixes.

Please do not open a public issue for a vulnerability. On GitHub, open the **Security** tab of this repository
and choose **Report a vulnerability**. Include the version, the steps and the impact. Remove real API keys and
private game text first.

Examples of what to report:

- Another website or local user can read or change a project through Studio.
- An API key or a Studio session address ends up in a log, a report or a project file.
- An imported file, a catalog or a project causes code to run or files outside the project to change.
- `check`, `build` or a running game uses the network.
- Text from a namespace in `ai.confidentialNamespaces` is sent to an AI service.
