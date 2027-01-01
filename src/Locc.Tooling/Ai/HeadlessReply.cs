using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Locc.Tooling
{
    internal static class HeadlessReply
    {
        private static readonly JsonDocumentOptions s_options = new JsonDocumentOptions { AllowDuplicateProperties = false };

        internal static bool ClaudeLogin(string output)
        {
            try
            {
                using var document = JsonDocument.Parse(output, s_options);
                var root = document.RootElement;
                return root.Flag("loggedIn") && root.Text("authMethod") == "claude.ai"
                    && root.Text("apiProvider") == "firstParty";
            }
            catch (Exception error) when (error is JsonException or ProjectError or InvalidOperationException)
            {
                return false;
            }
        }

        internal static AiResponse Parse(string id, string output)
        {
            try
            {
                return id switch
                {
                    "codex" => Codex(output),
                    "claude-code" => Claude(output),
                    "custom-cli" => Result(output, null),
                    _ => throw new JsonException()
                };
            }
            catch (Exception error) when (error is not ProjectError { Code: "E-AI-BUDGET" }
                && error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or OverflowException)
            {
                // CLI errors can contain credentials or echo the request. Never forward the envelope.
                throw new ProjectError("E-AI-CLI", $"{id} did not return a successful final response.");
            }
        }

        private static AiResponse Claude(string output)
        {
            using var document = JsonDocument.Parse(output, s_options);
            var root = document.RootElement;
            if (root.Text("type") != "result" || root.Text("subtype") != "success" || root.Flag("is_error"))
            {
                throw new JsonException();
            }
            return Result(root.Text("result"), root.Optional("usage"));
        }

        private static IEnumerable<JsonElement> Events(string output)
        {
            using var reader = new StringReader(output);
            while (reader.ReadLine() is string line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    using var document = JsonDocument.Parse(line, s_options);
                    yield return document.RootElement;
                }
            }
        }

        private static AiResponse Codex(string output)
        {
            var started = false;
            string? text = null;
            AiResponse? result = null;
            foreach (var row in Events(output))
            {
                if (result != null)
                {
                    throw new JsonException();
                }
                switch (row.Text("type"))
                {
                    case "turn.started":
                        if (started)
                        {
                            throw new JsonException();
                        }
                        started = true;
                        break;
                    case "item.completed":
                        var item = row.Field("item", JsonValueKind.Object);
                        var kind = item.Text("type");
                        if (kind == "agent_message")
                        {
                            text = started ? item.Text("text") : throw new JsonException();
                        }
                        else if (kind is "command_execution" or "mcp_tool_call" or "file_change" or "web_search")
                        {
                            throw new JsonException();
                        }
                        break;
                    case "turn.completed":
                        result = started ? Result(text, row.Optional("usage")) : throw new JsonException();
                        break;
                    case "turn.failed":
                    case "error":
                        throw new JsonException();
                }
            }
            return result ?? throw new JsonException();
        }

        private static AiResponse Result(string? text, JsonElement? usage)
        {
            return new AiResponse(AiReply.Unwrap(text), AiResponse.TokenCount(usage, "input_tokens"),
                AiResponse.TokenCount(usage, "output_tokens"));
        }
    }
}
