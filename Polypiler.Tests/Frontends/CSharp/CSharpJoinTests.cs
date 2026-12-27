using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Collection expressions of spreads and elements, <c>[.. a, x, .. b]</c> (#3071): the parts in the order C#
/// evaluates and copies them, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpJoinTests {

  /// <summary>Holds what <c>G</c> returns, the order of its calls and what is left of its arguments against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public sealed class Box { public int[] V; public int N; public Box(int[] v) { V = v; } }
    public static class Snippet {
      static readonly int[] Table = { 7, 8, 9 };
      static int _calls;
      static int Call(int x) { _calls = _calls * 10 + x; return x; }
      static int[] Made(int[] a, int n) { _calls = _calls * 10 + 8; if (n > 1) throw new InvalidOperationException("no"); return a; }
      static int Set(int[] a, int v) { _calls = _calls * 10 + 9; a[0] = v; return v; }
      static int Grow(List<int> l) { l.Add(4); return l.Count; }
      static int Sum(int[] a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int Both(int x, int[] a, int y) { return Sum(a) + x * 1000 + y; }
      static int SumOf(ReadOnlySpan<int> a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int SumList(List<int> a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int[] Arrow(int[] a, List<int> l) => [.. a, 0, .. l];
      static int[] Either(int[] a, int n) => n > 1 ? a : n > 0 ? [.. a, n] : [n, .. a];
      static int[] G(int[] a, List<int> l, int n) { {{body}} }
      public static string F(int n) { _calls = 0; var a = new int[] { 1, 2, 3 }; var l = new List<int> { 5, 6 }; var s = ""; try { foreach (var x in G(a, l, n)) s += " " + x; } catch (Exception) { s = "-"; } s += " " + _calls + ":"; foreach (var x in l) s += " " + x; foreach (var x in a) s += " " + x; return s; }
    }
    """;

  /// <summary>Test design 1: arrays, tables, spans, slices and lists beside elements and each other, into an array.</summary>
  [TestCase("return [.. a, n];"), TestCase("return [n, .. a];"), TestCase("return [.. a, .. a];"), TestCase("return [.. a, .. l];"), TestCase("return [.. l, .. a];"), TestCase("return [.. l, .. l];"), TestCase("return [.. Table, n, .. Table];"), TestCase("return [n, 4, .. l, n + 1, .. a, 6];")]
  [TestCase("ReadOnlySpan<int> v = a; return [.. v, .. v[1..], n];"), TestCase("Span<int> v = a; return [0, .. v, n];"), TestCase("return [.. a[1..], .. a[..1]];"), TestCase("return [.. a.AsSpan(1), .. l.ToArray(), .. a.AsSpan(0, 1).ToArray()];"), TestCase("return ([.. a, .. (l)]);")]
  public void Array_JoinsItsParts(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 1: the same into a list and a span.</summary>
  [TestCase("List<int> m = [.. l, n]; m.Add(1); return m.ToArray();"), TestCase("List<int> m = [n, .. a, .. l, .. Table, 5]; return m.ToArray();"), TestCase("List<int> m = [.. a.AsSpan(1), .. a[..1]]; return m.ToArray();"), TestCase("l = [.. l, .. l]; return l.ToArray();"), TestCase("return [SumList([.. a, n, .. l])];")]
  [TestCase("ReadOnlySpan<int> v = [.. a, n]; return v.ToArray();"), TestCase("Span<int> v = [n, .. l]; v[0] = 9; return v.ToArray();"), TestCase("return [SumOf([.. a, .. l]), n];")]
  public void ListAndSpan_JoinTheirParts(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 2: parts without elements, five of them, and slices that end at and behind the end of their array.</summary>
  [TestCase("return [.. new int[n], 1];"), TestCase("return [.. new int[n], .. new List<int>()];"), TestCase("return [.. a.AsSpan(0, n), 7];"), TestCase("return [7, .. a.AsSpan(n)];"), TestCase("return [.. a[..n], .. a[n..]];"), TestCase("return [.. a, .. l, .. Table, .. a, .. l, n];")]
  [TestCase("List<int> m = [.. a.AsSpan(0, n), .. a.AsSpan(n)]; return m.ToArray();")]
  public void Boundaries_AreThoseOfDotNet(string body) => AgreesWithDotNet(body, 0, 1, 2, 3, 4);

  /// <summary>Test design 3: each element type of numbers, constants converted to it among them.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double")]
  public void EveryElement_IsJoined(string type)
    => AgreesWithDotNet($"var m = new List<{type}> {{ 1, ({type})n }}; {type}[] x = [.. m, 100]; {type}[] y = [({type})(n + 2), .. x, .. m]; List<{type}> z = [.. y, 3, .. x]; var o = new int[z.Count]; for (var i = 0; i < o.Length; ++i) o[i] = (int)z[i]; return o;", 0, 1);

  /// <summary>Test design 3: texts, characters, truth values, objects and arrays.</summary>
  [TestCase("var m = new List<string> { \"ab\", \"c\" }; string[] x = [.. m, \"def\"]; string[] y = [\"\", .. x, .. m]; return [y.Length, y[3].Length, y[0].Length, y[4].Length];"), TestCase("var m = new List<char> { 'x', (char)(n + 65) }; char[] x = [.. m, 'y', .. m]; return [x[1], x[2], x.Length];")]
  [TestCase("var m = new List<bool> { true, n > 1 }; List<bool> x = [n > 0, .. m]; return [x[0] ? 1 : 2, x[2] ? 1 : 2];"), TestCase("var b = new Box(a); var m = new List<Box> { b }; List<Box> x = [.. m, new Box(l.ToArray()), .. m]; x[2].N = 9; return [x.Count, x[0].N, x[1].V.Length, b.N];")]
  [TestCase("var m = new List<int[]> { a }; int[][] x = [.. m, new int[n]]; x[0][0] = 9; return [a[0], x[1].Length];")]
  public void OtherElements_AreJoined(string body) => AgreesWithDotNet(body, 0, 2);

  /// <summary>Test design 4: each place a joined collection may stand.</summary>
  [TestCase("a = [.. a, n]; return a;"), TestCase("int[] c = [.. a, n], d = [.. c, .. c]; return d;"), TestCase("return [Both(n, [.. a, 4], n + 1)];"), TestCase("return [Sum([n, .. a]) + n];"), TestCase("var b = new Box([.. a, n]); b.V = [.. b.V, .. b.V]; return b.V;"), TestCase("return Arrow(a, l);"), TestCase("return Either(a, n);")]
  [TestCase("return [.. Made([.. a, 4], 0), Sum([.. a, 5]), .. Made([6, .. a], n)];"), TestCase("var c = a; c = [.. a, .. c]; a[0] = 9; return c;"), TestCase("Func<int, int[]> f = x => [.. a, x]; return f(n);"), TestCase("int[] H(int x) { return [x, .. a]; } return H(n);"), TestCase("for (var i = 0; i < 2; ++i) a = [.. a, i]; return a;")]
  [TestCase("return n > 0 ? a : [.. a, 4];"), TestCase("return (n > 0 ? ([.. a, 4]) : n < 0 ? a : [.. l, 5]);"), TestCase("switch (n) { case 0: int[] c = [.. a, 1]; return c; default: return [0, .. l]; }"), TestCase("if (Sum([.. a, n]) > 1231) return a; return l.ToArray();"), TestCase("return [n, Sum([.. a, n])];")]
  public void EveryPlace_TakesTheJoinedParts(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 4: the arms of a returned <c>?:</c> that is converted to a span.</summary>
  [Test]
  public void ReturnedSpan_IsEitherArm() {
    const string source = "using System; public static class Snippet { static ReadOnlySpan<int> G(int[] a, int n) { return n > 0 ? a : [.. a, 4]; } static ReadOnlySpan<int> H(int[] a, int n) => n > 0 ? [.. a, 4] : a; public static int F(int n) { var a = new int[] { 1, 2 }; return G(a, n).Length * 10 + H(a, n).Length; } }";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var call in new[] { new PrototypeCall("F", [0]), new PrototypeCall("F", [1]) })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)));
  }

  /// <summary>Test design 5: parts evaluated in order and once, before the first is copied; what stands behind the last spread comes after the copies, and of more than three parts each is copied before the next.</summary>
  [TestCase("return [Call(1), .. Made(a, n), Call(2), .. l, Call(3)];"), TestCase("return [.. a, Set(a, 9)];"), TestCase("return [.. a, Set(a, 9), .. a];"), TestCase("return [a[0], Set(a, 9), .. a];"), TestCase("return [.. a, a[0], .. Made(a, Set(a, 1))];"), TestCase("return [.. a.AsSpan(1).ToArray(), .. Made(a, 0), Set(a, 9), .. a];"), TestCase("return [.. l.ToArray(), Grow(l), .. l];")]
  [TestCase("return [.. l, Grow(l), Grow(l)];"), TestCase("List<int> m = [.. l, Grow(l), .. l]; return m.ToArray();"), TestCase("List<int> m = [.. l, Grow(l), Grow(l)]; return m.ToArray();"), TestCase("return [.. a, (a = l.ToArray())[0], .. a];"), TestCase("return [.. a, (a = new int[9])[0], n];"), TestCase("return [n, n = 5, .. a, n];"), TestCase("return [n, .. a, n++, n++];")]
  [TestCase("return [.. a[1..], Set(a, 9), .. a[..1]];"), TestCase("return [.. a, a[n + 2]];"), TestCase("return [a[n + 2], .. a];"), TestCase("return [Call(1), .. a, a[n + 2], Call(2)];"), TestCase("return [Call(1), .. new Box(null).V, Call(2)];"), TestCase("return [.. new Box(null).V, .. Made(a, n)];")]
  [TestCase("return [.. a, .. l, Set(a, 9), .. a];"), TestCase("return [.. a, .. l, Set(a, 9), Set(a, 8)];"), TestCase("return [.. a, Set(a, 9), .. l, Set(a, 7), .. a, Set(a, 8)];"), TestCase("return [.. l, .. a, Grow(l), Grow(l), .. l];"), TestCase("List<int> m = [.. a, n, Set(a, 9), .. a[1..], Set(a, 4)]; return m.ToArray();"), TestCase("return [.. a, n, .. Made(a, n), Call(1), .. l];")]
  [TestCase("return [.. a, a[0]++, .. a];"), TestCase("return [.. a[..2], a[0]++, .. a.AsSpan(1).ToArray(), ++a[1], .. a];"), TestCase("return [.. a.AsSpan(1).ToArray(), --a[1], .. a];"), TestCase("return [.. a, .. l, .. Made(a, 0), .. new Box(null).V, Call(2)];")]
  public void Parts_KeepTheOrderOfDotNet(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 6: one array of the whole length, and no list or copy of a part made for it.</summary>
  [TestCase("return [.. a, n];", 1), TestCase("return [.. a, .. a.AsSpan(1).ToArray()];", 1), TestCase("return [.. a[1..], n, .. l];", 1)]
  public void OneArray_IsMade(string body, int arrays) {
    var nodes = IrTree.Nodes(AgreesWithDotNet(body, 1).Functions.Single(function => function.Name == "G").Body).ToList();
    Assert.That(nodes.OfType<IrNewArray>().Count(), Is.EqualTo(arrays));
    Assert.That(nodes, Has.None.Matches<IrExpr>(node => node is IrIntrinsic { Op: IrIntrinsicOp.ViewToArray } or IrCollection { Op: IrCollectionOp.ListCopyToArray or IrCollectionOp.ListNew }));
  }

  /// <summary>Test design 5: no variable holds a span in an <c>async</c> method, where C# before version 13 allows none.</summary>
  [TestCase("int[] m = [.. a.AsSpan(1), 4]; return m.Length + await H(2);"), TestCase("List<int> m = [.. a[1..], 4, .. a.AsSpan(1)]; return m.Count + await H(2);")]
  public void AsyncMethod_HoldsNoSpan(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", $$"""
      using System; using System.Collections.Generic; using System.Threading.Tasks;
      public static class Snippet { static async Task<int> H(int n) { return n; } public static async Task<int> F(int[] a) { {{body}} } }
      """);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body), Has.None.Matches<IrExpr>(node => node is IrLocalRef { Type.IsView: true }));
  }

  /// <summary>Test design 6: the C# written back compiles and gives the same.</summary>
  [TestCase("return [.. a, n, .. l];"), TestCase("ReadOnlySpan<int> v = a; return n > 0 ? [.. v[1..], 4, .. v] : a;"), TestCase("List<int> m = [n, .. l, .. a]; return m.ToArray();"), TestCase("var m = new List<string> { \"a\" }; string[] t = [.. m, \"b\"]; return [t.Length];"), TestCase("return [.. l, Grow(l), Grow(l)];")]
  public void WrittenBack_GivesTheSame(string body) {
    var module = AgreesWithDotNet(body, 1);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.CompileSource(text).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>#3099: in the condition of a <c>while</c> it is made in every pass.</summary>
  [TestCase("while (Sum([.. a, n]) < 60) ++n; return [n];")]
  public void ConditionOfAWhile_JoinsInEveryPass(string body) => AgreesWithDotNet(body, 0, 2, 5);

  /// <summary>Test design 7: what C# makes only sometimes, again, or behind something that could trap or change.</summary>
  [TestCase("for (; Sum([.. a, n]) > 9999; ++n) { } return a;"), TestCase("return [n > 0 && Sum([.. a, 1]) > 2 ? 1 : 2];"), TestCase("var c = n > 0 ? a : [.. a, 1]; return c;"), TestCase("return n switch { 0 => a, _ => [.. a, 1] };"), TestCase("return [Call(1) + Sum([.. a, 1])];"), TestCase("return [Both(Call(1), [.. a, 4], Call(2))];"), TestCase("return [Sum([.. a, 1]), Sum([.. a, 2])];"), TestCase("l.AddRange([.. a, 1]); return a;")]
  public void OneThatCannotStandInFront_IsRefused(string body) => Refuses(body, "a spread");

  /// <summary>Test design 7: parts that are refused by name.</summary>
  [TestCase("return [.. a.Where(x => x > n), 1];", "a sequence beside other elements"), TestCase("return [.. a, .. l.Select(x => x + 1)];", "a sequence beside other elements"), TestCase("var b = new byte[2]; return [.. b, 1];", "a spread of byte[] in int[]"), TestCase("var b = new List<byte>(); List<int> m = [1, .. b]; return a;", "a spread of List<byte> in List<int>")]
  [TestCase("char[] c = [.. \"abc\", 'd']; return a;", "a spread of string in char[]"), TestCase("HashSet<int> h = [.. a, 1]; return a;", ""), TestCase("IEnumerable<int> e = [.. a, 1]; return a;", "a spread beside other elements")]
  public void OtherParts_AreRefusedByName(string body, string message) => Refuses(body, message);

  private static void Refuses(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.None.EqualTo("PLY0001"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
