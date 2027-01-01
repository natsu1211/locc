using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Builds and reads non-streaming Chat Completions messages.</summary>
    internal static class ChatCompletion
    {
        internal static HttpRequestMessage Create(Uri endpoint, string? key, AiRequest request, ChatDialect dialect)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
            if (!string.IsNullOrWhiteSpace(key))
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            var messages = new[]
            {
                new { role = "system", content = request.Prompt },
                new { role = "user", content = request.Input }
            };
            var format = new { type = "json_object" };
            if (dialect == ChatDialect.Compatible)
            {
                // Compatible servers disagree on response_format and max_completion_tokens.
                message.Content = JsonContent.Create(new { model = request.Model, messages, max_tokens = request.MaxOutputTokens });
            }
            else if (dialect == ChatDialect.OpenRouter)
            {
                message.Content = JsonContent.Create(new
                {
                    model = request.Model,
                    messages,
                    response_format = format,
                    max_tokens = request.MaxOutputTokens,
                    provider = new { require_parameters = true, allow_fallbacks = false }
                });
            }
            else
            {
                message.Content = JsonContent.Create(new
                {
                    model = request.Model,
                    messages,
                    response_format = format,
                    max_completion_tokens = request.MaxOutputTokens,
                    store = false
                });
            }
            return message;
        }

        internal static AiResponse Parse(JsonElement root, ChatDialect dialect)
        {
            var choices = root.Field("choices", JsonValueKind.Array);
            if (choices.GetArrayLength() != 1 || choices[0].Text("finish_reason") != "stop")
            {
                throw new ProjectError("E-AI-PROVIDER", "Expected one complete model response.");
            }
            var message = choices[0].Field("message", JsonValueKind.Object);
            if (message.Text("role", "assistant") != "assistant" || message.Optional("refusal") is { ValueKind: JsonValueKind.String }
                || message.Optional("tool_calls") is { ValueKind: JsonValueKind.Array } calls && calls.GetArrayLength() != 0)
            {
                throw new JsonException();
            }
            var usage = root.Optional("usage");
            decimal? cost = null;
            if (dialect == ChatDialect.OpenRouter && usage is { ValueKind: JsonValueKind.Object } counts
                && counts.Optional("cost") is { ValueKind: not JsonValueKind.Null } charge)
            {
                cost = charge.GetDecimal();
            }
            var content = message.Text("content");
            if (dialect == ChatDialect.Compatible)
            {
                content = AiReply.Unwrap(content);
            }
            return new AiResponse(content, AiResponse.TokenCount(usage, "prompt_tokens"),
                AiResponse.TokenCount(usage, "completion_tokens"), cost);
        }
    }
}
