using System.Threading;
using System.Threading.Tasks;

namespace Locc.Tooling
{
    /// <summary>Supplies structured data without access to project files or editing tools.</summary>
    public interface IAiProvider
    {
        /// <summary>Nonsecret service identity used to separate response caches.</summary>
        string Name { get; }

        /// <summary>Sends one request, leaving validation and retries to the pipeline.</summary>
        Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken);
    }
}
