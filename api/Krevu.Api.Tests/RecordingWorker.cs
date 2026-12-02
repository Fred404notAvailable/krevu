using System.Collections.Concurrent;
using Krevu.Api.Services;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>Stands in for the worker's command channel: records every command.</summary>
public sealed class RecordingWorker : IWorkerCommands
{
    public ConcurrentQueue<WorkerCommand> Commands { get; } = new();
    public bool Reachable { get; set; } = true;
    public bool AlwaysReady => true;

    public Task<bool> SendAsync(WorkerCommand command, CancellationToken ct = default)
    {
        if (Reachable) Commands.Enqueue(command);
        return Task.FromResult(Reachable);
    }
}
