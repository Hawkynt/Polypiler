using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A catch of every exception that reads its message, around code that throws and code that traps, under the trap policy
/// panic (#3222, compression/zstd.js's <c>catch (e) { throw new Error('Zstd decompression failed: ' + e.message); }</c>), built by
/// <c>rustc</c>: a thrown exception reaches the clause as a value, a trap as a panic made the exception of its class, with the
/// message the IR gives it. It gives what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustCatchMessageTests {

  private const string Source = """
    using System;
    public class X : Exception { public X(string m) : base(m) { } }
    public static class Snippet {
      public static string F(int[] a, int i) {
        try {
          if (i < 0) throw new X("negative");
          if (i == 7) throw new X("");
          if (i == 8) return "early";
          return "got " + a[i] + " " + 12 / a[i];
        } catch (Exception e) {
          return "caught [" + e.Message + "]";
        }
      }
      public static int G(int[] a, int i) {
        try {
          if (i < 0) throw new X("negative");
          return a[i];
        } catch (Exception e) {
          return -("failed: " + e.Message).Length;
        }
      }
      public static int H(int[] a, int i) {
        var r = 0;
        try {
          r = a[i];
        } catch (Exception e) {
          r = -e.Message.Length;
        }
        return r;
      }
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACatchThatReadsTheMessage_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = PrototypeFixture.Import("Catch.cs", Source);
    int[] a = [3, 0, 4];
    PrototypeCall[] calls = [
      new("F", [a, 0]), new("F", [a, -1]), new("F", [a, 7]), new("F", [a, 8]), new("F", [a, 5]), new("F", [a, 1]),
      new("G", [a, 2]), new("G", [a, -1]), new("G", [a, 9]),
      new("H", [a, 2]), new("H", [a, 3])
    ];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected[4], Does.Contain("index out of range"));
    Assert.That(expected[5], Does.Contain("divide by zero"));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  private const string CalledSource = """
    using System;
    public class X : Exception { public X(string m) : base(m) { } }
    public abstract class Step { public abstract int Run(int[] a, int i); }
    public sealed class Loud : Step { public override int Run(int[] a, int i) { if (i == 1) throw new Exception("loud"); return a[i]; } }
    public sealed class Inner : Step { public override int Run(int[] a, int i) { if (i == 1) throw new Exception("outer", new Exception("inner")); return a[i]; } }
    public static class Snippet {
      static int Pick(int[] a, int i) {
        if (i == 0) throw new Exception("");
        if (i == 1) throw new Exception("IndexOutOfRange");
        if (i == 2) throw new ArgumentOutOfRangeException("NullReference: x");
        return a[i];
      }
      static int Again(int[] a, int i) {
        try { return Pick(a, i); } catch (Exception e) { throw new Exception("again " + e.Message); }
      }
      static int Quiet(int[] a, int i) {
        try { if (i == 3) return 5; return Pick(a, i); } catch (Exception) { return -1; }
      }
      public static string F(int[] a, int i) {
        try { return "got " + Pick(a, i); } catch (Exception e) { return "[" + e.Message + "]"; }
      }
      public static string G(int[] a, int i) {
        try { return "got " + Again(a, i); } catch (Exception e) { return "[" + e.Message + "]"; }
      }
      public static string H(int[] a, int i, int j) {
        try { return Quiet(a, i) + " " + a[j]; } catch (Exception e) { return "[" + e.Message + "]"; }
      }
      public static string V(int[] a, int i, bool inner) {
        Step step = new Loud();
        if (inner) step = new Inner();
        try { return "got " + step.Run(a, i); } catch (Exception e) { return "[" + e.Message + "]"; }
      }
      public static int[] R(int[] a, int i) {
        var o = new int[2];
        try { o[0] = a[i]; return o; } catch (Exception e) { o[1] = e.Message.Length; return o; }
      }
    }
    """;

  /// <summary>
  /// An exception thrown in a function or a method the body calls reaches the clause with its own message, an empty one and one that
  /// reads like a trap's too; one a clause before swallowed is not taken for a later trap.
  /// </summary>
  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task ACatchThatReadsTheMessage_OfAnExceptionACalledFunctionThrows_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = PrototypeFixture.Import("Called.cs", CalledSource);
    int[] a = [3, 0, 4, 9];
    PrototypeCall[] calls = [
      new("F", [a, 0]), new("F", [a, 1]), new("F", [a, 2]), new("F", [a, 3]), new("F", [a, 4]),
      new("G", [a, 0]), new("G", [a, 1]), new("G", [a, 3]), new("G", [a, 4]),
      new("H", [a, 1, 7]), new("H", [a, 2, 7]), new("H", [a, 2, 3]),
      new("V", [a, 1, false]), new("V", [a, 1, true]), new("V", [a, 5, false]), new("V", [a, 0, true]),
      new("R", [a, 0]), new("R", [a, 6])
    ];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected[1], Does.Contain("[IndexOutOfRange]"));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>The crates of both sources are clean to clippy and rustfmt.</summary>
  [TestCase(Source)]
  [TestCase(CalledSource)]
  public async Task ACatchThatReadsTheMessage_IsLintAndFormatClean(string source) {
    var package = RustCrates.Package(RustCrates.Emit(PrototypeFixture.Import("Lint.cs", source)));
    var runner = RustRun.Runner(OverflowChecks.Panic);
    Assert.That(await runner.ClippyAsync(package), Is.Empty);
    Assert.That(await runner.FormatCheckAsync(package), Is.Empty);
  }

}
