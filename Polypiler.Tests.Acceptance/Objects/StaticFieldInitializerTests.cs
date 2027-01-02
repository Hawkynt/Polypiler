using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Objects;

/// <summary>
/// Static fields whose initializers the target writes with helpers of its own (#4713, #4910), translated by the command
/// to Python and Perl and run there: the class holds the field the module has, with the value .NET 10 gives the
/// C# source and the source states for Kotlin.
/// </summary>
[TestFixture, Layer("pyperl")]
[Category("EndToEnd")]
public sealed class StaticFieldInitializerTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-static-fields-").FullName;

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private const string CSharp = """
    using System.Numerics;

    public static class Top {
      public static int Seven() => 7;
      public static int[] Row(int n) { var row = new int[n]; for (var i = 0; i < n; ++i) row[i] = i * i; return row; }
      public static int Single() => Base.Q;
      public static int Second() => Pair.B;
      public static int Table() { var t = Pair.T; return t[3] + t.Length; }
      public static long Turned() => Pair.R + Alone;
      private static readonly uint Alone = BitOperations.RotateLeft((uint)Seven(), 29);
      public static int Constant() => Pair.C;
      public static int Made() => new Derived(4).Sum();
      public static int Wrapped() => Pair.W;
      public static int Changed() => Pair.Step();
      public static int Caught(int n) { try { return new Derived(n).Checked(); } catch (Odd) { return n + Odd.Offset; } }
    }
    public class Base { public static readonly int Q = Top.Seven() + 1; public Base Next; public virtual int Sum() => Q; }
    public sealed class Derived : Base {
      private readonly int _k;
      public Derived(int k) { _k = k; Next = new Base(); }
      public override int Sum() => Next.Sum() * 10 + _k;
      public int Checked() { if (_k % 2 != 0) throw new Odd(); return _k; }
    }
    public sealed class Odd : System.Exception { public static readonly int Offset = Top.Seven() * 100; }
    public static class Pair {
      public static readonly int A = Top.Seven() + 1;
      public static readonly int B = A * 3 + Top.Seven();
      public static readonly int[] T = Top.Row(Top.Seven() - 1);
      public static readonly uint R = BitOperations.RotateLeft((uint)Top.Seven(), 30) + (uint)BitOperations.PopCount((uint)A * 3);
      public static readonly int C = 5;
      public static readonly int W = Top.Seven() + int.MaxValue;
      public static readonly int Unread = Top.Seven() - 9;
      private static int _m = Top.Seven() * 2;
      public static int Step() { _m += 2; return _m; }
    }
    """;

  private static readonly (string Python, string Perl, string Expected)[] _calls = [
    ("single()", "single()", "8"),
    ("second()", "second()", "31"),
    ("table()", "table()", "15"),
    ("turned()", "turned()", "2684354563"),
    ("constant()", "constant()", "5"),
    ("made()", "made()", "84"),
    ("wrapped()", "wrapped()", "-2147483642"),
    ("changed()", "changed()", "16"),
    ("changed()", "changed()", "18"),
    ("caught(4)", "caught(4)", "4"),
    ("caught(3)", "caught(3)", "703")
  ];

  [TestCase("default"), TestCase("none"), RequiresToolchain("python")]
  public void CSharp_ToPython_GivesTheValuesOfDotNet(string level) {
    this.Translate("Top.cs", CSharp, "csharp", "python", level);
    Assert.That(this.Python("top", _calls.Select(call => call.Python)), Is.EqualTo(_calls.Select(call => call.Expected)));
  }

  [TestCase("default"), TestCase("none"), RequiresToolchain("perl")]
  public void CSharp_ToPerl_GivesTheValuesOfDotNet(string level) {
    this.Translate("Top.cs", CSharp, "csharp", "perl", level);
    Assert.That(this.Perl("Top", _calls.Select(call => call.Perl)), Is.EqualTo(_calls.Select(call => call.Expected)));
  }

  private static IEnumerable<TestCaseData> Kotlin() {
    yield return new TestCaseData("fun y0() = 7\nobject Base { val q = y0() + 1 }\nfun f() = Base.q\n").SetArgDisplayNames("an object");
    yield return new TestCaseData("fun y0() = 7\nclass Base { companion object { val q = y0() + 1 } }\nfun f() = Base.q\n").SetArgDisplayNames("a companion");
  }

  [TestCaseSource(nameof(Kotlin)), RequiresToolchain("python")]
  public void Kotlin_ToPython_GivesTheValueOfTheSource(string source) {
    this.Translate("V.kt", source, "kotlin", "python", "default");
    Assert.That(this.Python("v", ["f()"]), Is.EqualTo(new[] { "8" }));
  }

  [TestCaseSource(nameof(Kotlin)), RequiresToolchain("perl")]
  public void Kotlin_ToPerl_GivesTheValueOfTheSource(string source) {
    this.Translate("V.kt", source, "kotlin", "perl", "default");
    Assert.That(this.Perl("V", ["f()"]), Is.EqualTo(new[] { "8" }));
  }

  /// <summary>Error path: an initializer that throws ends the load of the module with its exception, as that of a variable of the file does.</summary>
  [TestCase("python"), TestCase("perl"), RequiresToolchain("python"), RequiresToolchain("perl")]
  public void AnInitializerThatThrows_FailsTheLoad(string target) {
    this.Translate("E.kt", "fun bad(k: Int): Int { if (k > 0) throw IllegalStateException(\"no\"); return 1 }\nobject Base { val q = bad(1) + 1 }\nfun f() = Base.q\n", "kotlin", target, "default");
    var (exitCode, output, error) = target == "python" ? this.Started("python3", "-B", "-c", "import sys; sys.path.insert(0, '.'); import e; print(e.f())") : this.Started("perl", "-Ilib", "-ME", "-e", "print E::f()");
    Assert.That(exitCode, Is.Not.Zero);
    Assert.That(output, Is.Empty);
    Assert.That(error, Does.Contain(target == "python" ? "RuntimeError: no" : "InvalidOperation: no"));
  }

  private void Translate(string file, string source, string from, string to, string level) {
    var path = Path.Combine(this._directory, file);
    File.WriteAllText(path, source);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", path, "--from", from, "--to", to, "--opt", level, "--output", this._directory], output, error);
    Assert.That(exitCode, Is.Zero, error.ToString());
  }

  private string[] Python(string module, IEnumerable<string> calls)
    => this.Run("python3", "-B", "-c", $"import sys; sys.path.insert(0, '.'); import {module}\n" + string.Concat(calls.Select(call => $"print({module}.{call})\n")));

  private string[] Perl(string package, IEnumerable<string> calls)
    => this.Run("perl", "-Ilib", "-Mstrict", "-Mwarnings=FATAL,all", $"-M{package}", "-e", string.Concat(calls.Select(call => $"print {package}::{call}, \"\\n\"; ")));

  /// <summary>The lines a program prints; an end other than its own, or a word on its standard error, fails the test.</summary>
  private string[] Run(string program, params string[] arguments) {
    var (exitCode, output, error) = this.Started(program, arguments);
    Assert.That((exitCode, error), Is.EqualTo((0, "")), output);
    return output.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
  }

  private (int ExitCode, string Output, string Error) Started(string program, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = this._directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output, error.Result);
  }

}
