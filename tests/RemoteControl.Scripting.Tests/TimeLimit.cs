using System.Runtime.ExceptionServices;

namespace RemoteControl.Scripting.Tests;

/// <summary>
/// Fails when work does not come to an end, without failing because the computer is busy: what is measured here takes about a second
/// at most on its own, while a loop that never ends, or work that grows with the square of a million characters, is nowhere near done
/// after half a minute. It is stopped waiting for then, so such a mistake fails the test and does not hang it.
/// </summary>
internal static class TimeLimit
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(30);

    /// <summary>Runs work and fails when it is not done in time.</summary>
    /// <param name="work">The work.</param>
    public static void Run(Action work)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(s_limit), "not done after " + s_limit);
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }
}
