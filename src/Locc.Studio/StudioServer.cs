using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Locc.Tooling;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Locc.Studio
{
    /// <summary>Serves a single local project and prints a fresh browser URL after binding to loopback.</summary>
    public static class StudioServer
    {
        /// <summary>Starts the editor. Port zero lets the OS allocate a free local port.</summary>
        public static async Task RunAsync(IStudioCommands commands, int port = 0, bool stopOnInputClose = false)
        {
            var root = commands.Root;
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
                EnvironmentName = Environments.Production
            });
            builder.Configuration.Sources.Clear();
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
                options.SerializerOptions.AllowDuplicateProperties = false;
                options.SerializerOptions.RespectNullableAnnotations = true;
                options.SerializerOptions.PropertyNameCaseInsensitive = false;
            });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server =>
            {
                server.Listen(IPAddress.Loopback, port);
                server.AddServerHeader = false;
                server.Limits.MaxRequestBodySize = WorkbookExchange.MaxWorkbookBytes;
            });
            using var workspace = new WorkspaceSession(commands);
            await using var job = new AiJob(commands, workspace);
            await using var app = builder.Build();
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            app.Use((context, next) => Authorize(context, next, token));
            AddAsset(app, "/", "index.html", "text/html; charset=utf-8");
            AddAsset(app, "/definition.js", "definition.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/app.js", "app.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/autosave.js", "autosave.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/suggestions.js", "suggestions.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/i18n.js", "i18n.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/ui.js", "ui.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/actions.js", "actions.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/exchange.js", "exchange.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/statistics.js", "statistics.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/activity.js", "activity.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/shortcuts.js", "shortcuts.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/layout.js", "layout.js", "text/javascript; charset=utf-8");
            AddAsset(app, "/mark.svg", "mark.svg", "image/svg+xml");
            AddAsset(app, "/styles.css", "styles.css", "text/css; charset=utf-8");

            app.MapGet("/api/version", () => new { version = workspace.Version });
            app.MapGet("/api/page", workspace.Page);
            app.MapGet("/api/message/{id}", workspace.Detail);
            app.MapGet("/api/calibration", workspace.Calibration);
            app.MapPost("/api/preview", workspace.Preview);
            app.MapPost("/api/write", workspace.Write);
            app.MapPost("/api/workflow", workspace.SetWorkflow);
            app.MapGet("/api/source/{id:guid}", workspace.Source);
            app.MapPost("/api/source", workspace.WriteSource);
            app.MapGet("/api/ai", job.Status);
            app.MapGet("/api/ai/activity", (bool? details) => job.Activity(details == true));
            app.MapGet("/api/ai/history", () => new { runs = AiFiles.Recent(root) });
            app.MapGet("/api/ai/source-checks", () => new { runs = AiFiles.SourceChecks(root) });
            app.MapGet("/api/ai/source-checks/{run:guid}", workspace.SourceCheck);
            app.MapPost("/api/ai/source-checks/{run:guid}/confirm", (Guid run, SourceConfirmation request) =>
                new { remaining = commands.ConfirmSourceCheck(run, request.Key, request.Confirmed) });
            app.MapPost("/api/ai/plan", workspace.PlanAsync);
            app.MapPost("/api/ai/start", (ConfirmJob request) => workspace.Start(job, request.Confirmation));
            app.MapPost("/api/ai/cancel", (string? run) => job.Cancel(run)
                ? Results.Ok(new { stopping = true })
                : Results.Conflict(new { diagnostic = new Diagnostic("E-CONFLICT", "This AI job is no longer active.") }));
            app.MapGet("/api/export", (string locale, string? group) =>
                Workbook(WorkbookExchange.Export(root, locale, group), locale));
            app.MapPost("/api/export", (string locale, [FromBody] Guid[] ids) =>
                Workbook(WorkbookExchange.ExportSelection(root, locale, ids), locale));
            app.MapGet("/api/export/files", workspace.ExportFiles);
            app.MapGet("/api/export/json", (string file) =>
                Results.Bytes(ProjectJson.Export(root, file), "application/json", Path.GetFileName(file)));
            app.MapGet("/api/export/zip", () =>
                Results.Bytes(ProjectJson.Export(root), "application/zip", "locc-project.zip"));
            app.MapPost("/api/import", workspace.ImportAsync);
            await app.StartAsync();
            var url = app.Urls.Single() + "/#" + token;
            Console.WriteLine(JsonSerializer.Serialize(new { success = true, url }));
            var shutdown = app.WaitForShutdownAsync();
            if (stopOnInputClose)
            {
                // The editor owns the write end. EOF also covers an unexpected editor exit.
                var closed = Console.OpenStandardInput().CopyToAsync(Stream.Null);
                if (await Task.WhenAny(closed, shutdown) == closed)
                {
                    app.Lifetime.StopApplication();
                }
            }
            await shutdown;
        }

        private static IResult Workbook(byte[] bytes, string locale)
        {
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"locc-{locale}.xlsx");
        }

        private static async Task Authorize(HttpContext context, RequestDelegate next, string token)
        {
            var request = context.Request;
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; object-src 'none'; base-uri 'none'";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers.XContentTypeOptions = "nosniff";
            var host = "127.0.0.1:" + context.Connection.LocalPort;
            var origin = request.Headers.Origin.ToString();
            if (request.Host.Value != host ||
                (origin.Length != 0 || HttpMethods.IsPost(request.Method)) && origin != "http://" + host)
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (request.Path.StartsWithSegments("/api") && request.Headers["X-Locc-Session"].ToString() != token)
            {
                response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            try
            {
                await next(context);
            }
            catch (ProjectError error)
            {
                response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                await response.WriteAsJsonAsync(new { diagnostic = error.Diagnostic });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                response.StatusCode = StatusCodes.Status400BadRequest;
                await response.WriteAsJsonAsync(new { diagnostic = new Diagnostic("E-INPUT", "Check the local project and request data.") });
            }
        }

        private static void AddAsset(WebApplication app, string path, string name, string type)
        {
            using var stream = typeof(StudioServer).Assembly.GetManifestResourceStream("Locc.Studio.Web." + name)!;
            using var data = new MemoryStream();
            stream.CopyTo(data);
            var bytes = data.ToArray();
            app.MapGet(path, () => Results.Bytes(bytes, type));
        }
    }
}
