using System;
using System.Collections.Generic;

namespace Locc.Tooling
{
    /// <summary>Tracks one run from confirmation to completion, including time spent before the first reply.</summary>
    public sealed class AiRunLog
    {
        private const int Capacity = 200;

        private readonly Queue<AiLogEntry> _entries = new Queue<AiLogEntry>();
        private readonly AiActivity _start;
        private readonly HashSet<string> _completed = new HashSet<string>(StringComparer.Ordinal);
        private int _omitted;
        private int _failed;
        private DateTimeOffset? _endedAt;
        private string _status = "running";

        /// <summary>Starts an operation with a known provider and scope.</summary>
        public AiRunLog(AiOptions options, string provider, int total)
        {
            _start = new AiActivity
            {
                Id = Guid.NewGuid().ToString("N"),
                Operation = options.Operation,
                Locale = options.Locale,
                Provider = provider,
                Total = total,
                StartedAt = DateTimeOffset.UtcNow,
                Status = _status
            };
            Record("started");
        }

        internal object Gate { get; } = new object();

        /// <summary>Locc identifier used to match a cancellation request to the displayed run.</summary>
        public string Id => _start.Id;

        internal AiReport? Report { get; set; }

        internal void Record(string kind, string? key = null, string? role = null, int count = 0, int attempt = 0,
            string? code = null, int? httpStatus = null, int? exitCode = null, string? slot = null)
        {
            lock (Gate)
            {
                if (_entries.Count == Capacity)
                {
                    _entries.Dequeue();
                    _omitted++;
                }
                _entries.Enqueue(new AiLogEntry
                {
                    Kind = kind,
                    Key = key,
                    Slot = slot,
                    Role = role,
                    Count = count,
                    Attempt = attempt,
                    Code = code,
                    HttpStatus = httpStatus,
                    ExitCode = exitCode
                });
            }
        }

        internal void Outcome(AiResult item, bool final, string? code)
        {
            lock (Gate)
            {
                if (final)
                {
                    _completed.Add(item.Key);
                    if (item.Status is "failed" or "different")
                    {
                        _failed++;
                    }
                }
                Record(item.Status, item.Key, code: code, slot: item.Slot);
            }
        }

        internal void End(AiReport report)
        {
            Finish(report.Cancelled ? "cancelled" : report.Success ? "completed" : "failed");
        }

        /// <summary>Records a failure outside the batch loop, such as a changed input snapshot.</summary>
        public void Fail(string code) => Finish("failed", code);

        private void Finish(string status, string? code = null)
        {
            lock (Gate)
            {
                if (_status == "failed")
                {
                    return;
                }
                _status = status;
                Record(status, code: code);
                _endedAt = DateTimeOffset.UtcNow;
            }
        }

        /// <summary>Returns a consistent copy for polling or the local report.</summary>
        public AiActivity Snapshot(bool details)
        {
            lock (Gate)
            {
                return _start with
                {
                    Status = _status,
                    EndedAt = _endedAt,
                    Completed = _completed.Count,
                    Failed = _failed,
                    Calls = Report?.Calls ?? 0,
                    CacheHits = Report?.CacheHits ?? 0,
                    InputTokens = Report?.InputTokens ?? 0,
                    OutputTokens = Report?.OutputTokens ?? 0,
                    CostUsd = Report?.CostUsd,
                    Omitted = _omitted,
                    Events = details ? _entries.ToArray() : null
                };
            }
        }
    }
}
