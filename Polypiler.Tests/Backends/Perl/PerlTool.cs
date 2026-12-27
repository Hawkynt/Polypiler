using System;
using System.IO;
using NUnit.Framework;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The perl that runs the code the Perl backend's unit tests emit: the first one on PATH, as the
/// acceptance tests start it. A machine without perl fails these tests rather than passing them
/// unchecked, since a check that skips silently runs nowhere.
/// </summary>
internal static class PerlTool {

  private static readonly Lazy<string?> _found = new(() => Find(Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows()));

  /// <summary>The full path of perl, or the failure of the test that asks for it where there is none.</summary>
  public static string Executable => Require(_found.Value);

  /// <summary>The first directory of a PATH that holds perl - <c>perl.exe</c> on Windows - as the file's full path; <see langword="null"/> where none does.</summary>
  internal static string? Find(string? path, bool windows) {
    var name = windows ? "perl.exe" : "perl";
    foreach (var directory in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
      var candidate = Path.Combine(directory, name);
      if (File.Exists(candidate))
        return candidate;
    }
    return null;
  }

  /// <summary>The perl found, or an assertion failure that says none is on PATH.</summary>
  internal static string Require(string? found)
    => found ?? throw new AssertionException("no perl on PATH: the Perl backend tests run the code they emit, so put a perl on PATH (the pinned toolchain or the system's)");

}
