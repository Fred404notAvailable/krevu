namespace Krevu.Api.Tests;

/// <summary>
/// Waiting for something the test can observe, never for a fixed time. When the wait
/// runs out, the failure says what was awaited and shows the worker's own output and
/// anything else the test can tell about the state it was in.
/// </summary>
public static class Wait
{
    public static async Task Until(Func<Task<bool>> condition, string what, KrevuFactory? f = null, Func<Task<string>>? state = null, int seconds = 60)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException(await Report(what, seconds, f, state));
            await Task.Delay(25);
        }
    }

    public static Task Until(Func<bool> condition, string what, KrevuFactory? f = null, Func<Task<string>>? state = null, int seconds = 60) =>
        Until(() => Task.FromResult(condition()), what, f, state, seconds);

    /// <summary>The worker's stdout and stderr lines, as the supervisor logged them.</summary>
    public static string WorkerOutput(KrevuFactory f) =>
        string.Join("\n", f.Logs.Lines.Where(l => l.Contains("Worker", StringComparison.Ordinal) || l.Contains("worker:", StringComparison.Ordinal)).TakeLast(80));

    private static async Task<string> Report(string what, int seconds, KrevuFactory? f, Func<Task<string>>? state)
    {
        var text = $"Timed out after {seconds} s waiting for {what}.";
        if (state is not null)
        {
            try { text += "\n--- state ---\n" + await state(); }
            catch (Exception e) { text += "\n--- state unavailable: " + e.Message; }
        }
        if (f is not null) text += "\n--- worker output ---\n" + WorkerOutput(f);
        return text;
    }
}
