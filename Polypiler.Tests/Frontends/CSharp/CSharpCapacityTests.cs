using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Collections created with a capacity (#3045): what the imported module computes, and where it throws,
/// against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpCapacityTests {

  /// <summary>Holds the outcome of <c>F</c>, the count of calls of <c>N</c> included, against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    public sealed class Buffer { private readonly List<byte> _bytes = new(16); public List<int> Rest; public Buffer(int n) { Rest = new List<int>(n + 1); } public int Put(byte b) { _bytes.Add(b); Rest.Add(b); return _bytes.Count + Rest.Count; } }
    public static class Snippet {
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static int Size(List<int> list, int more) => list.Count * 10 + more;
      static int Next(ref int p) { var l = new List<int>(p++) { p }; return l[0]; }
      static List<int> Made(int n) => new List<int>(n - 1);
      static int G(byte[] d, int n) { {{body}} }
      public static string F(int n) { _calls = 0; var d = new byte[] { 3, 1, 4, 1, 5 }; int r; try { r = G(d, n); } catch (ArgumentOutOfRangeException) { r = -1000; } catch (IndexOutOfRangeException) { r = -2000; } return r + " " + _calls; }
    }
    """;

  private static bool Throws(IrModule module)
    => module.Functions.Single(function => function.Name == "G").Body.Statements.OfType<IrIf>().Any(check => check.Then.Statements is [IrThrow]);

  /// <summary>Test design 1 and 2: each collection, written each way, in each statement, with capacities below, at and above zero.</summary>
  [TestCase("var l = new List<int>(n); l.Add(4); return l.Count;"), TestCase("List<int> l = new(n); l.Add(4); return l[0];"), TestCase("var l = new List<int>(n) { 1, 2, n }; return l.Count + l[2];"), TestCase("List<int> l; l = new List<int>(n); return l.Count;")]
  [TestCase("var m = new Dictionary<int, int>(n); m[7] = 5; return m[7];"), TestCase("var m = new Dictionary<int, int>(n) { { 1, 2 }, { 3, 4 } }; return m[3];"), TestCase("var s = new HashSet<int>(n) { 1, 1, 2 }; return s.Count;")]
  [TestCase("return new List<int>(n).Count;"), TestCase("return Size(new List<int>(n), 3);"), TestCase("return Made(n).Count;"), TestCase("var b = new Buffer(n); return b.Put(d[0]);"), TestCase("if (new List<int>(n).Count == 0) return 1; return 2;")]
  [TestCase("var r = 0; for (var i = 0; i < 3; i++) { var l = new List<int>(n - i) { i }; r += l[0]; } return r;"), TestCase("List<int> a = new List<int>(n), b = new List<int>(n - 1); return a.Count + b.Count;")]
  public void Capacity_IsChecked(string body) => AgreesWithDotNet(body, -1, 0, 1, 2, 9);

  /// <summary>Test design 2: a product that wraps around is negative, a checked one traps, and the constant -1 is.</summary>
  [TestCase("return new List<int>(n * 1073741824).Count;"), TestCase("return new List<int>(-1).Count;"), TestCase("return new List<int>((sbyte)-1).Count;")]
  public void Wrapped_IsNegative(string body) => AgreesWithDotNet(body, 0, 2, 3);

  /// <summary>Test design 3: a capacity whose form shows that it is not negative needs no check.</summary>
  [TestCase("0"), TestCase("16"), TestCase("(short)3"), TestCase("'a'"), TestCase("d.Length"), TestCase("(d.Length)"), TestCase("d.Length / 2"), TestCase("d.Length % 4"), TestCase("d.Length >> 1"), TestCase("n & 15"), TestCase("15 & n")]
  [TestCase("\"abc\".Length"), TestCase("t.Length"), TestCase("s.Length"), TestCase("l.Count"), TestCase("(byte)n"), TestCase("(ushort)n"), TestCase("(char)(n & 99)"), TestCase("d[1]")]
  public void NeverNegative_HasNoCheck(string capacity)
    => Assert.That(Throws(AgreesWithDotNet($"var t = \"\" + n; ReadOnlySpan<byte> s = d; var l = new List<int> {{ 1, 2 }}; var m = new List<int>({capacity}) {{ n }}; return m.Count + s.Length + t.Length + l.Count;", -3, 0, 5)), Is.False);

  /// <summary>Test design 3: a form that does not show it is checked, a length that is a field of the source among them.</summary>
  [TestCase("n"), TestCase("d.Length * 2"), TestCase("d.Length + 1"), TestCase("n / 2"), TestCase("d.Length / n"), TestCase("n % 4"), TestCase("n >> 1"), TestCase("n & n"), TestCase("N(3)")]
  public void Others_AreChecked(string capacity) => Assert.That(Throws(AgreesWithDotNet($"var m = new List<int>({capacity}) {{ n }}; return m.Count;", -3, 1, 5)), Is.True);

  /// <summary>Test design 4: a capacity that traps, calls or steps is evaluated once and in its place.</summary>
  [TestCase("return new List<int>(d[n]).Count;"), TestCase("return new List<int>(d[n] / 2).Count;"), TestCase("return new List<int>(N(n)).Count;"), TestCase("return new List<int>(N(n) & 7).Count;"), TestCase("var l = new List<int>(n++) { n }; return l[0];")]
  [TestCase("var c = 3; while (new List<int>(n--).Count < c) c--; return n;")] // #3099: checked in every pass
  [TestCase("var p = n; return Next(ref p) * 10 + p;"), TestCase("var x = 3; return x + Size(new List<int>(N(n)), N(2));"), TestCase("return Size(new List<int>(N(n)), new List<int>(N(1)).Count);")]
  public void Effects_HappenOnce(string body) => AgreesWithDotNet(body, -1, 0, 4, 5);

  /// <summary>Test design 4: the length of an array that is <c>null</c> traps where the list is made.</summary>
  [TestCase("d.Length"), TestCase("d.Length / 2"), TestCase("d.Length * 2")]
  public void NullArray_Traps(string capacity) => AgreesWithDotNet($"if (n > 0) d = null; var c = 1; try {{ var l = new List<int>({capacity}); c = 2; }} catch (NullReferenceException) {{ c += 5; }} return c;", 0, 1);

  /// <summary>Test design 5: a capacity that needs nothing may stand anywhere.</summary>
  [TestCase("var l = n > 0 ? new List<int>(4) : new List<int>(n & 7); l.Add(1); return l.Count;"), TestCase("ReadOnlySpan<byte> s = d; var l = n > 0 ? new List<int>(s.Length / 2) : new List<int>(s.Length); return l.Count;"), TestCase("while (new HashSet<int>(4).Count == n) n++; return n;")]
  public void NeverNegative_StandsAnywhere(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 1: the C# written back compiles and computes the same.</summary>
  [Test]
  public void WrittenBack_ComputesTheSame() {
    var module = AgreesWithDotNet("var l = new List<int>(n * 2) { 5 }; return l[0];", 1);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    foreach (var call in new[] { new PrototypeCall("F", [1]), new PrototypeCall("F", [-1]) })
      Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 6: a check .NET makes only sometimes, again, or behind something that could trap or change.</summary>
  [TestCase("var l = n > 5 ? new List<int>(n * 2) : new List<int>(); return l.Count;"), TestCase("return n > 5 && new List<int>(n).Count == 0 ? 1 : 0;"), TestCase("for (; new List<int>(n).Count > 0; n++) { } return n;"), TestCase("return d[n] + new List<int>(n).Count;")]
  [TestCase("return N(1) + new List<int>(n).Count;"), TestCase("return n > 5 ? new List<int>(d[n]).Count : 0;"), TestCase("return n > 5 ? new List<int>(d.Length).Count : 0;")]
  public void OtherPlaces_AreRefusedByName(string body) => Refused(body, "with a capacity that may be negative or has an effect");

  /// <summary>Test design 6: a comparer behind the capacity.</summary>
  [Test]
  public void Comparer_IsRefusedByName() => Refused("return new Dictionary<int, int>(4, EqualityComparer<int>.Default).Count;", "new Dictionary<int, int>(int, System.Collections.Generic.EqualityComparer<int>)");

  private static void Refused(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
