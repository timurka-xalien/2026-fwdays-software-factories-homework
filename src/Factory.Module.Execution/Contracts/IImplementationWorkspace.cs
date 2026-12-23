using Factory.Infrastructure.Local;

namespace Factory.Module.Execution.Contracts;

public interface IImplementationWorkspace
{
    Task<string> OpenAsync(LocalRepository repository, Guid taskId, string baseSha, CancellationToken token = default);
    Task<string> ReadHeadAsync(LocalRepository repository, Guid taskId, CancellationToken token = default);
}
