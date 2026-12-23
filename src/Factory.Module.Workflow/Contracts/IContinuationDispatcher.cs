namespace Factory.Module.Workflow.Contracts;

public interface IContinuationDispatcher
{
    Task DispatchPendingAsync(CancellationToken token);
}
