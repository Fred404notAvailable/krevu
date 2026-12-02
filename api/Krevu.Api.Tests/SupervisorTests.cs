using System.Diagnostics;
using Krevu.Api.Worker;

namespace Krevu.Api.Tests;

/// <summary>Step 2: the worker supervisor starts, restarts and contains the worker.</summary>
public class SupervisorTests
{
    private static KrevuFactory WithStandIn() => new(new()
    {
        ["Krevu:Worker:Enabled"] = "true",
        ["Krevu:Worker:Python"] = KrevuFactory.Python,
        ["Krevu:Worker:Args:0"] = Path.Combine(AppContext.BaseDirectory, "standin_worker.py"),
        ["Krevu:Worker:WorkingDir"] = AppContext.BaseDirectory,
        ["Krevu:Worker:MaxBackoffSeconds"] = "1",
    });

    private static async Task WaitFor(Func<bool> condition, string what, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task StartsTheWorkerAndStartsItAgainWhenItDies()
    {
        using var f = WithStandIn();
        f.CreateClient();   // starts the host
        var link = f.Service<WorkerLink>();
        await WaitFor(() => link.State == WorkerState.Running, "the first launch");
        Assert.Equal(1, link.Launches);
        var exited = 0;
        link.Exited += _ => Interlocked.Increment(ref exited);
        var firstPid = link.ProcessId!.Value;

        f.Service<WorkerSupervisor>().KillWorkerForTest();
        await WaitFor(() => link.Launches == 2 && link.State == WorkerState.Running, "the restart");
        Assert.Equal(1, exited);
        Assert.NotEqual(firstPid, link.ProcessId);

        var health = await f.CreateClient().GetStringAsync("/health");
        Assert.Contains("\"worker\":\"running\"", health);
        Assert.Contains("\"status\":\"ok\"", health);
    }

    [Fact]
    public async Task TheWorkerEndsWithTheApi()
    {
        Process worker;
        var f = WithStandIn();
        try
        {
            f.CreateClient();
            var link = f.Service<WorkerLink>();
            await Wait.Until(() => link.State == WorkerState.Running && link.ProcessId is not null, "the worker to be ready", f);
            // Hold the process itself, so its exit is observed even if the ID is reused.
            worker = Process.GetProcessById(link.ProcessId!.Value);
        }
        catch
        {
            f.Dispose();
            throw;
        }
        f.Dispose();   // stops the API
        using var exited = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await worker.WaitForExitAsync(exited.Token); }
        catch (OperationCanceledException) { Assert.Fail($"The worker (pid {worker.Id}) still runs 60 s after the API stopped.{Environment.NewLine}{Wait.WorkerOutput(f)}"); }
        Assert.True(worker.HasExited);
    }

    [Fact]
    public async Task TheTokenIsNewOnEveryLaunchAndNeverLogged()
    {
        using var f = WithStandIn();
        f.CreateClient();
        var link = f.Service<WorkerLink>();
        await WaitFor(() => link.State == WorkerState.Running, "the worker");
        var first = link.Token!;
        Assert.True(link.Accepts("Bearer " + first));
        Assert.False(link.Accepts("Bearer " + first + "x"));
        Assert.False(link.Accepts(first));
        f.Service<WorkerSupervisor>().KillWorkerForTest();
        await WaitFor(() => link.Launches == 2 && link.State == WorkerState.Running, "the restart");
        Assert.NotEqual(first, link.Token);
        Assert.False(link.Accepts("Bearer " + first));
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(first) || l.Contains(link.Token!));
    }

}
