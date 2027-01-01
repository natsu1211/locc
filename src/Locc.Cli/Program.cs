using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Locc.Studio;
using Locc.Tooling;

namespace Locc.Cli
{
    internal static class Program
    {
        internal static string ProductVersion => typeof(Program).Assembly.GetName().Version!.ToString(3);

        public static async Task<int> Main(string[] args)
        {
            if (args is ["--locc-ai-worker", _, ..])
            {
                return HeadlessWorker.Run(args);
            }
            try
            {
                if (args is ["--version"])
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { success = true, version = ProductVersion }));
                    return 0;
                }
                if (CommandHelp.Read(args) is string help)
                {
                    Console.Write(help);
                    return 0;
                }
                var command = new CommandLine(args);
                if (command.Name == "tool-info")
                {
                    if (command.Get("--project") != null)
                    {
                        _ = command.Project;
                    }
                    var path = typeof(Program).Assembly.Location;
                    Console.WriteLine(JsonSerializer.Serialize(new { success = true, version = ProductVersion, path }));
                    return 0;
                }
                if (command.Name == "project review")
                {
                    return ProjectReview(command);
                }
                if (command.Name == "message get")
                {
                    var source = new ProjectStore(command.Project).GetSource(command.Key);
                    return Report(0, Array.Empty<Diagnostic>(), operation: new { source });
                }
                if (command.Name == "setup")
                {
                    return Setup(command);
                }
                if (command.Name == "studio")
                {
                    var lifetime = command.Get("--lifetime");
                    if (lifetime is not (null or "stdin"))
                    {
                        throw new UsageException("Expected --lifetime stdin.");
                    }
                    var port = command.Number("--port") ?? 0;
                    if (port > 65535)
                    {
                        throw new UsageException("Expected a port between 0 and 65535.");
                    }
                    await StudioServer.RunAsync(new ProjectCommands(command.Project), port, lifetime == "stdin");
                    return 0;
                }
                if (command.Name == "export")
                {
                    return Export(command);
                }
                if (command.Name == "import")
                {
                    return Import(command);
                }
                if (command.Name.StartsWith("ai ", StringComparison.Ordinal) && command.Name != "ai clean")
                {
                    var run = await AiCommand.RunAsync(command);
                    return Report(run.Success ? 0 : 1, run.Diagnostics, run: run);
                }
                if (command.Name is "check" or "build" or "status")
                {
                    return Build(command);
                }
                return Report(0, Array.Empty<Diagnostic>(), operation: Write(command));
            }
            catch (UsageException error)
            {
                return Failure(2, "E-USAGE", error.Message);
            }
            catch (SetupException error)
            {
                return Failure(1, "E-SETUP", error.Message);
            }
            catch (ProjectError error)
            {
                return Report(1, new[] { error.Diagnostic });
            }
            catch (JsonException error)
            {
                var diagnostic = new Diagnostic("E-SCHEMA", "Invalid JSON.",
                    line: (int)(error.LineNumber ?? 0) + 1, column: (int)(error.BytePositionInLine ?? 0) + 1);
                return Report(1, new[] { diagnostic });
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException)
            {
                return Failure(1, "E-SCHEMA", "Invalid JSON, argument or project data.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Failure(3, "E-OUTPUT", "Unable to read or write the requested files.");
            }
        }

        private static int Setup(CommandLine command)
        {
            if (command.KeyCount != 0 && command.Key is not ("unity" or "godot"))
            {
                throw new UsageException("Expected setup unity or setup godot.");
            }
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += Cancel;
            try
            {
                var game = new GameSetup(command, stop.Token);
                var build = game.Data.Build;
                if (build is { Success: false })
                {
                    return Report(1, build.Diagnostics);
                }
                var files = game.Install(command.DryRun);
                return Report(0, build?.Diagnostics ?? Array.Empty<Diagnostic>(), operation: new
                {
                    command.DryRun,
                    game.Engine,
                    game.Project,
                    version = ProductVersion,
                    files,
                    removed = game.Removed
                });
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return Failure(1, "E-SETUP", "Installation cancelled.");
            }
            catch (Exception error) when (error is JsonException or XmlException or InvalidDataException)
            {
                return Failure(1, "E-SETUP", "Invalid package manifest, settings or project configuration.");
            }
            finally
            {
                Console.CancelKeyPress -= Cancel;
            }

            void Cancel(object? sender, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                stop.Cancel();
            }
        }

        private static int Export(CommandLine command)
        {
            var format = command.Required("--format");
            var output = command.Required("--out");
            if (format == "json")
            {
                command.Only("--format json", "--format", "--out", "--file");
                if (command.Get("--file") == null && !output.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    throw new UsageException("Use --out project.zip for all JSON files or --file PATH for one JSON file.");
                }
            }
            else if (format == "xlsx")
            {
                command.Only("--format xlsx", "--locale", "--format", "--out", "--namespace");
            }
            else
            {
                throw new UsageException("Expected --format json or xlsx.");
            }
            if (File.Exists(output) || Directory.Exists(output))
            {
                return Failure(3, "E-OUTPUT", "Choose a new export filename.");
            }
            var root = command.Project;
            ProjectPaths.CheckOutput(root, output);
            var bytes = format == "json"
                ? ProjectJson.Export(root, command.Get("--file"))
                : WorkbookExchange.Export(root, command.Required("--locale"), command.Get("--namespace"));
            if (!command.DryRun)
            {
                using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                file.Write(bytes.Span);
            }
            return Report(0, Array.Empty<Diagnostic>());
        }

        private static int Import(CommandLine command)
        {
            var format = command.Required("--format");
            if (format is not ("json" or "xlsx"))
            {
                throw new UsageException("Expected --format json or xlsx.");
            }
            var workbook = format == "xlsx";
            if (!workbook)
            {
                command.Only("--format json", "--format", "--input", "--by");
            }
            var by = command.Get("--by") ?? "local";
            var commands = new ProjectCommands(command.Project);
            using var input = File.OpenRead(command.Required("--input"));
            var length = input.Length;
            if (length > (workbook ? WorkbookExchange.MaxWorkbookBytes : ProjectJson.MaxFileBytes))
            {
                return Failure(1, "E-LIMIT", workbook ? "XLSX input exceeds 16 MiB." : "JSON input exceeds 4 MiB.");
            }
            var bytes = new byte[length];
            input.ReadExactly(bytes);
            if (workbook)
            {
                var report = commands.ImportWorkbook(bytes, command.Get("--locale"), by, command.DryRun);
                return Report(report.Success ? 0 : 1, report.Diagnostics, exchange: report);
            }
            var result = commands.ImportJson(bytes, by, command.DryRun);
            return Report(0, Array.Empty<Diagnostic>(), exchange: result);
        }

        private static int Build(CommandLine command)
        {
            var build = command.Name == "build";
            var profile = build ? command.Required("--profile")
                : command.Get("--profile") ?? (command.Name == "check" ? "release" : "dev");
            if (profile is not ("dev" or "release"))
            {
                return Failure(2, "E-UNSUPPORTED-FEATURE", "Unknown profile. Expected dev or release.");
            }
            var output = build ? command.Required("--out") : null;
            if (output != null && command.Get("--staged-accessors") is string staged && ProjectPaths.Contains(output, staged))
            {
                return Failure(1, "E-ACCESSORS", "Keep the compiled L.g.cs outside the compiler output directory.");
            }
            var result = ProjectCompiler.Compile(command.Project, profile, command.Get("--references"));
            if (result.Success && output != null)
            {
                CatalogWriter.Publish(result, output, command.DryRun);
            }
            return Report(result.Success ? 0 : 1, result.Diagnostics, command.Name == "status" ? result.Status : null);
        }

        private static int ProjectReview(CommandLine command)
        {
            var commands = new ProjectCommands(command.Project);
            var mode = command.KeyCount == 0 ? null : command.Key;
            if (mode == null)
            {
                return Report(0, Array.Empty<Diagnostic>(), operation: new { reviewEnabled = commands.Store.GetReviewEnabled() });
            }
            if (mode is not ("on" or "off"))
            {
                throw new UsageException("Expected locc project review on or off.");
            }
            var reviewEnabled = mode == "on";
            var result = commands.SetReviewEnabled(reviewEnabled, command.DryRun);
            return Report(0, Array.Empty<Diagnostic>(), operation: new { reviewEnabled, result.DryRun, result.Files });
        }

        private static StoreResult Write(CommandLine command)
        {
            var commands = new ProjectCommands(command.Project);
            var store = commands.Store;
            var preview = command.DryRun;
            switch (command.Name)
            {
                case "ai clean":
                    return AiFiles.Clean(command.Project, preview);
                case "project init":
                    return Initialize(store, command);
                case "project format":
                    return store.Format(preview);
                case "message add":
                    return SourceCommand.Add(commands, command);
                case "message set":
                    return SourceCommand.Set(commands, command);
                case "message move":
                    return store.Move(command.Key, command.Destination, preview);
                case "message sync":
                    return store.Extract(command.Required("--input"), preview);
                case "translation keep":
                    return store.Keep(command.Key, command.Required("--reason"), command.Required("--by"),
                        command.Get("--locale"), command.Get("--exclude"), command.Get("--from-rev"), preview);
                default:
                    return UpdateTranslation(commands, command);
            }
        }

        private static StoreResult Initialize(ProjectStore store, CommandLine command)
        {
            var source = command.Required("--source");
            var targets = command.Get("--targets")?.Split(',', StringSplitOptions.TrimEntries) ?? Array.Empty<string>();
            return store.Initialize(source, targets.Prepend(source).ToArray(), command.DryRun);
        }

        private static StoreResult UpdateTranslation(ProjectCommands commands, CommandLine command)
        {
            var target = commands.Store.Capture(command.Key, command.Required("--locale"));
            var author = command.Action switch
            {
                "clear" => "",
                "accept" => command.Get("--by") ?? "accepted",
                "reject" => command.Get("--by") ?? "reviewer",
                _ => command.Required("--by")
            };
            var text = command.Get("--text");
            var comment = command.Get("--comment");
            var useCandidate = command.Has("--use-candidate");
            var slot = command.Get("--slot") ?? "current";
            if (useCandidate && slot != "current")
            {
                throw new UsageException("--use-candidate applies to the current translation.");
            }
            if (command.Action == "edit" && !useCandidate && text == null && (comment == null || slot != "current"))
            {
                throw new UsageException("Expected --text or a shared --comment.");
            }
            var issue = command.Number("--issue");
            if (command.Action == "resolve" && issue == null)
            {
                throw new UsageException("Expected --issue.");
            }
            var action = command.Action switch
            {
                "complete" => command.Has("--approve") ? "complete-and-approve" : "complete-translation",
                "clear" => "clear-translation",
                "confirm-context" => "ack-context",
                _ => command.Action
            };
            return commands.Review(target, action, author, slot, text, issue,
                command.Get("--reason"), command.Get("--severity"), command.DryRun, comment, useCandidate)!;
        }

        private static int Failure(int exitCode, string code, string message)
        {
            return Report(exitCode, new[] { new Diagnostic(code, message) });
        }

        private static int Report(int exitCode, IReadOnlyList<Diagnostic> diagnostics,
            ProjectStatus? status = null, object? operation = null, AiReport? run = null, object? exchange = null)
        {
            var result = new { success = exitCode == 0, diagnostics, status, operation, run, exchange };
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            }));
            return exitCode;
        }
    }
}
