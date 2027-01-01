using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    internal static class AiHttp
    {
        private static readonly HttpClient s_remote = CreateClient(useProxy: true);

        private static readonly HttpClient s_local = CreateClient(useProxy: false);

        private static HttpClient CreateClient(bool useProxy)
        {
            return new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = useProxy
            })
            {
                Timeout = Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = ProjectSnapshot.MaxFileBytes
            };
        }

        internal static async Task<AiResponse> SendAsync(HttpRequestMessage message, TimeSpan timeout,
            Func<JsonElement, AiResponse> parse, CancellationToken cancellation)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(timeout);
            try
            {
                // An HTTP proxy must never receive the credentials or content of an explicit loopback call.
                var client = message.RequestUri!.IsLoopback ? s_local : s_remote;
                // Some compatible servers reject chunked requests, so the body needs a known length.
                await message.Content!.LoadIntoBufferAsync(limit.Token).ConfigureAwait(false);
                using var response = await client.SendAsync(message, limit.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var bytes = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var root = document.RootElement;
                if (root.Optional("error") is { ValueKind: not JsonValueKind.Null })
                {
                    throw new JsonException();
                }
                return parse(root);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new ProjectError("E-AI-TIMEOUT", "The API did not respond before the local timeout.");
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException
                or ProjectError { Code: "E-SCHEMA" })
            {
                // Response bodies, field names and service errors may echo credentials or message text.
                throw new ProjectError("E-AI-PROVIDER", "Expected one complete text response with valid usage.");
            }
        }
    }
}
