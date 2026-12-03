using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>
/// The CPU time of the calling thread, the measure of a parser's cost on a loaded machine: the wall clock
/// counts the other processes, the process's CPU time the other threads. On Linux it is
/// <c>clock_gettime(CLOCK_THREAD_CPUTIME_ID)</c>; elsewhere the process's CPU time stands in.
/// </summary>
internal static class ThreadCpu {

  private const int ThreadCpuClock = 3;

  [StructLayout(LayoutKind.Sequential)]
  private struct TimeSpec {

    public long Seconds;

    public long Nanoseconds;

  }

  [DllImport("libc", EntryPoint = "clock_gettime")]
  private static extern int ClockGetTime(int clock, out TimeSpec time);

  /// <summary>The CPU time the calling thread has used, in milliseconds.</summary>
  public static double Milliseconds() {
    if (OperatingSystem.IsLinux() && ClockGetTime(ThreadCpuClock, out var time) == 0)
      return time.Seconds * 1000.0 + time.Nanoseconds / 1_000_000.0;

    using var process = Process.GetCurrentProcess();
    return process.TotalProcessorTime.TotalMilliseconds;
  }

}
