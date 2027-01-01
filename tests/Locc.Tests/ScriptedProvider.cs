using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;

namespace Locc.Tests
{
    internal sealed class ScriptedProvider : IAiProvider
    {
        private readonly Func<AiRequest, CancellationToken, Task<AiResponse>> _respond;

        internal ScriptedProvider(Func<AiRequest, string> respond)
            : this((request, _) => Task.FromResult(new AiResponse(respond(request), 15, 6, 0.01m)))
        {
        }

        internal ScriptedProvider(Func<AiRequest, CancellationToken, Task<AiResponse>> respond)
        {
            _respond = respond;
        }

        public string Name => "local-fixture";

        internal ConcurrentQueue<AiRequest> Requests { get; } = new ConcurrentQueue<AiRequest>();

        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            return _respond(request, cancellationToken);
        }
    }
}
