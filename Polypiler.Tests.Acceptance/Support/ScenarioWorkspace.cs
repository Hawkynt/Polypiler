using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace Polypiler.Tests.Acceptance.Support;

/// <summary>
/// The directory of one scenario: <c>polypiler-scenario-&lt;random&gt;</c> under the system's temporary
/// folder, created before the scenario and deleted after it. Relative paths of the steps resolve
/// against it; no two scenarios share one.
/// </summary>
public sealed class ScenarioWorkspace {

  /// <summary>The prefix of every workspace directory, for the check that none is left behind.</summary>
  public const string Prefix = "polypiler-scenario-";

  /// <summary>How long a deletion waits for a process that still holds the workspace (#4565).</summary>
  public static readonly TimeSpan Allowed = TimeSpan.FromSeconds(10);

  private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(100);

  private static readonly ConcurrentQueue<string> _created = new();

  private static readonly ConcurrentDictionary<string, bool> _held = new();

  private ScenarioWorkspace(string path) => this.Path = path;

  /// <summary>
  /// Every workspace this process created, for the check at the end of the run that none is left; without the
  /// <see cref="Held"/> ones, whose deletion was tried and reported.
  /// </summary>
  public static IEnumerable<string> Created => _created.Where(path => !_held.ContainsKey(path));

  /// <summary>The workspaces a process still held when the time of their deletion was over.</summary>
  public static IEnumerable<string> Held => _held.Keys;

  /// <summary>The full path of the directory.</summary>
  public string Path { get; }

  /// <summary>Creates a fresh, empty workspace.</summary>
  public static ScenarioWorkspace Create() {
    var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    _created.Enqueue(path);
    return new ScenarioWorkspace(path);
  }

  /// <summary>The full path of a path relative to the workspace; an absolute path stays as it is.</summary>
  public string Resolve(string path)
    => System.IO.Path.GetFullPath(System.IO.Path.Combine(this.Path, path.Replace('/', System.IO.Path.DirectorySeparatorChar)));

  /// <summary>Writes a file into the workspace, creating its directory, and returns its full path.</summary>
  public string Write(string path, string content) {
    var full = this.Resolve(path);
    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
    File.WriteAllText(full, content);
    return full;
  }

  /// <summary>Copies a file into the workspace, creating its directory, and returns its full path.</summary>
  public string Copy(string source, string path) {
    var full = this.Resolve(path);
    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
    File.Copy(source, full, true);
    return full;
  }

  /// <summary>
  /// Deletes the directory and everything in it; a workspace already gone is left alone. One that a process
  /// still holds after <see cref="Allowed"/> is reported and listed in <see cref="Held"/>: that says nothing
  /// about the scenario, so it does not fail it.
  /// </summary>
  public void Delete() => this.Delete(Allowed);

  /// <summary>Deletes the directory, again and again until it is gone or the time is over; it is tried at least once.</summary>
  /// <param name="allowed">How long a held directory is tried again.</param>
  /// <param name="remove">What removes the directory; <see cref="Directory.Delete(string, bool)"/> when null.</param>
  /// <returns>Whether the directory is gone.</returns>
  public bool Delete(TimeSpan allowed, Action<string>? remove = null) {
    var clock = Stopwatch.StartNew();
    while (true)
      try {
        this.DeleteOnce(remove ?? (path => Directory.Delete(path, true)));
        _held.TryRemove(this.Path, out _);
        return true;
      } catch (Exception exception) when (IsHeld(exception)) {
        if (clock.Elapsed < allowed) {
          Thread.Sleep(_pause);
          continue;
        }

        _held[this.Path] = true;
        TestContext.Progress.WriteLine($"the scenario workspace {this.Path} is still held after {(long)clock.Elapsed.TotalMilliseconds} ms: {exception.Message}");
        return false;
      }
  }

  private void DeleteOnce(Action<string> remove) {
    if (!Directory.Exists(this.Path))
      return;

    // Imported corpus files and git's pack files are read-only, which stops Windows from deleting them.
    foreach (var file in Directory.EnumerateFiles(this.Path, "*", SearchOption.AllDirectories))
      File.SetAttributes(file, FileAttributes.Normal);
    remove(this.Path);
  }

  /// <summary>Whether a deletion failed because something is in use: Windows refuses access to a program that still runs; elsewhere that is a missing permission.</summary>
  private static bool IsHeld(Exception exception)
    => exception is IOException || exception is UnauthorizedAccessException && OperatingSystem.IsWindows();

}
