namespace KuglerLog.Tests.Support;

public static class Wait
{
    /// <summary>Waits until something is true and fails after a while. Doesn't block the UI thread.</summary>
    public static async Task Until(Func<bool> condition, string what, int seconds = 20)
    {
        long giveUpAt = Environment.TickCount64 + seconds * 1000;
        while (!condition())
        {
            if (Environment.TickCount64 > giveUpAt) throw new TimeoutException($"Still waiting for: {what}");
            await Task.Delay(10);
        }
    }
}
