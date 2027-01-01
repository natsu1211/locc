using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    // Only this machine's settings can select an executable or supply credentials.
    internal sealed class AiProviderSettings
    {
        private static readonly JsonElement s_empty = JsonSerializer.SerializeToElement(new { });

        private AiProviderSettings(string id, JsonElement section)
        {
            if (id == "custom-api")
            {
                section.Fields("apiKey", "model", "timeoutSeconds", "baseUrl");
                var address = new Uri(section.Text("baseUrl"), UriKind.Absolute);
                if (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback) || address.UserInfo.Length != 0
                    || address.Query.Length != 0 || address.Fragment.Length != 0)
                {
                    throw Invalid(id);
                }
                BaseUrl = address.AbsoluteUri.TrimEnd('/');
                if (BaseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ProjectError("E-AI-CONFIG", "Set the custom-api baseUrl without /chat/completions.");
                }
                if (!address.IsLoopback || section.TryGetProperty("apiKey", out _))
                {
                    ApiKey = ReadKey(id, section);
                }
            }
            else if (ApiProvider.Supports(id))
            {
                section.Fields("apiKey", "model", "timeoutSeconds", "baseUrl");
                ApiKey = ReadKey(id, section);
                if (section.TryGetProperty("baseUrl", out _))
                {
                    // A local proxy may implement the native protocol. Never redirect a named key to another remote host.
                    var address = new Uri(section.Text("baseUrl"), UriKind.Absolute);
                    if (address.Scheme is not ("http" or "https") || !address.IsLoopback || address.UserInfo.Length != 0
                        || address.PathAndQuery != "/" || address.Fragment.Length != 0)
                    {
                        throw Invalid(id);
                    }
                    BaseUrl = address.GetLeftPart(UriPartial.Authority);
                }
            }
            else if (id == "custom-cli")
            {
                section.Fields("executable", "args", "model", "timeoutSeconds");
                Executable = section.Text("executable");
                if (section.TryGetProperty("args", out var args))
                {
                    Arguments = args.EnumerateArray().Select(arg => arg.GetString() ?? throw Invalid(id)).ToArray();
                    if (Arguments.Any(arg => arg.Contains('\0')))
                    {
                        throw Invalid(id);
                    }
                }
            }
            else
            {
                section.Fields("executable", "model", "timeoutSeconds");
                if (section.TryGetProperty("executable", out _))
                {
                    Executable = section.Text("executable");
                }
            }
            if (Executable != null && !Path.IsPathFullyQualified(Executable))
            {
                throw Invalid(id);
            }
            if (section.TryGetProperty("model", out _))
            {
                Model = section.Text("model");
                CheckModel(id, Model);
            }
            var timeout = section.Optional("timeoutSeconds")?.GetInt32() ?? 180;
            if (timeout is < 1 or > 1800)
            {
                throw Invalid(id);
            }
            Timeout = TimeSpan.FromSeconds(timeout);
        }

        internal string? ApiKey { get; }

        internal string? BaseUrl { get; }

        internal string? Executable { get; }

        internal string[] Arguments { get; } = Array.Empty<string>();

        internal string? Model { get; }

        internal TimeSpan Timeout { get; }

        internal static AiProviderSettings Read(string id, string project)
        {
            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var configured = Environment.GetEnvironmentVariable("LOCC_AI_CONFIG");
                var config = configured ?? Path.Combine(home, ".config", "locc", "providers.json");
                if (!Path.IsPathFullyQualified(config) || ProjectPaths.Contains(project, config))
                {
                    throw Invalid(id);
                }
                if (configured == null && !File.Exists(config))
                {
                    return new AiProviderSettings(id, s_empty);
                }
                using var document = JsonDocument.Parse(File.ReadAllBytes(config), new JsonDocumentOptions { AllowDuplicateProperties = false });
                var section = document.RootElement.Optional(id) ?? s_empty;
                return new AiProviderSettings(id, section);
            }
            catch (ProjectError error) when (error.Code == "E-AI-CONFIG")
            {
                throw;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or FormatException or ArgumentException)
            {
                throw Invalid(id);
            }
        }

        private static string ReadKey(string id, JsonElement section)
        {
            var key = section.Text("apiKey");
            if (key.Length == 0 || key.Any(c => c < '!' || c > '~'))
            {
                throw Invalid(id);
            }
            return key;
        }

        internal static void CheckModel(string id, string model)
        {
            if (ApiProvider.Supports(id) && model == "default")
            {
                throw new ProjectError("E-AI-CONFIG", $"Specify a {id} model in providers.json or ai.roles.");
            }
            if (id == "google-ai" && model.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-".Contains(c)))
            {
                throw new ProjectError("E-AI-CONFIG", "Use a Google AI model ID without a path or method.");
            }
            // Some compatible servers use names such as model@quantization and @vendor/model.
            var at = id == "custom-api";
            if (model.Length is 0 or > 128 || !char.IsAsciiLetterOrDigit(model[0]) && !(at && model[0] == '@')
                || model.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-:/+".Contains(c) && !(at && c == '@')))
            {
                throw new ProjectError("E-AI-CONFIG", $"Invalid {id} model name.");
            }
        }

        internal static ProjectError Invalid(string id)
        {
            return new ProjectError("E-AI-CONFIG", $"Check the local {id} settings in providers.json.");
        }
    }
}
