using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private void ConfigureApi(ApiProbe server, string id, string? model = null, int timeout = 10)
        {
            var service = new JsonObject
            {
                ["baseUrl"] = id == "custom-api" ? server.Origin + "/v1" : server.Origin,
                ["apiKey"] = "PRIVATE-TEST-" + id,
                ["timeoutSeconds"] = timeout
            };
            if (model != null)
            {
                service["model"] = model;
            }
            File.WriteAllText(ProviderFile, new JsonObject { [id] = service }.ToJsonString());
        }

        private static JsonNode ApiReply(string id, string content)
        {
            if (id == "anthropic")
            {
                return JsonSerializer.SerializeToNode(new
                {
                    type = "message",
                    role = "assistant",
                    content = new object[]
                    {
                        new { type = "thinking", thinking = "SECRET-CLI" },
                        new { type = "text", text = content }
                    },
                    stop_reason = "end_turn",
                    usage = new { input_tokens = 15, cache_read_input_tokens = 4, cache_creation_input_tokens = 1, output_tokens = 9 }
                })!;
            }
            if (id == "google-ai")
            {
                var parts = new object[] { new { thought = true, text = "SECRET-CLI" }, new { text = content } };
                return JsonSerializer.SerializeToNode(new
                {
                    candidates = new[] { new { finishReason = "STOP", content = new { role = "model", parts } } },
                    usageMetadata = new { promptTokenCount = 20, candidatesTokenCount = 6, thoughtsTokenCount = 3 }
                })!;
            }
            return JsonSerializer.SerializeToNode(new
            {
                choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content } } },
                usage = new { prompt_tokens = 20, completion_tokens = 9, cost = 0.012m }
            })!;
        }

        [TestCase("chatgpt")]
        [TestCase("custom-api")]
        public async Task ApiProviders_LoopbackRelay_NeverForwardsTrafficThroughTheSystemProxy(string id)
        {
            PrepareAi(false);
            using var relay = new ApiProbe();
            using var proxy = new TcpListener(IPAddress.Loopback, 0);
            proxy.Start();
            ConfigureApi(relay, id);
            var info = LocalInvocation("ai", "translate", "--locale", "en", "--provider", id);
            info.Environment.Remove("NO_PROXY");
            info.Environment.Remove("no_proxy");
            var proxyUrl = "http://127.0.0.1:" + ((IPEndPoint)proxy.LocalEndpoint).Port;
            info.Environment["HTTP_PROXY"] = proxyUrl;
            info.Environment["http_proxy"] = proxyUrl;
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var intended = relay.Next();
            var intercepted = proxy.AcceptTcpClientAsync();
            var target = await Task.WhenAny(intended, intercepted, process.WaitForExitAsync());
            if (target == intercepted)
            {
                using var client = await intercepted;
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n"));
            }
            else if (target == intended)
            {
                ApiProbe.Reply(await intended, ApiReply(id, ValidTranslation));
            }
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(intercepted.IsCompletedSuccessfully, Is.False, "The system proxy received a loopback request.");
            Assert.That(process.ExitCode, Is.Zero, await output);
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
        }

        [Test]
        public async Task ApiProviders_LoopbackAlias_SendsOnlyToCanonicalLocalhost()
        {
            PrepareAi(false);
            using var relay = new ApiProbe("localhost");
            ConfigureApi(relay, "chatgpt");
            File.WriteAllText(ProviderFile, File.ReadAllText(ProviderFile).Replace("localhost", "loopback"));
            var run = RunTool(0, "ai", "translate", "--locale", "en", "--provider", "chatgpt");
            var context = await relay.Next(run);
            var host = context.Request.Headers["Host"];
            ApiProbe.Reply(context, ApiReply("chatgpt", ValidTranslation));
            await run;
            Assert.That(host, Is.EqualTo(new Uri(relay.Origin).Authority));
        }

        [TestCase("translate", "reviewer")]
        [TestCase("review", "translator")]
        public async Task ApiProviders_IncompleteWorkflow_ValidatesFollowUpRolesBeforeSending(string operation, string missing)
        {
            PrepareAi();
            if (operation == "review")
            {
                Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Start", "--by", "fixture");
            }
            using var api = new ApiProbe();
            ConfigureApi(api, "anthropic");
            Change("loc.json", config => config["ai"]!["roles"]!.AsObject().Remove(missing));
            var before = Hash(Path.Combine(_project, MenuFile));
            var run = RunTool(1, "ai", operation, "--provider", "anthropic", "--locale", "en");
            var request = api.Next();
            if (await Task.WhenAny(run, request) == request)
            {
                ApiProbe.Reply(await request, ApiReply("anthropic", operation == "translate" ? ValidTranslation : Revise));
            }
            var result = await run;
            Diagnostic(result, "E-AI-CONFIG");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.Zero);
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [TestCase("chatgpt", "/v1/chat/completions")]
        [TestCase("anthropic", "/v1/messages")]
        [TestCase("google-ai", "/v1beta/models/fixture-1:generateContent")]
        [TestCase("openrouter", "/api/v1/chat/completions")]
        [TestCase("custom-api", "/v1/chat/completions")]
        public async Task ApiProviders_Translation_UsesTheSelectedProtocolAndMetersOnlyTheFinalResult(string id, string path)
        {
            PrepareAi(false);
            using var server = new ApiProbe();
            var model = id == "openrouter" ? "company/fixture-1:free" : "fixture-1";
            ConfigureApi(server, id, model);
            var run = RunTool(0, "ai", "translate", "--provider", id, "--locale", "en", "--output-budget", "31");
            var context = await server.Next(run);
            var body = await ApiProbe.Read(context);
            var headers = context.Request.Headers;
            var method = context.Request.HttpMethod;
            var url = context.Request.RawUrl;
            var length = context.Request.ContentLength64;
            ApiProbe.Reply(context, ApiReply(id, ValidTranslation));
            var result = await run;
            var key = "PRIVATE-TEST-" + id;
            Assert.That(method, Is.EqualTo("POST"));
            Assert.That(url, Is.EqualTo(path));
            Assert.That(headers["Transfer-Encoding"], Is.Null);
            Assert.That(length, Is.GreaterThan(0));
            Assert.That(headers["Authorization"], Is.EqualTo(id is "chatgpt" or "openrouter" or "custom-api" ? "Bearer " + key : null));
            Assert.That(headers["x-api-key"], Is.EqualTo(id == "anthropic" ? key : null));
            Assert.That(headers["x-goog-api-key"], Is.EqualTo(id == "google-ai" ? key : null));
            Assert.That(body.ToJsonString(), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain(TestCatalog.Id));
            Assert.That(body["tools"], Is.Null);
            JsonNode? input;
            if (id == "google-ai")
            {
                Assert.That(body["systemInstruction"]!["parts"]![0]!["text"]!.ToString(), Does.Contain("Translate game"));
                Assert.That(body["generationConfig"]!["responseMimeType"]!.ToString(), Is.EqualTo("application/json"));
                Assert.That(body["generationConfig"]!["maxOutputTokens"]!.GetValue<int>(), Is.EqualTo(31));
                input = body["contents"]![0]!["parts"]![0]!["text"];
            }
            else
            {
                Assert.That(body["model"]!.ToString(), Is.EqualTo(model));
                Assert.That(body[id == "chatgpt" ? "max_completion_tokens" : "max_tokens"]!.GetValue<int>(), Is.EqualTo(31));
                var messages = body["messages"]!.AsArray();
                if (id == "anthropic")
                {
                    Assert.That(headers["anthropic-version"], Is.EqualTo("2023-06-01"));
                    Assert.That(body["system"]!.ToString(), Does.Contain("Translate game"));
                    Assert.That(messages, Has.Count.EqualTo(1));
                }
                else
                {
                    Assert.That(messages[0]!["role"]!.ToString(), Is.EqualTo("system"));
                    Assert.That(body["response_format"]?["type"]!.ToString(), Is.EqualTo(id == "custom-api" ? null : "json_object"));
                    if (id == "custom-api")
                    {
                        Assert.That(body.AsObject().Select(field => field.Key),
                            Is.EquivalentTo(new[] { "model", "messages", "max_tokens" }));
                    }
                    else if (id == "openrouter")
                    {
                        Assert.That(body["provider"]!["require_parameters"]!.GetValue<bool>(), Is.True);
                        Assert.That(body["provider"]!["allow_fallbacks"]!.GetValue<bool>(), Is.False);
                    }
                    else
                    {
                        Assert.That(body["store"]!.GetValue<bool>(), Is.False);
                    }
                }
                Assert.That(messages.Last()!["role"]!.ToString(), Is.EqualTo("user"));
                input = messages.Last()!["content"];
            }
            Assert.That(JsonNode.Parse(input!.ToString())!["items"]![0]!["source"]!.ToString(), Is.EqualTo("開始"));
            var usage = result["run"]!;
            Assert.That(usage["activity"]!["provider"]!.ToString(), Is.EqualTo(id));
            Assert.That(usage["inputTokens"]!.GetValue<int>(), Is.EqualTo(20));
            Assert.That(usage["outputTokens"]!.GetValue<int>(), Is.EqualTo(9));
            Assert.That(usage["costUsd"]?.GetValue<decimal>(), Is.EqualTo(id == "openrouter" ? 0.012m : (decimal?)null));
            Assert.That(Current(ReadFile(MenuFile))["origin"]!.ToString(), Is.EqualTo($"ai:{id}/{model}@t1"));
            foreach (var file in Directory.EnumerateFiles(_project, "*", SearchOption.AllDirectories))
            {
                Assert.That(File.ReadAllText(file), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain("SECRET-CLI")
                    .And.Not.Contain(server.Origin));
            }
        }

        [TestCase("chatgpt")]
        [TestCase("anthropic")]
        [TestCase("google-ai")]
        [TestCase("openrouter")]
        public async Task ApiProviders_MissingKey_AllowsOfflineScopeButNeverUsesTheConfiguredEndpoint(string id)
        {
            PrepareAi(false);
            File.WriteAllText(ProviderFile, "{}");
            await RunTool(0, "ai", "translate", "--locale", "en", "--provider", id, "--dry-run");
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
            Diagnostic(await RunTool(1, "ai", "review", "--locale", "en", "--provider", id), "E-WORKFLOW");
            Diagnostic(await RunTool(1, "ai", "translate", "--locale", "en", "--provider", id), "E-AI-CONFIG");
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [TestCase("chatgpt", "truncated")]
        [TestCase("chatgpt", "refusal")]
        [TestCase("chatgpt", "tool")]
        [TestCase("chatgpt", "role")]
        [TestCase("google-ai", "role")]
        [TestCase("google-ai", "invalid-usage-type")]
        [TestCase("openrouter", "error")]
        [TestCase("anthropic", "tool")]
        [TestCase("anthropic", "truncated")]
        [TestCase("google-ai", "blocked")]
        [TestCase("google-ai", "tool")]
        [TestCase("google-ai", "truncated")]
        [TestCase("google-ai", "over-budget")]
        [TestCase("google-ai", "partial-usage")]
        [TestCase("openrouter", "invalid-usage")]
        public async Task ApiProviders_InvalidReply_DoesNotPersistContentOrProviderDiagnostics(string id, string problem)
        {
            PrepareAi(false);
            using var server = new ApiProbe();
            ConfigureApi(server, id);
            var budget = problem == "over-budget" ? "8" : "31";
            var run = RunTool(1, "ai", "translate", "--provider", id, "--locale", "en", "--max-calls", "1", "--output-budget", budget);
            var context = await server.Next(run);
            var reply = ApiReply(id, ValidTranslation);
            switch (problem)
            {
                case "refusal":
                    reply["choices"]![0]!["message"]!["refusal"] = "SECRET-CLI";
                    break;
                case "role" when id == "chatgpt":
                    reply["choices"]![0]!["message"]!["role"] = "tool";
                    break;
                case "role":
                    reply["candidates"]![0]!["content"]!["role"] = "user";
                    break;
                case "invalid-usage-type":
                    reply["usageMetadata"] = "SECRET-CLI";
                    break;
                case "tool" when id == "chatgpt":
                    reply["choices"]![0]!["message"]!["tool_calls"] = new JsonArray(new JsonObject());
                    break;
                case "truncated" when id == "chatgpt":
                    reply["choices"]![0]!["finish_reason"] = "length";
                    break;
                case "truncated" when id == "anthropic":
                    reply["stop_reason"] = "max_tokens";
                    break;
                case "truncated":
                    reply["candidates"]![0]!["finishReason"] = "MAX_TOKENS";
                    break;
                case "tool" when id == "anthropic":
                    reply["content"]!.AsArray().Add(new JsonObject { ["type"] = "tool_use" });
                    break;
                case "tool":
                    reply["candidates"]![0]!["content"]!["parts"]!.AsArray().Add(new JsonObject { ["functionCall"] = "SECRET-CLI" });
                    break;
                case "partial-usage":
                    reply["usageMetadata"] = new JsonObject { ["thoughtsTokenCount"] = 1024 };
                    break;
                case "blocked":
                    reply = new JsonObject { ["promptFeedback"] = new JsonObject { ["blockReason"] = "SAFETY" } };
                    break;
                case "error":
                    reply["error"] = new JsonObject { ["message"] = "PRIVATE-TEST" };
                    break;
                case "invalid-usage":
                    reply["usage"]!["completion_tokens"] = "SECRET-CLI";
                    break;
            }
            ApiProbe.Reply(context, reply);
            var result = await run;
            Diagnostic(result, problem is "over-budget" or "partial-usage" ? "E-AI-BUDGET" : "E-AI-PROVIDER");
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc/cache/ai")), Is.False);
        }

        [TestCase("chatgpt", "https://untrusted.invalid", "model", "fixture")]
        [TestCase("anthropic", "http://user@127.0.0.1", "model", "fixture")]
        [TestCase("google-ai", "http://127.0.0.1/path", "model", "fixture")]
        [TestCase("google-ai", "http://127.0.0.1", "../model", "fixture")]
        [TestCase("google-ai", "http://127.0.0.1", "slug:method", "fixture")]
        [TestCase("openrouter", "http://127.0.0.1", "model", "PRIVATE-TEST\r\nextra")]
        [TestCase("chatgpt", "http://127.0.0.1", "model", "  ")]
        [TestCase("chatgpt", "http://127.0.0.1", "default", "fixture")]
        public async Task ApiProviders_InvalidConfiguration_FailsBeforeAnyCall(string id, string address, string model, string key)
        {
            PrepareAi(false);
            var section = new JsonObject { ["baseUrl"] = address, ["apiKey"] = key, ["model"] = model };
            File.WriteAllText(ProviderFile, new JsonObject { [id] = section }.ToJsonString());
            var result = await RunTool(1, "ai", "check-source", "--provider", id);
            Diagnostic(result, "E-AI-CONFIG");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.Zero);
        }

        [TestCase(null, "fixture")]
        [TestCase("https://models.example.invalid/v1", null)]
        [TestCase("http://models.example.invalid/v1", "fixture")]
        [TestCase("https://user@models.example.invalid/v1", "fixture")]
        [TestCase("https://models.example.invalid/v1?key=1", "fixture")]
        [TestCase("https://models.example.invalid/v1#part", "fixture")]
        [TestCase("https://models.example.invalid/v1/chat/completions", "fixture")]
        [TestCase("https://models.example.invalid/v1/chat/completions/", "fixture")]
        [TestCase("http://127.0.0.1:1/v1", "bad\r\nkey")]
        [TestCase("http://127.0.0.1:1/v1", "")]
        public async Task CustomApi_InvalidSettings_FailBeforeAnyCall(string? baseUrl, string? key)
        {
            PrepareAi(false);
            var section = new JsonObject { ["model"] = "fixture" };
            if (baseUrl != null)
            {
                section["baseUrl"] = baseUrl;
            }
            if (key != null)
            {
                section["apiKey"] = key;
            }
            File.WriteAllText(ProviderFile, new JsonObject { ["custom-api"] = section }.ToJsonString());
            var result = await RunTool(1, "ai", "check-source", "--provider", "custom-api");
            Diagnostic(result, "E-AI-CONFIG");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.Zero);
        }

        [TestCase("custom-api", "http://127.0.0.1:1/v1/chat/completions", "fixture",
            "Set the custom-api baseUrl without /chat/completions.")]
        [TestCase("custom-api", "http://127.0.0.1:1/v1", "default", "Specify a custom-api model in providers.json or ai.roles.")]
        [TestCase("custom-api", "http://127.0.0.1:1/v1", "bad model", "Invalid custom-api model name.")]
        [TestCase("google-ai", "http://127.0.0.1:1", "models/fixture", "Use a Google AI model ID without a path or method.")]
        public async Task ApiProviders_InvalidSetting_NamesTheSettingToFix(string id, string address, string model, string message)
        {
            PrepareAi(false);
            var section = new JsonObject { ["baseUrl"] = address, ["apiKey"] = "PRIVATE-TEST", ["model"] = model };
            File.WriteAllText(ProviderFile, new JsonObject { [id] = section }.ToJsonString());
            var result = await RunTool(1, "ai", "check-source", "--provider", id);
            Assert.That(Diagnostic(result, "E-AI-CONFIG")["message"]!.ToString(), Is.EqualTo(message));
        }

        [TestCase("qwen2.5-7b-instruct@q4_k_m")]
        [TestCase("@cf/meta/llama-3.1-8b-instruct")]
        public async Task CustomApi_ModelWithAtSign_KeepsTheFullNameInTheRequestAndOrigin(string model)
        {
            PrepareAi(false);
            using var api = new ApiProbe();
            ConfigureApi(api, "custom-api", model);
            var run = RunTool(0, "ai", "translate", "--provider", "custom-api", "--locale", "en", "--max-calls", "1");
            var context = await api.Next(run);
            var body = await ApiProbe.Read(context);
            ApiProbe.Reply(context, ApiReply("custom-api", ValidTranslation));
            await run;
            Assert.That(body["model"]!.ToString(), Is.EqualTo(model));
            Assert.That(Current(ReadFile(MenuFile))["origin"]!.ToString(), Is.EqualTo($"ai:custom-api/{model}@t1"));
            Run(0);
        }

        [Test]
        public async Task CustomApi_DefaultModel_FailsBeforeAnyCall()
        {
            PrepareAi(false);
            using var api = new ApiProbe();
            ConfigureApi(api, "custom-api", "default");
            var result = await RunTool(1, "ai", "check-source", "--provider", "custom-api");
            Diagnostic(result, "E-AI-CONFIG");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.Zero);
        }

        [Test]
        public async Task CustomApi_LocalServerWithoutKey_AcceptsFencedJsonWithoutUsage()
        {
            PrepareAi(false);
            using var api = new ApiProbe();
            var section = new JsonObject { ["baseUrl"] = api.Origin + "/v1/", ["model"] = "local/model:1b" };
            File.WriteAllText(ProviderFile, new JsonObject { ["custom-api"] = section }.ToJsonString());
            var run = RunTool(0, "ai", "translate", "--provider", "custom-api", "--locale", "en", "--output-budget", "4096");
            var context = await api.Next(run);
            var reply = ApiReply("custom-api", "\u0060\u0060\u0060json\n" + ValidTranslation + "\n\u0060\u0060\u0060");
            reply.AsObject().Remove("usage");
            var url = context.Request.RawUrl;
            var authorization = context.Request.Headers["Authorization"];
            ApiProbe.Reply(context, reply);
            var result = await run;
            Assert.That(url, Is.EqualTo("/v1/chat/completions"));
            Assert.That(authorization, Is.Null);
            Assert.That(result["run"]!["outputTokens"]!.GetValue<int>(), Is.Zero);
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
        }

        [TestCase("```json\n")]
        [TestCase("```JSON\r\n")]
        [TestCase("```\n")]
        public async Task ApiProviders_ClaudeFencedJsonAndNullUsage_ValidatesOnlyTheJson(string fence)
        {
            PrepareAi(false);
            using var api = new ApiProbe();
            ConfigureApi(api, "anthropic");
            var run = RunTool(0, "ai", "translate", "--provider", "anthropic", "--locale", "en", "--max-calls", "1");
            var context = await api.Next(run);
            var reply = ApiReply("anthropic", fence + ValidTranslation + "\n```");
            reply["usage"] = null;
            ApiProbe.Reply(context, reply);
            var result = await run;
            Assert.That(result["run"]!["outputTokens"]!.GetValue<int>(), Is.Zero);
            var cache = Directory.GetFiles(Path.Combine(_project, ".loc/cache/ai"), "*.json").Single();
            Assert.That(File.ReadAllText(cache), Is.EqualTo(ValidTranslation));
        }

        [Test]
        public async Task ApiProviders_ProjectRolesAndCaching_SeparateServicesAndDoNotMixStages()
        {
            PrepareAi();
            using var api = new ApiProbe();
            ConfigureApi(api, "anthropic");
            var translate = RunTool(0, "ai", "translate", "--provider", "anthropic", "--locale", "en");
            var draft = await api.Next(translate);
            var body = await ApiProbe.Read(draft);
            Assert.That(body["model"]!.ToString(), Is.EqualTo("writing"));
            ApiProbe.Reply(draft, ApiReply("anthropic", ValidTranslation));
            var review = await api.Next(translate);
            var reviewBody = await ApiProbe.Read(review);
            Assert.That(reviewBody["model"]!.ToString(), Is.EqualTo("checking"));
            ApiProbe.Reply(review, ApiReply("anthropic", ValidReview));
            await translate;
            Assert.That(Current(ReadFile(MenuFile))["by"]!.ToString(), Is.EqualTo("ai:anthropic/checking@r1"));

            foreach (var id in new[] { "anthropic", "chatgpt", "openrouter" })
            {
                ConfigureApi(api, id);
                var run = RunTool(0, "ai", "check-source", "--provider", id);
                var lint = await api.Next(run);
                var request = await ApiProbe.Read(lint);
                Assert.That(request["model"]!.ToString(), Is.EqualTo("reading"));
                ApiProbe.Reply(lint, ApiReply(id, """{"items":[{"n":1,"issues":[]}]}"""));
                await run;
                var cached = await RunTool(0, "ai", "check-source", "--provider", id);
                Assert.That(cached["run"]!["cacheHits"]!.GetValue<int>(), Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ApiProviders_HttpRateLimitAndAuthenticationError_RetriesOnlyTheTemporaryFailure()
        {
            PrepareAi(false);
            using var api = new ApiProbe();
            ConfigureApi(api, "openrouter");
            var run = RunTool(1, "ai", "translate", "--locale", "en", "--provider", "openrouter");
            var error = new JsonObject { ["error"] = "PRIVATE-TEST-DO-NOT-LOG" };
            ApiProbe.Reply(await api.Next(run), error, 429);
            ApiProbe.Reply(await api.Next(run), error, 401);
            var result = await run;
            Diagnostic(result, "E-AI-PROVIDER");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(2));
            var events = result["run"]!["activity"]!["events"]!.AsArray();
            Assert.That(events.Where(e => e!["httpStatus"] != null).Select(e => e!["httpStatus"]!.GetValue<int>()),
                Is.EqualTo(new[] { 429, 401 }));
            var report = Directory.GetFiles(Path.Combine(_project, ".loc/runs"), "*.json").Single();
            Assert.That(File.ReadAllText(report), Does.Not.Contain("PRIVATE-TEST").And.Not.Contain(api.Origin));
        }

        [Test]
        public async Task ApiProviders_RedirectAndTimeout_RespectTheOriginalEndpointAndLocalDeadline()
        {
            PrepareAi(false);
            using var api = new ApiProbe();
            ConfigureApi(api, "google-ai", timeout: 1);
            var first = RunTool(1, "ai", "check-source", "--provider", "google-ai");
            var redirect = await api.Next(first);
            redirect.Response.RedirectLocation = api.Origin + "/untrusted";
            ApiProbe.Reply(redirect, new JsonObject(), 307);
            var result = await first;
            Diagnostic(result, "E-AI-PROVIDER");
            var second = RunTool(1, "ai", "check-source", "--provider", "google-ai");
            var request = await api.Next(second);
            Assert.That(request.Request.RawUrl, Is.EqualTo("/v1beta/models/reading:generateContent"));
            Diagnostic(await second, "E-AI-TIMEOUT");
        }
    }
}
