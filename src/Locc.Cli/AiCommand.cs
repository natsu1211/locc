using System;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;

namespace Locc.Cli
{
    internal static class AiCommand
    {
        internal static async Task<AiReport> RunAsync(CommandLine command)
        {
            var options = Parse(command);
            var commands = new ProjectCommands(command.Project);
            var id = command.Get("--provider");
            if (id == null && !options.DryRun)
            {
                throw new UsageException("Choose an AI provider with --provider. Only --dry-run works without one.");
            }
            var provider = id == null ? null : LocalAiProvider.Create(id, commands.Root)
                ?? throw new UsageException("Unknown AI provider. Use claude-code, codex, anthropic, chatgpt, google-ai, openrouter, custom-api or custom-cli.");
            using var stop = new CancellationTokenSource();
            void Cancel(object? sender, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                stop.Cancel();
            }

            Console.CancelKeyPress += Cancel;
            try
            {
                return await commands.RunAiAsync(options, cancellationToken: stop.Token, provider: provider);
            }
            finally
            {
                Console.CancelKeyPress -= Cancel;
            }
        }

        private static AiOptions Parse(CommandLine command)
        {
            // Reports, caches and Studio know the source check under its original name.
            var job = command.Action == "check-source" ? "lint-source" : command.Action;
            var locale = job == "lint-source" ? "" : command.Required("--locale");
            var cache = command.Get("--cache") ?? "on";
            var stage = command.Get("--stage");
            if (cache is not ("on" or "off") || stage is not (null or "draft" or "review"))
            {
                throw new UsageException("Use --stage draft|review and --cache on|off.");
            }
            return new AiOptions(job, locale)
            {
                Only = command.Get("--only"),
                Keys = command.Get("--keys")?.Split(',', StringSplitOptions.TrimEntries) ?? Array.Empty<string>(),
                Slot = command.Get("--slot") ?? "current",
                BatchSize = command.Number("--batch-size") ?? 8,
                Parallelism = command.Number("--parallelism") ?? 1,
                MaxCalls = command.Number("--max-calls") ?? 32,
                OutputBudget = command.Number("--output-budget") ?? 65536,
                UseCache = cache == "on",
                DraftOnly = stage == null ? null : stage == "draft",
                DryRun = command.DryRun
            };
        }
    }
}
