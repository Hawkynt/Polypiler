using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Polypiler.Tests.Acceptance.Support;

/// <summary>
/// The runner every acceptance test starts its children with (#3548): both streams drain at once, so a child that
/// fills one pipe first finishes; a child that hangs is killed at its limit and reported with what it wrote. The
/// child is the test probe, <c>polypiler-probe</c>, which every platform runs with the .NET host of the test.
/// </summary>
[TestFixture]
[Layer("core")]
[Category("EndToEnd")]
public sealed class ChildProcessTests {

  /// <summary>The .NET host: the one the test run names for its children, else the one on the path.</summary>
  private static string Host => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";

  private static ProcessStartInfo Probe(params string[] arguments) {
    var start = new ProcessStartInfo(Host) { WorkingDirectory = AppContext.BaseDirectory, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
    start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "polypiler-probe.dll"));
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    return start;
  }

  private static ChildRun Run(TimeSpan limit, params string[] arguments) => ChildProcess.Start(Probe(arguments), limit);

  private static ChildRun Run(params string[] arguments) => Run(TimeSpan.FromSeconds(60), arguments);

  /// <summary>The stall the runner removes: stdout read to its end first never ends while the child waits on a full stderr pipe.</summary>
  [Test]
  public void ReadingStdoutToTheEndFirst_OfAChildThatFillsStderr_Stalls() {
    var start = Probe("spew", "1048576", "stderr");
    start.RedirectStandardOutput = true;
    start.RedirectStandardError = true;
    using var process = Process.Start(start)!;
    var stdout = Task.Run(process.StandardOutput.ReadToEnd);
    var ended = stdout.Wait(TimeSpan.FromSeconds(5));
    process.Kill(entireProcessTree: true);
    process.WaitForExit();
    Assert.That(ended, Is.False, "the child wrote a mebibyte to stderr, which nobody read, and still finished");
  }

  /// <summary>Given a child that writes past the pipe buffer to stderr while stdout stays open, when it runs, then it finishes with the stream whole.</summary>
  [TestCase(4095)]
  [TestCase(4096)]
  [TestCase(4097)]
  [TestCase(65535)]
  [TestCase(65536)]
  [TestCase(65537)]
  [TestCase(1 << 20)]
  public void AChildThatFillsStderr_Finishes(int size) {
    var run = Run("spew", size.ToString(System.Globalization.CultureInfo.InvariantCulture), "stderr");
    Assert.That((run.TimedOut, run.ExitCode, run.Stdout, run.Stderr.Length, run.StdoutOpen, run.StderrOpen), Is.EqualTo((false, 0, "", size, false, false)), run.Report());
  }

  /// <summary>Given a child that writes past the pipe buffer to both streams in turns, when it runs, then both arrive whole.</summary>
  [Test]
  public void AChildThatFillsBothStreamsInTurns_Finishes() {
    var run = Run("spew", "1048576", "both");
    Assert.That((run.TimedOut, run.StdoutBytes.Length, run.StderrBytes.Length), Is.EqualTo((false, 1 << 20, 1 << 20)), run.Report());
  }

  /// <summary>Given a child that never exits, when its limit runs out, then it is killed and reported with what it wrote.</summary>
  [Test]
  public void AChildThatHangs_TimesOutWithItsPartialOutput() {
    var run = Run(TimeSpan.FromSeconds(3), "stall", "7");
    Assert.That((run.TimedOut, run.ExitCode, run.Stdout, run.Stderr), Is.EqualTo((true, -1, "xxxxxxx", "xxxxxxx")), run.Report());
    Assert.That(run.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3)).And.LessThan(TimeSpan.FromSeconds(30)));
    Assert.That(run.FirstOutput, Is.Not.Null.And.LessThan(run.Elapsed));
    Assert.That(run.Report(), Does.Contain("timed out at its limit of 3000 ms").And.Contain("stdout (closed, 7 bytes): 'xxxxxxx'").And.Contain("stderr (closed, 7 bytes): 'xxxxxxx'"));
  }

  /// <summary>Given a child that hangs, when the asserting run is used, then the test fails with the run's report.</summary>
  [Test]
  public void TheAssertingRun_OfAChildThatHangs_FailsWithTheReport() {
    var failure = Assert.Throws<AssertionException>(() => ChildProcess.Run(Probe("stall", "3"), TimeSpan.FromSeconds(2)));
    Assert.That(failure!.Message, Does.Contain("timed out").And.Contain("'xxx'"));
  }

  /// <summary>Given a child that exits but leaves a child of its own holding stdout, when the limit runs out, then the run reports the stream as open.</summary>
  [Test]
  public void AGrandchildThatHoldsStdout_IsReportedAsAnOpenStream() {
    var run = Run(TimeSpan.FromSeconds(1), "spawn", "1", "detach");
    Assert.That((run.TimedOut, run.ExitCode, run.StdoutOpen), Is.EqualTo((true, 0, true)), run.Report());
    Assert.That(run.Report(), Does.Contain("stdout (still open, 0 bytes)"));
  }

  /// <summary>Given no input, when a child reads standard input to its end, then it reads an empty stream at once instead of waiting.</summary>
  [Test]
  public void StandardInput_IsEmptyByDefault() {
    var run = Run(TimeSpan.FromSeconds(30), "echo");
    Assert.That((run.TimedOut, run.ExitCode, run.StdoutBytes.Length), Is.EqualTo((false, 0, 0)), run.Report());
  }

  /// <summary>Given input outside ASCII, when a child copies standard input, then it arrives whole in the start info's encodings.</summary>
  [Test]
  public void StandardInput_HoldsTheGivenInput() {
    var start = Probe("echo");
    start.StandardInputEncoding = new UTF8Encoding(false);
    var run = ChildProcess.Run(start, TimeSpan.FromSeconds(30), "abc \u00e9\u20ac\n");
    Assert.That((run.Stdout, run.StdoutBytes), Is.EqualTo(("abc \u00e9\u20ac\n", Encoding.UTF8.GetBytes("abc \u00e9\u20ac\n"))), run.Report());
  }

  /// <summary>Given a child that exits with a status, when it runs, then the status is the exit code.</summary>
  [Test]
  public void TheExitCode_IsTheChildsStatus() {
    var run = Run("exit", "3");
    Assert.That((run.TimedOut, run.ExitCode, run.Result), Is.EqualTo((false, 3, new CommandResult(3, "", ""))));
    Assert.That(run.Report(), Does.Contain("exited with 3"));
  }

  /// <summary>Given a silent child, when it runs, then no first output is logged; given a writer, its first output comes within the run.</summary>
  [Test]
  public void TheFirstOutput_IsTimed() {
    var silent = Run("sleep", "10");
    Assert.That((silent.FirstOutput, silent.StdoutBytes.Length), Is.EqualTo(((TimeSpan?)null, 0)));
    Assert.That(silent.Timing, Does.EndWith("first output none"));
    var writer = Run("spew", "10");
    Assert.That(writer.FirstOutput, Is.Not.Null.And.LessThanOrEqualTo(writer.Elapsed));
    Assert.That(writer.Timing, Does.Match(@"polypiler-probe\.dll spew 10: ran \d+ ms, first output after \d+ ms$"));
  }

  /// <summary>Given a long stream, when a run is reported, then the report quotes only its end.</summary>
  [Test]
  public void TheReport_QuotesTheEndOfALongStream() {
    var run = Run("spew", (ChildRun.Quoted + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
    Assert.That(run.Report(), Does.Contain($"closed, {ChildRun.Quoted + 1} bytes): '...{new string('x', ChildRun.Quoted)}'"));
    var exact = Run("spew", ChildRun.Quoted.ToString(System.Globalization.CultureInfo.InvariantCulture));
    Assert.That(exact.Report(), Does.Contain($"closed, {ChildRun.Quoted} bytes): '{new string('x', ChildRun.Quoted)}'"));
  }

  /// <summary>Given an executable that does not exist, when it is run, then the start fails as Process.Start fails.</summary>
  [Test]
  public void AMissingExecutable_FailsToStart()
    => Assert.Throws<System.ComponentModel.Win32Exception>(() => ChildProcess.Run("polypiler-no-such-executable", Path.GetTempPath()));

}
