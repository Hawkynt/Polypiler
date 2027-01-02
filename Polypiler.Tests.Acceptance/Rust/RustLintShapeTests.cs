using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The shapes written clippy's way (#2897), built by <c>rustc</c> where a careless rewrite would not compile or would
/// give another value: a copy a call needs because it writes the original, a null test of a field behind a cell, and the
/// operand a bound of its type leaves. They give what the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustLintShapeTests {

  private const string ViewCopy = """
    using System;
    public static class Shapes {
      static int Put(byte[] v, byte[] t) { t[0] = 9; return v[0]; }
      public static int F(int n) { var a = new byte[] { 1, 2, 3, 4, 5 }; return Put(a.AsSpan(0, n).ToArray(), a) * 10 + a[0]; }
    }
    """;

  private const string RangeCopy = """
    public static class Shapes {
      static int Put(string v, char[] t) { t[0] = 'z'; return v[0]; }
      public static int F(int n) { var a = new char[] { 'a', 'b', 'c' }; return Put(new string(a, 0, n), a) * 1000 + a[0]; }
    }
    """;

  private const string NullField = """
    public sealed class Box {
      public byte[]? Buf;
      public int[]? Get() { if (this.Buf == null) return null; return new int[] { this.Buf[0] }; }
    }
    public static class Shapes {
      public static int F(int n) { var b = new Box(); var r = b.Get() == null ? 1 : 2; b.Buf = new byte[] { (byte)n }; var g = b.Get(); return r * 10 + (g == null ? 0 : g[0]); }
    }
    """;

  private const string Bounds = """
    using System;
    public static class Shapes {
      static uint Mask(uint a, uint b) => Math.Max(0u, a | b) & 6u;
      static int Choose(bool c) => Math.Max(Math.Min(int.MaxValue, c ? 1 : 5), 3);
      public static int F(int n) => (int)Mask((uint)n, 8u) * 100 + Math.Min(int.MaxValue, n - 1) * 2 + Choose(n > 1);
    }
    """;

  private const string Appended = """
    public static class Shapes {
      static int Sum(string s) { var t = 0; for (var i = 0; i < s.Length; ++i) t = t * 3 + s[i]; return t; }
      public static int F(int n) {
        var s = "abcd"; var o = "";
        for (var i = 0; i < n; ++i) o += s.Substring(i, 1);
        o += o.Substring(0, 1);
        s += s.Substring(n, 1);
        return Sum(o) * 2 + Sum(s);
      }
    }
    """;

  [TestCase(ViewCopy, 2, 4, "19", "19")]
  [TestCase(Appended, 1, 3, "12568", "19584")]
  [TestCase(RangeCopy, 1, 3, "97122", "97122")]
  [TestCase(NullField, 0, 5, "10", "15")]
  [TestCase(Bounds, 1, 7, "5", "615")]
  public async Task ShapesOfTheLints_KeepWhatTheProgramDoes(string source, int first, int second, string firstResult, string secondResult) {
    var module = CSharpFrontend.Import("shapes.cs", source).Module!;
    PrototypeCall[] calls = [new("F", [first]), new("F", [second])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { firstResult, secondResult }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
