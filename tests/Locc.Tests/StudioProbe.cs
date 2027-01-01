using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    internal sealed class StudioProbe : IDisposable
    {
        private readonly Process _process;

        internal StudioProbe(ProcessStartInfo info)
        {
            _process = Process.Start(info)!;
            var line = _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            var session = line == null ? null : JsonNode.Parse(line);
            if (session?["url"]?.ToString() is not string url)
            {
                if (!_process.HasExited)
                {
                    _process.Kill(true);
                }
                Assert.Fail("Expected a local session URL.");
                throw new InvalidOperationException();
            }
            var address = new Uri(url);
            Assert.That(address.Host, Is.EqualTo("127.0.0.1"));
            Token = address.Fragment[1..];
            Origin = address.GetLeftPart(UriPartial.Authority);
            Client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(Origin) };
            Client.DefaultRequestHeaders.Add("X-Locc-Session", Token);
        }

        internal string Origin { get; }

        internal string Token { get; }

        internal HttpClient Client { get; }

        internal async Task<JsonObject> Get(string path)
        {
            using var response = await Client.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            return JsonNode.Parse(body)!.AsObject();
        }

        internal async Task<JsonObject> Post(string path, object request, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(request) };
            message.Headers.Add("Origin", Origin);
            using var response = await Client.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(expected), body);
            return JsonNode.Parse(body)!.AsObject();
        }

        internal async Task<int> CloseInputAsync()
        {
            _process.StandardInput.Close();
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return _process.ExitCode;
        }

        public void Dispose()
        {
            Client.Dispose();
            if (!_process.HasExited)
            {
                _process.Kill(true);
                _process.WaitForExit();
            }
            _process.Dispose();
        }
    }
}
