using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>
/// The native calls of a module written as Python run through <c>ctypes</c> under the pinned CPython
/// and have the outcome .NET's P/Invoke has (#1379). The oracle is the C# fixture as the C# compiler
/// built it into this assembly, called by .NET against the C library of the operating system:
/// <c>LibC.Linux.cs</c> with glibc, <c>LibC.Windows.cs</c> with msvcrt. A library or an entry point that
/// is not there raises what .NET throws, under the name of the trap table: <c>DllNotFoundError</c> for
/// <c>DllNotFoundException</c>.
/// </summary>
[TestFixture, Layer("pyperl")]
[Category("EndToEnd")]
[NonParallelizable]
public sealed class PythonInteropTests {

  /// <summary>
  /// The calls of the C library fixture, each function of the library reached: strlen in both string
  /// marshallings, div through a struct result, memset through an array marshalled in and out,
  /// strtol through an <c>out</c> parameter and abs. An ANSI string is UTF-8 on Linux and the code page of
  /// Windows there, with .NET's best fit and replacement (#2024). The empty string, the empty fill and a fill of
  /// the whole array are the boundaries; memset is never asked to write past the array, which .NET
  /// does not bound either, and div is never asked to divide by zero, which ends the process.
  /// </summary>
  private static readonly PrototypeCall[] _libC = [
    new("Length", ["hello"]),
    new("Length", [""]),
    new("Length", ["Grüße"]),
    // A character the code page of Windows holds only by best fit, and one it does not hold at all (#2024).
    new("Length", ["\u0101"]),
    new("Length", ["\u4e00"]),
    new("Quotient", [7, 2]),
    new("Quotient", [-7, 2]),
    new("Quotient", [0, 5]),
    new("Filled", [0]),
    new("Filled", [3]),
    new("Filled", [4]),
    new("Parsed", ["ff", 16]),
    new("Parsed", ["", 10]),
    new("Parsed", ["-12", 10]),
    new("Parsed", ["12zz", 10]),
    new("Parsed", ["9223372036854775807", 10])
  ];

  [Test]
  [RequiresToolchain("python")]
  public async Task TheCLibraryFixture_RunsInCPythonAsInDotNet() {
    var module = InteropFixtures.Imported(InteropFixtures.LibC);
    var translated = PythonFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    var expected = _libC.Select(call => DotNetOutcome(InteropFixtures.CompiledLibC, call)).ToList();
    var outcomes = await PythonDriver.OutcomesAsync(translated.Source!, [.. _libC.Select(call => call with { Method = translated.Names![call.Method] })]);
    Assert.That(outcomes, Is.EqualTo(expected), translated.Source);
  }

  [Test]
  [RequiresToolchain("python")]
  public async Task MissingNativeCode_FailsInCPythonAsInDotNet() {
    var module = InteropFixtures.Imported("Missing.cs");
    var translated = PythonFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    var fixture = typeof(InteropFixtures).Assembly.GetType("Polypiler.Fixtures.Prototype.Interop.Missing", true)!;
    var entry = OperatingSystem.IsWindows() ? "NoEntryWindows" : "NoEntryLinux";
    var calls = new PrototypeCall[] { new("NoLibrary", []), new(entry, []) };
    var expected = calls.Select(call => DotNetOutcome(fixture, call)).ToList();
    Assert.That(expected, Is.EqualTo(new[] { "exception: DllNotFoundException", "exception: EntryPointNotFoundException" }));
    // A function of only foreign declarations is called by its Python name, the snake case of the C# one.
    var outcomes = await PythonDriver.OutcomesAsync(translated.Source!, [new("no_library", []), new(OperatingSystem.IsWindows() ? "no_entry_windows" : "no_entry_linux", [])]);
    Assert.That(outcomes, Is.EqualTo(expected.Select(TrapTableName)), translated.Source);
  }

  /// <summary>
  /// errno after a failing call: close of a descriptor that is not open sets EBADF, which .NET reads
  /// with Marshal.GetLastPInvokeError and ctypes with get_errno, both from the copy taken right after
  /// the call; a successful call between them does not change it.
  /// </summary>
  [Test]
  [RequiresToolchain("python")]
  public async Task TheLastErrorOfAFailingCall_IsWhatDotNetReads() {
    if (OperatingSystem.IsWindows())
      Assert.Ignore("close and errno are the C library of Linux");

    const string Source = """
      using System.Runtime.InteropServices;

      public static class Errors {

        [DllImport("libc.so.6", EntryPoint = "close", SetLastError = true)]
        private static extern int Close(int descriptor);

        [DllImport("libc.so.6", EntryPoint = "abs")]
        private static extern int Abs(int x);

        public static int Failed(int descriptor) => Close(descriptor) * 1000 + Marshal.GetLastPInvokeError();

        public static int Kept(int descriptor) {
          Close(descriptor);
          return Abs(-1) * 1000 + Marshal.GetLastPInvokeError();
        }

      }
      """;
    var imported = CSharpFrontend.Import("Errors.cs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var translated = PythonFixtures.Translate(imported.Module!);
    Assert.That(translated.Problems, Is.Empty);
    var calls = new PrototypeCall[] { new("Failed", [-1]), new("Failed", [-5]), new("Kept", [-1]) };
    var compiled = InteropBuild.Compile(Source);
    var expected = calls.Select(call => DotNetOutcome(compiled, call)).ToList();
    var outcomes = await PythonDriver.OutcomesAsync(translated.Source!, [.. calls.Select(call => call with { Method = translated.Names![call.Method] })]);
    Assert.That(outcomes, Is.EqualTo(expected), translated.Source);
  }

  /// <summary>
  /// A string marshalled as UTF-16 (<c>CharSet.Unicode</c>) is its UTF-16 bytes on every system, as .NET
  /// passes it, not the four-byte wchar_t of Linux: strlen counts the bytes up to the first zero one,
  /// four for two U+6161, one for U+0061, whose second byte is zero, two for U+6161 and U+0100, none
  /// for the empty string.
  /// </summary>
  [Test]
  [RequiresToolchain("python")]
  public async Task AUtf16String_IsPassedAsDotNetPassesIt() {
    if (OperatingSystem.IsWindows())
      Assert.Ignore("strlen of libc.so.6 is the C library of Linux");

    const string Source = """
      using System.Runtime.InteropServices;

      public static class Wide {

        [DllImport("libc.so.6", EntryPoint = "strlen", CharSet = CharSet.Unicode)]
        private static extern nuint StrLen(string s);

        public static int Bytes(string s) => (int)StrLen(s);

      }
      """;
    var imported = CSharpFrontend.Import("Wide.cs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var translated = PythonFixtures.Translate(imported.Module!);
    Assert.That(translated.Problems, Is.Empty);
    var calls = new PrototypeCall[] { new("Bytes", ["\u6161\u6161"]), new("Bytes", ["a"]), new("Bytes", [""]), new("Bytes", ["\u6161\u0100"]) };
    var compiled = InteropBuild.Compile(Source);
    var expected = calls.Select(call => DotNetOutcome(compiled, call)).ToList();
    Assert.That(expected, Is.EqualTo(new[] { "4", "1", "0", "2" }));
    var outcomes = await PythonDriver.OutcomesAsync(translated.Source!, [.. calls.Select(call => call with { Method = translated.Names![call.Method] })]);
    Assert.That(outcomes, Is.EqualTo(expected), translated.Source);
  }

  /// <summary>What .NET does for a call: the outcome, or the class of the exception it throws.</summary>
  private static string DotNetOutcome(Type type, PrototypeCall call) {
    var method = type.GetMethod(call.Method, BindingFlags.Public | BindingFlags.Static)!;
    try {
      return PrototypeFixture.InvokedOutcome(method, call);
    } catch (TargetInvocationException exception) when (exception.InnerException is { } inner) {
      return "exception: " + inner.GetType().Name;
    }
  }

  /// <summary>The outcome of an exception .NET throws as Python reports it: the class of the trap table, <c>…Error</c> for <c>…Exception</c>.</summary>
  private static string TrapTableName(string outcome) => outcome.EndsWith("Exception", StringComparison.Ordinal) ? outcome[..^"Exception".Length] + "Error" : outcome;

}
