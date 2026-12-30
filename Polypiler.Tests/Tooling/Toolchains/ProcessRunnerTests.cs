using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;
using static Polypiler.Tests.Tooling.Toolchains.ToolchainTesting;

namespace Polypiler.Tests.Tooling.Toolchains;

/// <summary><see cref="ProcessRunner"/> with the fake tool of the fixtures: <c>fake-tool.sh</c>, or <c>fake-tool.cmd</c> on Windows.</summary>
[TestFixture]
public sealed class ProcessRunnerTests {

  private static readonly string _fakeTool = Fixture(OperatingSystem.IsWindows() ? "fake-tool.cmd" : "fake-tool.sh");

  private static ProcessResult Run(TimeSpan timeout, params string[] arguments)
    => new ProcessRunner().Run([_fakeTool, .. arguments], timeout);

  [Test]
  public void StandardOutput_IsCaptured()
    => Assert.That(Run(TimeSpan.FromSeconds(10), "fake 1.2.3"), Is.EqualTo(new ProcessResult(0, "fake 1.2.3" + Environment.NewLine, "", false)));

  [Test]
  public void StandardError_IsCaptured() {
    var result = Run(TimeSpan.FromSeconds(10), "fake 1.2.3", "err");
    Assert.That((result.StandardOutput, result.StandardError.TrimEnd()), Is.EqualTo(("", "fake 1.2.3")));
  }

  [Test]
  public void ExitCode_IsReported() => Assert.That(Run(TimeSpan.FromSeconds(10), "fake", "out", "0", "3").ExitCode, Is.EqualTo(3));

  /// <summary>How long the tool of <see cref="ProcessOutlivingItsTime_IsKilled"/> would run if nothing killed it.</summary>
  private const int OutlivingSeconds = 60;

  /// <summary>
  /// A process that outlives its time is killed and reported. What shows the kill is the order of two
  /// events, not a budget of the machine's speed: the runner returns before the tool could have ended
  /// by itself, which it does only after <see cref="OutlivingSeconds"/>; a kill that failed would wait
  /// for that end.
  /// </summary>
  [Test]
  public void ProcessOutlivingItsTime_IsKilled() {
    var clock = Stopwatch.StartNew();
    var result = Run(TimeSpan.FromMilliseconds(200), "fake 1.2.3", "out", OutlivingSeconds.ToString(CultureInfo.InvariantCulture));
    Assert.That(result, Is.EqualTo(new ProcessResult(-1, "", "", true, ProcessLimit.Wall)));
    Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(OutlivingSeconds)));
  }

  /// <summary>The kill does not depend on an idle machine: 20 runs under twice as many busy threads as processors all pass.</summary>
  [Test, NUnit.Framework.Category("Slow"), NonParallelizable]
  public void ProcessOutlivingItsTime_IsKilled_UnderLoad() {
    using var load = new CpuLoad(CpuLoad.TwiceTheProcessors);
    for (var run = 0; run < 20; ++run)
      this.ProcessOutlivingItsTime_IsKilled();
  }

  /// <summary>A command that computes without end: the shell's own busy loop, or PowerShell's on Windows.</summary>
  private static string[] Busy()
    => OperatingSystem.IsWindows() ? ["powershell", "-NoProfile", "-NonInteractive", "-Command", "while ($true) { }"] : ["sh", "-c", "while :; do :; done"];

  /// <summary>#3786, error path: a process that computes past its processor budget is killed at the CPU limit, long before its wall ceiling.</summary>
  [Test]
  public void ProcessUsingUpItsProcessorTime_IsKilledAtTheCpuLimit() {
    var clock = Stopwatch.StartNew();
    var result = new ProcessRunner().Run(Busy(), TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(OutlivingSeconds));
    Assert.That(result, Is.EqualTo(new ProcessResult(-1, "", "", true, ProcessLimit.Cpu)));
    Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(OutlivingSeconds)));
  }

  /// <summary>#3786, error path: a process that waits without computing is killed at its wall ceiling, the hang guard.</summary>
  [Test]
  public void ProcessHangingWithoutComputing_IsKilledAtTheWallCeiling() {
    var clock = Stopwatch.StartNew();
    var result = new ProcessRunner().Run([_fakeTool, "fake 1.2.3", "out", OutlivingSeconds.ToString(CultureInfo.InvariantCulture)], TimeSpan.FromSeconds(OutlivingSeconds), TimeSpan.FromMilliseconds(400));
    Assert.That(result, Is.EqualTo(new ProcessResult(-1, "", "", true, ProcessLimit.Wall)));
    Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(OutlivingSeconds)));
  }

  /// <summary>#3786, happy path: a process that ends within both limits keeps its output and its exit code, and no limit fired.</summary>
  [Test]
  public void ProcessEndingInTime_UnderABudget_IsReported()
    => Assert.That(new ProcessRunner().Run([_fakeTool, "fake 1.2.3", "out", "0", "3"], TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)),
      Is.EqualTo(new ProcessResult(3, "fake 1.2.3" + Environment.NewLine, "", false)));

  /// <summary>
  /// #3786, boundaries of the loop: the budget reached exactly is the CPU limit, one tick below it waits on; the wall ceiling
  /// reached exactly is the wall limit; a wait is never longer than a sampling interval nor than what is left; a reading after the
  /// process ended waits again.
  /// </summary>
  [Test]
  public void TheWatch_TakesEachLimitAtItsBoundary() {
    var budget = TimeSpan.FromSeconds(1);
    var ceiling = TimeSpan.FromSeconds(4);
    Assert.That(ProcessRunner.Watch(_ => false, () => budget, () => TimeSpan.Zero, budget, ceiling), Is.EqualTo(ProcessLimit.Cpu));
    var now = TimeSpan.Zero;
    var waits = new System.Collections.Generic.List<TimeSpan>();
    Assert.That(ProcessRunner.Watch(wait => { waits.Add(wait); now += wait; return false; }, () => budget - TimeSpan.FromTicks(1), () => now, budget, ceiling), Is.EqualTo(ProcessLimit.Wall));
    Assert.That(now, Is.EqualTo(ceiling));
    Assert.That(waits, Has.All.LessThanOrEqualTo(ProcessRunner.Sampling));
    var readings = new System.Collections.Generic.Queue<TimeSpan?>([null, null]);
    var ended = 0;
    Assert.That(ProcessRunner.Watch(_ => ++ended == 3, () => readings.Dequeue(), () => TimeSpan.Zero, budget, ceiling), Is.EqualTo(ProcessLimit.None));
    Assert.That(ProcessRunner.Watch(_ => true, () => null, () => ceiling, budget, ceiling), Is.EqualTo(ProcessLimit.Wall));
  }

  /// <summary>Error path: the watch and the reading refuse a missing argument; the reading of a process that ended is none where the system keeps no record of it.</summary>
  [Test]
  public void TheWatch_AndTheReading_RefuseNull_AndAnEndedProcessReadsNoneOrItsTime() {
    Assert.That(() => ProcessRunner.Watch(null!, () => null, () => TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero), Throws.ArgumentNullException);
    Assert.That(() => ProcessRunner.Watch(_ => true, null!, () => TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero), Throws.ArgumentNullException);
    Assert.That(() => ProcessRunner.Watch(_ => true, () => null, null!, TimeSpan.Zero, TimeSpan.Zero), Throws.ArgumentNullException);
    Assert.That(() => ProcessRunner.Used(null!), Throws.ArgumentNullException);
    using var ended = Process.Start(new ProcessStartInfo(_fakeTool, "x") { RedirectStandardOutput = true, UseShellExecute = false })!;
    ended.WaitForExit();
    Assert.That(ProcessRunner.Used(ended), Is.Null.Or.GreaterThanOrEqualTo(TimeSpan.Zero));
  }

  /// <summary>#4224, error path: a reading the system refuses is none where the process has ended, and stays an error where it still runs.</summary>
  [Test]
  public void AReadingTheSystemRefuses_IsNoneOnlyForAnEndedProcess() {
    Assert.That(ProcessRunner.Reading(() => throw new Win32Exception(3), () => true), Is.Null);
    Assert.That(() => ProcessRunner.Reading(() => throw new Win32Exception(1), () => false), Throws.InstanceOf<Win32Exception>());
    Assert.That(ProcessRunner.Reading(() => throw new InvalidOperationException(), () => false), Is.Null);
    Assert.That(ProcessRunner.Reading(() => TimeSpan.FromSeconds(2), () => false), Is.EqualTo(TimeSpan.FromSeconds(2)));
    Assert.That(() => ProcessRunner.Reading(null!, () => true), Throws.ArgumentNullException);
    Assert.That(() => ProcessRunner.Reading(() => TimeSpan.Zero, null!), Throws.ArgumentNullException);
  }

  /// <summary>A runner that does not read the processor time - a stand-in of the tests - runs to the wall ceiling alone.</summary>
  [Test]
  public void ARunnerWithoutABudget_RunsToTheWallCeiling() {
    var asked = TimeSpan.Zero;
    IProcessRunner standIn = new Recording(timeout => asked = timeout);
    standIn.Run(["x"], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
    Assert.That(asked, Is.EqualTo(TimeSpan.FromSeconds(4)));
  }

  private sealed class Recording(Action<TimeSpan> record) : IProcessRunner {
    public ProcessResult Run(System.Collections.Generic.IReadOnlyList<string> argv, TimeSpan timeout) {
      record(timeout);
      return new(0, "", "", false);
    }
  }

  [Test]
  public void MissingExecutable_CannotBeStarted()
    => Assert.That(() => new ProcessRunner().Run([Path.Combine(FixtureFolder, "no-such-binary-polypiler")], TimeSpan.FromSeconds(1)), Throws.InstanceOf<Win32Exception>());

}
