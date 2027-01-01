using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    internal sealed class ApiProvider : LocalAiProvider
    {
        private static readonly Dictionary<string, string> s_origins = new Dictionary<string, string>
        {
            ["chatgpt"] = "https://api.openai.com",
            ["anthropic"] = "https://api.anthropic.com",
            ["google-ai"] = "https://generativelanguage.googleapis.com",
            ["openrouter"] = "https://openrouter.ai"
        };

        private readonly Lazy<AiProviderSettings> _settings;

        internal ApiProvider(string id, string project) : base(id)
        {
            _settings = new Lazy<AiProviderSettings>(() => AiProviderSettings.Read(id, project));
        }

        internal static bool Supports(string id) => id == "custom-api" || s_origins.ContainsKey(id);

        internal override AiProviderSettings Settings => _settings.Value;

        private string Origin => Settings.BaseUrl ?? s_origins[Id];

        /// <inheritdoc/>
        public override string Name => $"{Id}:v1:{Origin}:{Settings.Model}:{Settings.Timeout.Ticks}";

        private ChatDialect Dialect => Id switch
        {
            "openrouter" => ChatDialect.OpenRouter,
            "custom-api" => ChatDialect.Compatible,
            _ => ChatDialect.OpenAi
        };

        /// <inheritdoc/>
        public override async Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
        {
            using var message = Id switch
            {
                "anthropic" => Claude(request),
                "google-ai" => Gemini(request),
                "openrouter" => Chat("/api/v1/chat/completions", request),
                "custom-api" => Chat("/chat/completions", request),
                _ => Chat("/v1/chat/completions", request)
            };
            var response = await AiHttp.SendAsync(message, Settings.Timeout, Parse, cancellationToken).ConfigureAwait(false);
            request.Trace("response", null);
            return response;
        }

        private HttpRequestMessage Chat(string path, AiRequest request)
        {
            return ChatCompletion.Create(new Uri(Origin + path), Settings.ApiKey, request, Dialect);
        }

        private HttpRequestMessage Claude(AiRequest request)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, Origin + "/v1/messages");
            message.Headers.Add("x-api-key", Settings.ApiKey);
            message.Headers.Add("anthropic-version", "2023-06-01");
            message.Content = JsonContent.Create(new
            {
                model = request.Model,
                system = request.Prompt,
                messages = new[] { new { role = "user", content = request.Input } },
                max_tokens = request.MaxOutputTokens
            });
            return message;
        }

        private HttpRequestMessage Gemini(AiRequest request)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, $"{Origin}/v1beta/models/{request.Model}:generateContent");
            message.Headers.Add("x-goog-api-key", Settings.ApiKey);
            message.Content = JsonContent.Create(new
            {
                systemInstruction = new { parts = new[] { new { text = request.Prompt } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = request.Input } } } },
                generationConfig = new { responseMimeType = "application/json", maxOutputTokens = request.MaxOutputTokens }
            });
            return message;
        }

        private AiResponse Parse(JsonElement root)
        {
            return Id switch
            {
                "anthropic" => ParseClaude(root),
                "google-ai" => ParseGemini(root),
                _ => ChatCompletion.Parse(root, Dialect)
            };
        }

        private static AiResponse ParseClaude(JsonElement root)
        {
            if (root.Text("type") != "message" || root.Text("role") != "assistant" || root.Text("stop_reason") != "end_turn")
            {
                throw new JsonException();
            }
            var text = new StringBuilder();
            foreach (var part in root.Field("content", JsonValueKind.Array).EnumerateArray())
            {
                switch (part.Text("type"))
                {
                    case "thinking":
                    case "redacted_thinking":
                        break;
                    case "text":
                        text.Append(part.Text("text"));
                        break;
                    default:
                        throw new JsonException();
                }
            }
            var usage = root.Optional("usage");
            var input = checked(AiResponse.TokenCount(usage, "input_tokens") + (AiResponse.TokenCount(usage, "cache_read_input_tokens") ?? 0)
                + (AiResponse.TokenCount(usage, "cache_creation_input_tokens") ?? 0));
            return new AiResponse(AiReply.Unwrap(text.ToString()), input, AiResponse.TokenCount(usage, "output_tokens"));
        }

        private static AiResponse ParseGemini(JsonElement root)
        {
            var candidates = root.Field("candidates", JsonValueKind.Array);
            if (candidates.GetArrayLength() != 1 || candidates[0].Text("finishReason") != "STOP")
            {
                throw new JsonException();
            }
            var content = candidates[0].Field("content", JsonValueKind.Object);
            var text = new StringBuilder();
            foreach (var part in content.Field("parts", JsonValueKind.Array).EnumerateArray())
            {
                if (!part.Flag("thought"))
                {
                    text.Append(part.Text("text"));
                }
            }
            if (text.Length == 0 || content.Text("role", "model") != "model")
            {
                throw new JsonException();
            }
            var usage = root.Optional("usageMetadata");
            var thoughts = AiResponse.TokenCount(usage, "thoughtsTokenCount") ?? 0;
            var output = checked(AiResponse.TokenCount(usage, "candidatesTokenCount") + thoughts);
            return new AiResponse(text.ToString(), AiResponse.TokenCount(usage, "promptTokenCount"), output)
            {
                MinimumOutputTokens = thoughts
            };
        }
    }
}
