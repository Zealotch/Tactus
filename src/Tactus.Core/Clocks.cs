using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Tactus.Core;

public interface IUnbiasedClock
{
    TimeSpan GetUnbiasedTime();
}

public sealed partial class Win32UnbiasedClock : IUnbiasedClock
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    public TimeSpan GetUnbiasedTime()
    {
        if (!QueryUnbiasedInterruptTime(out ulong ticks100Ns))
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        return TimeSpan.FromTicks(checked((long)ticks100Ns));
    }
}

public interface ISystemClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : ISystemClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
