using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;

namespace Locc.Studio
{
    internal sealed class AiJob : IAsyncDisposable
    {
        private readonly object _gate = new object();
        private readonly IStudioCommands _commands;
        private readonly WorkspaceSession _session;
        private Task _work = Task.CompletedTask;
        private CancellationTokenSource? _stop;
        private AiReport? _report;
        private Diagnostic? _error;
        private string? _provider;
        private AiRunLog? _log;

        internal AiJob(IStudioCommands commands, WorkspaceSession session)
        {
            _commands = commands;
            _session = session;
        }

        internal bool Start(AiOptions options, string version, LocalAiProvider provider)
        {
            lock (_gate)
            {
                if (!_work.IsCompleted)
                {
                    return false;
                }
                _stop?.Dispose();
                _stop = new CancellationTokenSource();
                _report = null;
                _error = null;
                _provider = provider.Id;
                _log = new AiRunLog(options, _provider, options.Keys.Length);
                _work = Task.Run(() => RunAsync(options, version, provider, _log, _stop.Token));
                return true;
            }
        }

        private async Task RunAsync(AiOptions options, string version, LocalAiProvider provider, AiRunLog log, CancellationToken token)
        {
            try
            {
                var report = await _commands.RunAiAsync(options, Progress, token, version, provider, log);
                Progress(report);
            }
            catch (ProjectError error)
            {
                Fail(error.Diagnostic);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                Fail(new Diagnostic("E-INPUT", "Unable to read or update the local AI files."));
            }
            finally
            {
                _session.Invalidate();
            }
        }

        private void Fail(Diagnostic error)
        {
            lock (_gate)
            {
                _error = error;
                _log!.Fail(error.Code);
            }
        }

        internal object Activity(bool details)
        {
            lock (_gate)
            {
                return new { running = !_work.IsCompleted, activity = _log?.Snapshot(details) };
            }
        }

        private void Progress(AiReport report)
        {
            lock (_gate)
            {
                _report = report;
            }
        }

        internal object Status()
        {
            lock (_gate)
            {
                return new
                {
                    running = !_work.IsCompleted,
                    report = _report,
                    diagnostic = _error,
                    provider = _provider,
                    providers = _session.Providers()
                };
            }
        }

        internal bool Cancel(string? run = null)
        {
            lock (_gate)
            {
                if (run != null && run != _log?.Id)
                {
                    return false;
                }
                _stop?.Cancel();
                return true;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Cancel();
            await _work;
            _stop?.Dispose();
        }
    }
}
