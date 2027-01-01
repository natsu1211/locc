using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    // Exercise the CLI's real HTTP stack without involving accounts, DNS or third-party services.
    internal sealed class ApiProbe : IDisposable
    {
        private readonly HttpListener _server = new HttpListener();

        internal ApiProbe(string host = "127.0.0.1")
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Origin = $"http://{host}:{port}";
            _server.Prefixes.Add(Origin + "/");
            _server.Start();
        }

        internal string Origin { get; }

        internal async Task<HttpListenerContext> Next(Task? run = null)
        {
            var incoming = _server.GetContextAsync();
            if (run != null && await Task.WhenAny(run, incoming) == run)
            {
                await run;
                Assert.Fail("CLI finished before sending the expected request.");
            }
            return await incoming.WaitAsync(TimeSpan.FromSeconds(15));
        }

        internal static async Task<JsonNode> Read(HttpListenerContext context)
        {
            using var reader = new StreamReader(context.Request.InputStream);
            return JsonNode.Parse(await reader.ReadToEndAsync())!;
        }

        // On Windows, closing the response also disposes the request. Read its fields first.
        internal static void Reply(HttpListenerContext context, JsonNode body, int status = 200)
        {
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = status;
            context.Response.Close(Encoding.UTF8.GetBytes(body.ToJsonString()), false);
        }

        public void Dispose()
        {
            _server.Close();
        }
    }
}
