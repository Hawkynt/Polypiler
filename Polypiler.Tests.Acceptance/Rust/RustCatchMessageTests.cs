using System.Threading.Tasks;
using NUnit.Framework;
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

}
