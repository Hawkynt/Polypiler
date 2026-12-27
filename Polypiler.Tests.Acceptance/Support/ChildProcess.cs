using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Polypiler.Tests.Acceptance.Support;

/// <summary>What a child process did: how it ended, what it wrote to each stream and when it first wrote anything.</summary>
/// <param name="Command">The command line, for reports.</param>
/// <param name="ExitCode">The exit code; -1 when the process outlived its time and was killed.</param>
/// <param name="StdoutBytes">The bytes written to standard output.</param>
/// <param name="StderrBytes">The bytes written to standard error.</param>
/// <param name="Stdout">Standard output, decoded as the start info asks or as the process would decode it.</param>
/// <param name="Stderr">Standard error, decoded the same way.</param>
/// <param name="TimedOut">Whether the process, or a stream a child of it held open, outlived the limit.</param>
/// <param name="Limit">The time the process was given.</param>
/// <param name="Elapsed">How long the run took, from the start to the end of both streams or to the kill.</param>
/// <param name="FirstOutput">When the first byte arrived on either stream; null when nothing came.</param>
/// <param name="StdoutOpen">Whether standard output was still open when the run ended.</param>
/// <param name="StderrOpen">Whether standard error was still open when the run ended.</param>
public sealed record ChildRun(string Command, int ExitCode, byte[] StdoutBytes, byte[] StderrBytes, string Stdout, string Stderr, bool TimedOut, TimeSpan Limit, TimeSpan Elapsed,
  TimeSpan? FirstOutput, bool StdoutOpen, bool StderrOpen) {

  /// <summary>How much of a stream a report quotes, from its end.</summary>
  public const int Quoted = 4000;

  /// <summary>The run as a command result: its exit code and both streams.</summary>
  public CommandResult Result => new(this.ExitCode, this.Stdout, this.Stderr);

  /// <summary>The run's timing line: how long it ran and when its first output came.</summary>
  public string Timing => $"{this.Command}: ran {(long)this.Elapsed.TotalMilliseconds} ms, first output {(this.FirstOutput is { } first ? $"after {(long)first.TotalMilliseconds} ms" : "none")}";

  /// <summary>What a timed-out run reports: the timing, the limit, the state of each stream and its last characters.</summary>
  public string Report() =>
    $"{this.Timing}; {(this.TimedOut ? $"timed out at its limit of {(long)this.Limit.TotalMilliseconds} ms" : $"exited with {this.ExitCode}")}\n"
    + Stream("stdout", this.Stdout, this.StdoutBytes.Length, this.StdoutOpen) + "\n" + Stream("stderr", this.Stderr, this.StderrBytes.Length, this.StderrOpen);

  private static string Stream(string name, string text, int bytes, bool open)
    => $"{name} ({(open ? "still open" : "closed")}, {bytes} bytes): '{(text.Length > Quoted ? "..." + text[^Quoted..] : text)}'";

}

/// <summary>
/// Runs a child process for a test without the deadlock of reading one stream to its end before the other: a
/// child that fills the pipe of the stream nobody reads blocks, and the test with it, until its own timeout. Both
/// streams drain at once, standard input is empty unless the test gives one, and a child that outlives its time is
/// killed with its whole tree and reported with what it wrote so far.
/// </summary>
public static class ChildProcess {

  /// <summary>The limit of a run that names none: generous, since it only turns a hang into a report.</summary>
  public static readonly TimeSpan DefaultLimit = TimeSpan.FromMinutes(10);

  /// <summary>How long the streams may stay open after the process exited or was killed, when the limit has run out.</summary>
  public static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

  /// <summary>Runs a command line and fails the test when it outlives its limit.</summary>
  /// <param name="executable">The executable.</param>
  /// <param name="workingDirectory">The directory it runs in.</param>
  /// <param name="arguments">Its arguments, passed as they are.</param>
  /// <returns>The run.</returns>
  public static ChildRun Run(string executable, string workingDirectory, params string[] arguments) {
    var start = new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    return Run(start);
  }

  /// <summary>Runs a process and fails the test with the run's report when it outlives its limit.</summary>
  /// <param name="start">What to start; the streams are redirected and the shell is not used, whatever it says.</param>
  /// <param name="limit">How long it may run; <see cref="DefaultLimit"/> when null.</param>
  /// <param name="input">What standard input holds; empty when null.</param>
  /// <returns>The run.</returns>
  /// <exception cref="Win32Exception">The executable cannot be started.</exception>
  public static ChildRun Run(ProcessStartInfo start, TimeSpan? limit = null, string? input = null) {
    var run = Start(start, limit, input);
    if (run.TimedOut)
      Assert.Fail(run.Report());
    return run;
  }

  /// <summary>Runs a process to its end or to its limit, whichever comes first; a run past its limit is killed with its tree.</summary>
  /// <param name="start">What to start; the streams are redirected and the shell is not used, whatever it says.</param>
  /// <param name="limit">How long it may run; <see cref="DefaultLimit"/> when null.</param>
  /// <param name="input">What standard input holds; empty when null.</param>
  /// <returns>The run, timed out or not.</returns>
  /// <exception cref="Win32Exception">The executable cannot be started.</exception>
  public static ChildRun Start(ProcessStartInfo start, TimeSpan? limit = null, string? input = null) {
    var time = limit ?? DefaultLimit;
    start.UseShellExecute = false;
    start.RedirectStandardInput = true;
    start.RedirectStandardOutput = true;
    start.RedirectStandardError = true;
    IEnumerable<string> arguments = start.ArgumentList.Count > 0 ? start.ArgumentList : [start.Arguments];
    var command = string.Join(' ', arguments.Prepend(start.FileName).Where(part => part.Length > 0));
    var clock = Stopwatch.StartNew();
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"{command} did not start");
    var first = new FirstByte(clock);
    var stdout = new Drain(process.StandardOutput, first);
    var stderr = new Drain(process.StandardError, first);
    _ = Feed(process.StandardInput, input);

    var exited = process.WaitForExit(time);
    if (!exited) {
      try {
        process.Kill(entireProcessTree: true);
      } catch (InvalidOperationException) {
        // it exited between the wait and the kill
      } catch (Win32Exception) {
        // a process of the tree could not be killed; the report shows the streams it holds open
      }
      process.WaitForExit(Grace);
    }

    var rest = time - clock.Elapsed;
    Task.WaitAll([stdout.Done, stderr.Done], exited && rest > Grace ? rest : Grace);
    var elapsed = clock.Elapsed;
    var (outBytes, outOpen) = stdout.Snapshot();
    var (errBytes, errOpen) = stderr.Snapshot();
    var timedOut = !exited || outOpen || errOpen;
    return new(command, exited && process.HasExited ? process.ExitCode : -1, outBytes, errBytes, Decode(outBytes, stdout.Encoding), Decode(errBytes, stderr.Encoding), timedOut, time, elapsed,
      first.At, outOpen, errOpen);
  }

  /// <summary>Writes standard input and closes it; a child that exits without reading it leaves the rest unwritten.</summary>
  private static async Task Feed(StreamWriter writer, string? input) {
    try {
      if (input is not null)
        await writer.WriteAsync(input);
      writer.Close();
    } catch (IOException) {
      // the child closed its end
    } catch (ObjectDisposedException) {
      // the run ended first
    }
  }

  /// <summary>Decodes a stream's bytes as the process's own reader would: in its encoding, a byte order mark taken off.</summary>
  private static string Decode(byte[] bytes, Encoding encoding) {
    using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
    return reader.ReadToEnd();
  }

  /// <summary>When the first byte of output arrived on either stream.</summary>
  private sealed class FirstByte(Stopwatch clock) {

    private long _ticks = -1;

    /// <summary>The time of the first byte; null before it.</summary>
    public TimeSpan? At => Interlocked.Read(ref this._ticks) is var ticks and >= 0 ? TimeSpan.FromTicks(ticks) : null;

    /// <summary>Notes that output arrived, if none had before.</summary>
    public void Arrived() => Interlocked.CompareExchange(ref this._ticks, clock.Elapsed.Ticks, -1);

  }

  /// <summary>Reads one stream to its end in the background, keeping what arrived so far for a report.</summary>
  private sealed class Drain {

    private readonly MemoryStream _buffer = new();

    private readonly Lock _lock = new();

    public Drain(StreamReader reader, FirstByte first) {
      this.Encoding = reader.CurrentEncoding;
      this.Done = this.Read(reader.BaseStream, first);
    }

    /// <summary>The encoding the stream is decoded in.</summary>
    public Encoding Encoding { get; }

    /// <summary>Completes at the end of the stream.</summary>
    public Task Done { get; }

    /// <summary>The bytes so far and whether the stream is still open.</summary>
    public (byte[] Bytes, bool Open) Snapshot() {
      lock (this._lock)
        return (this._buffer.ToArray(), !this.Done.IsCompleted);
    }

    private async Task Read(Stream stream, FirstByte first) {
      var chunk = new byte[16384];
      try {
        int count;
        while ((count = await stream.ReadAsync(chunk).ConfigureAwait(false)) > 0) {
          first.Arrived();
          lock (this._lock)
            this._buffer.Write(chunk, 0, count);
        }
      } catch (IOException) {
        // the pipe broke when the process was killed
      } catch (ObjectDisposedException) {
        // the run ended with the stream still open
      } catch (OperationCanceledException) {
        // the same, where the platform cancels the pending read
      }
    }

  }

}
