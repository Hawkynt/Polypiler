using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Polypiler.Backends.Testing;

/// <summary>What one cscript run gave: its exit code, its two streams, and whether it ran out of time.</summary>
/// <param name="ExitCode">The exit code, or <c>-1</c> when the run timed out.</param>
/// <param name="Stdout">What the script wrote to standard output.</param>
/// <param name="Stderr">What cscript wrote to standard error.</param>
/// <param name="TimedOut">Whether the run was stopped at the timeout.</param>
internal sealed record CScriptRun(int ExitCode, string Stdout, string Stderr, bool TimedOut);

/// <summary>
/// Starts every cscript run of the tests: <c>cscript.exe</c> on Windows, Wine's cscript elsewhere.
/// Wine keeps the user locale in its prefix and takes it from the locale of the process that starts
/// it, so runs under two locales that share one prefix change each other's number and boolean text
/// (#1801). Each locale therefore gets a prefix of its own under the temporary folder, made once
/// behind a lock that holds across test processes, and every run names its locale: en-US unless a
/// test asks for another.
/// </summary>
internal static class CScriptHost {
  /// <summary>The locale a run uses unless it names another: the one the VBScript frontend reads numbers in.</summary>
  public const string DefaultLocale = "en_US.UTF-8";

  /// <summary>
  /// Wine without its debugger: a crash then ends the run at once with its message, where
  /// <c>winedbg --auto</c> would hold it until the timeout. A prefix whose AeDebug key names no debugger
  /// still starts it, so the debugger itself is switched off.
  /// </summary>
  internal const string NoDebugger = "winedbg.exe=d";

  /// <summary>How long a run may take before it is stopped and reported as a timeout.</summary>
  public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

  private static readonly Lock _gate = new();
  private static readonly HashSet<string> _ready = [];

  /// <summary>The Wine prefix of a locale: one folder per locale under the temporary folder.</summary>
  public static string PrefixOf(string locale) {
    ArgumentException.ThrowIfNullOrWhiteSpace(locale);
    var name = string.Concat(Array.ConvertAll(locale.ToCharArray(), c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-'));
    return Path.Combine(Path.GetTempPath(), "polypiler-wine", name);
  }

  /// <summary>
  /// The start of a cscript run of <paramref name="scriptPath"/> with both streams redirected. Under
  /// Wine it sets the locale and that locale's prefix, which is made first if it is not there yet.
  /// </summary>
  public static ProcessStartInfo StartInfo(string scriptPath, string? locale = null) {
    var start = Configure(scriptPath, locale ?? DefaultLocale, OperatingSystem.IsWindows());
    if (!OperatingSystem.IsWindows())
      EnsurePrefix(start.Environment["WINEPREFIX"]!, locale ?? DefaultLocale);
    return start;
  }

  /// <summary>The start of a run as <see cref="StartInfo"/> makes it, for Windows or for Wine, without making a prefix.</summary>
  internal static ProcessStartInfo Configure(string scriptPath, string locale, bool windows) {
    var start = new ProcessStartInfo(windows ? "cscript.exe" : "wine", windows ? $"//Nologo \"{scriptPath}\"" : $"cscript //Nologo \"{scriptPath}\"") {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false
    };
    if (!windows) {
      start.Environment["WINEDEBUG"] = "-all";
      start.Environment["WINEDLLOVERRIDES"] = NoDebugger;
      start.Environment["LC_ALL"] = locale;
      start.Environment["WINEPREFIX"] = PrefixOf(locale);
    }

    return start;
  }

  /// <summary>
  /// Runs <paramref name="scriptPath"/> under cscript and waits at most <paramref name="timeout"/>; a run
  /// that takes longer is stopped and comes back with <see cref="CScriptRun.TimedOut"/> set. Wine's
  /// cscript now and then crashes at one place whatever the script (#1801); a run it crashed is run
  /// once more, and a second crash is what comes back.
  /// </summary>
  public static CScriptRun Run(string scriptPath, string? locale = null, TimeSpan? timeout = null) {
    var run = Once(scriptPath, locale, timeout ?? DefaultTimeout);
    if (!Crashed(run))
      return run;
    NUnit.Framework.TestContext.Progress.WriteLine($"Wine's cscript crashed running {scriptPath}; it runs once more.");
    return Once(scriptPath, locale, timeout ?? DefaultTimeout);
  }

  /// <summary>Whether Wine crashed under the script: a fault of the host, not anything the script did.</summary>
  internal static bool Crashed(CScriptRun run) => (run.Stdout + run.Stderr).Contains("wine: Unhandled", StringComparison.Ordinal);

  private static CScriptRun Once(string scriptPath, string? locale, TimeSpan timeout) {
    using var process = Process.Start(StartInfo(scriptPath, locale))!;
    return Finish(process, timeout);
  }

  /// <summary>
  /// cscript's exit code and its output and errors, one line each, for a script written from
  /// <paramref name="source"/> with CRLF lines; ignored where no cscript runs, failed where it runs out of
  /// time. Wine's graphics notes (<c>pci id</c>, <c>MESA</c>) are dropped, and so are empty lines unless
  /// <paramref name="keepEmpty"/> keeps those before the last line.
  /// </summary>
  public static (int Exit, string Output) Lines(string source, string name, bool keepEmpty = false) {
    var path = Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid():N}.vbs");
    File.WriteAllText(path, source.Replace("\n", "\r\n", StringComparison.Ordinal));
    try {
      CScriptRun? run;
      try {
        run = Run(path);
      } catch (System.ComponentModel.Win32Exception) {
        run = null;
      }

      if (run is null)
        NUnit.Framework.Assert.Ignore("No cscript runs on this host.");
      if (run!.TimedOut)
        NUnit.Framework.Assert.Fail(TimeoutMessage(run, source));
      var output = (run.Stdout + run.Stderr).Replace("\r\n", "\n", StringComparison.Ordinal);
      var lines = (keepEmpty ? output.TrimEnd('\n') : output).Split('\n')
        .Where(text => (keepEmpty || text.Length > 0) && !Regex.IsMatch(text, "pci id|MESA"));
      return (run.ExitCode, string.Join("\n", lines));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>
  /// Why a run ran out of time, with what it wrote; a Wine crash, which ends at once without the
  /// debugger, is named as one should something hold it all the same.
  /// </summary>
  public static string TimeoutMessage(CScriptRun run, string script) {
    var output = run.Stdout + run.Stderr;
    var cause = Crashed(run) ? "Wine crashed and its debugger held the run" : "cscript did not end";
    return $"{cause}; stopped after {DefaultTimeout.TotalSeconds:0} s.\nOUTPUT:\n{output}\nSCRIPT:\n{script}";
  }

  /// <summary>Waits for a started process with redirected streams; one that outlasts <paramref name="timeout"/> is killed.</summary>
  /// <remarks>
  /// Each stream is read on a thread of its own. A process Wine starts beside the script, such as the
  /// wineserver of a new prefix, may keep the write end of a stream open after the script has ended, so
  /// once it ends the streams get a short while to close and are then taken as read so far.
  /// </remarks>
  internal static CScriptRun Finish(Process process, TimeSpan timeout) {
    var stdout = new Drain(process.StandardOutput);
    var stderr = new Drain(process.StandardError);
    var timedOut = !process.WaitForExit(timeout);
    if (timedOut)
      process.Kill(entireProcessTree: true);
    process.WaitForExit(timeout);
    var drained = TimeSpan.FromSeconds(5);
    return new(timedOut ? -1 : process.ExitCode, stdout.Text(drained), stderr.Text(drained), timedOut);
  }

  /// <summary>A stream read to its end on a background thread; its text so far can be taken at any time.</summary>
  private sealed class Drain {
    private readonly System.Text.StringBuilder _text = new();
    private readonly Thread _reader;

    public Drain(StreamReader stream) {
      this._reader = new Thread(() => {
        var buffer = new char[4096];
        try {
          int read;
          while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            lock (this._text)
              this._text.Append(buffer, 0, read);
        } catch (IOException) {
          // The stream was closed under the reader: what came before it stands.
        } catch (ObjectDisposedException) {
          // As above.
        }
      }) { IsBackground = true };
      this._reader.Start();
    }

    /// <summary>The text once the stream ends, or what was read when <paramref name="wait"/> runs out.</summary>
    public string Text(TimeSpan wait) {
      this._reader.Join(wait);
      lock (this._text)
        return this._text.ToString();
    }
  }

  /// <summary>Makes the prefix of a locale once: within this process behind a lock, across processes behind a lock file.</summary>
  private static void EnsurePrefix(string prefix, string locale) {
    lock (_gate) {
      if (_ready.Contains(prefix))
        return;
      Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
      using (Exclusive(prefix + ".lock")) {
        var marker = Path.Combine(prefix, ".polypiler-ready");
        if (!File.Exists(marker)) {
          if (!Shell("wineboot --init", prefix, locale, TimeSpan.FromMinutes(5)))
            return;
          File.WriteAllText(marker, locale);
        }

        // A server started here, with no stream of a test to hold, outlives the gaps between runs; a
        // wine that started one itself would hand it the streams of its run (see Finish).
        Shell("wineserver -p 30", prefix, locale, TimeSpan.FromMinutes(1));
      }

      _ready.Add(prefix);
    }
  }

  /// <summary>
  /// Runs a Wine tool for a prefix with its streams on <c>/dev/null</c>, so a server it leaves behind
  /// holds none of ours; <see langword="false"/> where no shell or Wine runs.
  /// </summary>
  private static bool Shell(string command, string prefix, string locale, TimeSpan timeout) {
    var start = new ProcessStartInfo("sh", ["-c", command + " </dev/null >/dev/null 2>&1"]) { UseShellExecute = false };
    start.Environment["WINEDEBUG"] = "-all";
    start.Environment["WINEDLLOVERRIDES"] = NoDebugger;
    start.Environment["LC_ALL"] = locale;
    start.Environment["WINEPREFIX"] = prefix;
    Process? process;
    try {
      process = Process.Start(start);
    } catch (System.ComponentModel.Win32Exception) {
      // No shell: the run that follows fails to start Wine the same way and the caller reports it.
      return false;
    }

    using (process) {
      if (!process!.WaitForExit(timeout)) {
        process.Kill(entireProcessTree: true);
        throw new InvalidOperationException($"{command} did not end within {timeout.TotalSeconds:0} s for the prefix {prefix}.");
      }

      if (process.ExitCode is not 0 and not 127 && command.StartsWith("wineboot", StringComparison.Ordinal))
        throw new InvalidOperationException($"{command} could not make the prefix {prefix} (exit {process.ExitCode}).");
      return process.ExitCode != 127;
    }
  }

  /// <summary>Opens a lock file no other process can open until it is disposed, waiting for one that holds it.</summary>
  private static FileStream Exclusive(string path) {
    while (true) {
      try {
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
      } catch (IOException) {
        Thread.Sleep(100);
      }
    }
  }
}
