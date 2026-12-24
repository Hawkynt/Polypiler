using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Collection expressions that are one spread, <c>[.. source]</c> (#3064): the copy the imported module
/// makes of every kind of source, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpSpreadTests {

  /// <summary>Holds what <c>G</c> returns, its count of calls and what is left of its arguments against the C# compiler's build.</summary>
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
    public sealed class Box { public int[] V; public List<int> L = new List<int>(); public Box(int[] v) { V = [.. v]; } }
    public static class Snippet {
      static readonly int[] Table = { 7, 8, 9 };
      static int _calls;
      static List<int> Same(List<int> l) { _calls = _calls * 10 + 3; return l; }
      static int[] Made(int[] a, int n) { _calls = _calls * 10 + 2; if (n > 1) throw new InvalidOperationException("no"); return a; }
      static int Sum(int[] a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int SumOf(ReadOnlySpan<int> a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int SumList(List<int> a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int[] Arrow(List<int> l) => [.. l];
      static int[] G(int[] a, List<int> l, int n) { {{body}}{{(body.Contains("return [") || body.Contains("return ([") || body.StartsWith("if") ? "" : " return [.. l];")}} }
      public static string F(int n) { _calls = 0; var a = new int[] { 1, 2, 3 }; var l = new List<int> { 5, 6 }; var s = ""; try { foreach (var x in G(a, l, n)) s += " " + x; } catch (Exception) { s = "-"; } s += " " + _calls + ":"; foreach (var x in l) s += " " + x; foreach (var x in a) s += " " + x; return s; }
    }
    """;

  /// <summary>Test design 1: each kind of source into an array.</summary>
  [TestCase("return [.. l];"), TestCase("return [.. a];"), TestCase("return [.. Table];"), TestCase("return [.. (l)];"), TestCase("return ([.. l]);"), TestCase("ReadOnlySpan<int> v = a; return [.. v];"), TestCase("Span<int> v = a; return [.. v];")]
  [TestCase("return [.. a.Where(x => x != n)];"), TestCase("return [.. l.Select(x => x + n)];"), TestCase("return [.. new Box(a).V];"), TestCase("var b = new Box(a); b.L.Add(n); return [.. b.L];")]
  public void Array_HoldsTheElementsOfTheSource(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 1: each kind of source into a list.</summary>
  [TestCase("List<int> m = [.. l]; m.Add(n); return [.. m];"), TestCase("List<int> m = [.. a]; m.Add(n); return [.. m];"), TestCase("List<int> m = [.. Table]; return [.. m];"), TestCase("List<int> m = [.. a.AsSpan(1)]; m.Add(n); return [.. m];")]
  [TestCase("List<int> m = [.. a.Where(x => x != n)]; m.Add(4); return [.. m];"), TestCase("l = [.. l]; l.Add(n);"), TestCase("var m = l; m = [.. a[1..]]; m.Add(n); return [.. m];"), TestCase("return [SumList([.. a]), SumList([.. a.Where(x => x > n)])];")]
  public void List_HoldsTheElementsOfTheSource(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 1: each kind of source into a span.</summary>
  [TestCase("ReadOnlySpan<int> v = [.. l]; return [.. v];"), TestCase("Span<int> v = [.. a]; v[0] = 9; return [.. v];"), TestCase("return [SumOf([.. l]), SumOf([.. a]), n];"), TestCase("Span<int> v = [.. Table]; v[n] = 1; return [Table[n], v[n]];")]
  public void Span_HoldsTheElementsOfTheSource(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 2: sources without elements, and slices that end at and behind the end of their array.</summary>
  [TestCase("return [.. new int[n]];"), TestCase("return [.. new List<int>()];"), TestCase("return [.. a.AsSpan(0, n)];"), TestCase("return [.. a.AsSpan(n)];"), TestCase("return [.. a[..n]];"), TestCase("return [.. a[1..n]];")]
  [TestCase("List<int> m = [.. a.AsSpan(0, n)]; return [.. m];"), TestCase("l.Clear(); List<int> m = [.. l]; return [.. m];")]
  public void Boundaries_AreThoseOfDotNet(string body) => AgreesWithDotNet(body, 0, 1, 2, 3, 4);

  /// <summary>Test design 3: each element type of numbers.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double")]
  public void EveryElement_IsCopied(string type)
    => AgreesWithDotNet($"var m = new List<{type}> {{ 1, ({type})n, 100 }}; {type}[] x = [.. m]; {type}[] y = [.. x]; List<{type}> z = [.. y]; return [(int)x[1], (int)y[2], (int)z[0], z.Count];", 0, 1);

  /// <summary>Test design 3: texts, characters, truth values and objects.</summary>
  [TestCase("var m = new List<string> { \"ab\", \"c\" }; string[] x = [.. m]; List<string> y = [.. x]; y.Add(x[1]); return [x[0].Length, y.Count, m.Count];"), TestCase("var m = new List<char> { 'x', (char)(n + 65) }; char[] x = [.. m]; return [x[1]];")]
  [TestCase("var m = new List<bool> { true, n > 1 }; List<bool> x = [.. m]; x[0] = false; return [x[1] ? 2 : 1, m[0] ? 2 : 1];"), TestCase("var m = new List<Box> { new Box(a) }; List<Box> x = [.. m]; x[0].V[0] = 9; x.Add(x[0]); return [m[0].V[0], x.Count, m.Count];")]
  [TestCase("var m = new List<int[]> { a, new int[n] }; int[][] x = [.. m]; x[0][0] = 9; return [a[0], x[1].Length];")]
  public void OtherElements_AreCopied(string body) => AgreesWithDotNet(body, 0, 2);

  /// <summary>Test design 4: neither the source nor the copy sees a write to the other.</summary>
  [TestCase("int[] c = [.. a]; c[0] = 9; a[1] = 8; return [Sum(c), Sum(a)];"), TestCase("int[] c = [.. l]; c[0] = 9; l[1] = 8; l.Add(4); return [Sum(c), c.Length, l.Count];"), TestCase("int[] c = [.. Table]; c[n] = 1; return [Table[n], c[n]];")]
  [TestCase("List<int> m = [.. l]; l.Add(1); m[0] = 9; return [m.Count, l[0]];"), TestCase("Span<int> v = a; int[] c = [.. v]; v[0] = 9; return [c[0], a[0]];")]
  public void Copy_IsApartFromItsSource(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 5: each place a value may stand.</summary>
  [TestCase("a = [.. l]; return [Sum(a)];"), TestCase("return [Sum([.. l]), n];"), TestCase("var b = new Box(a); b.V = [.. l]; return [Sum(b.V)];"), TestCase("return [Sum(Arrow(l))];"), TestCase("return [Sum(Made([.. Table], 0))];")]
  [TestCase("if (n > 0) return n > 1 ? [.. l] : [.. a]; return n > 5 ? a : [.. l];"), TestCase("Func<List<int>, int[]> f = m => [.. m]; return [Sum(f(l))];"), TestCase("int[] H() { return [.. a]; } return [Sum(H())];")]
  public void EveryPlace_TakesTheCopy(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 6: the source is evaluated once, and nothing is assigned where it throws.</summary>
  [TestCase("return [.. Same(l)];"), TestCase("return [.. Made(a, n)];"), TestCase("List<int> m = [.. Same(l)]; return [.. m];"), TestCase("l = [.. Made(a, n)];"), TestCase("var b = new Box(a); try { b.V = [.. Made(l.ToArray(), n)]; } catch (InvalidOperationException) { } return [.. b.V];"), TestCase("return [.. Same(l).ToArray()];")]
  public void Source_IsEvaluatedOnce(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 6: an array that is null.</summary>
  [TestCase("var b = new Box(a); b.V = null; return [.. b.V];"), TestCase("var b = new Box(a); b.V = null; List<int> m = [.. b.V]; return [.. m];")]
  public void NullArray_IsThatOfDotNet(string body) => AgreesWithDotNet(body, 0);

  /// <summary>Test design 7: one copy is made, also of what is a copy itself.</summary>
  [TestCase("return [.. l];"), TestCase("return [.. a];"), TestCase("return [.. l.ToArray()];"), TestCase("return [.. a.AsSpan(1).ToArray()];"), TestCase("return [.. a[1..]];")]
  public void OneCopy_IsMade(string body) {
    var function = AgreesWithDotNet(body, 1).Functions.Single(function => function.Name == "G");
    var copies = IrTree.Nodes(function.Body).Count(node => node is IrIntrinsic { Op: IrIntrinsicOp.ViewToArray } or IrCollection { Op: IrCollectionOp.ListCopyToArray });
    Assert.That(copies, Is.EqualTo(1));
  }

  /// <summary>Test design 5: no variable holds a span in an <c>async</c> method, where C# before version 13 allows none.</summary>
  [TestCase("List<int> m = [.. a.AsSpan(1)]; return m.Count + await H(2);"), TestCase("var m = new List<int>(); m = [.. a[1..]]; return m.Count + await H(2);")]
  public void AsyncMethod_HoldsNoSpan(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", $$"""
      using System; using System.Collections.Generic; using System.Threading.Tasks;
      public static class Snippet { static async Task<int> H(int n) { return n; } public static async Task<int> F(int[] a) { {{body}} } }
      """);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body), Has.None.Matches<IrExpr>(node => node is IrLocalRef { Type.IsView: true }));
  }

  /// <summary>Test design 7: the C# written back compiles and gives the same.</summary>
  [TestCase("return [.. l];"), TestCase("int[] c = [.. a]; c[0] = 9; List<int> m = [.. c]; List<int> k = [.. m]; return [.. k];"), TestCase("ReadOnlySpan<int> v = [.. a.Where(x => x > n)]; return [.. v];")]
  public void WrittenBack_GivesTheSame(string body) {
    var module = AgreesWithDotNet(body, 1);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.CompileSource(text).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 8: what stays refused.</summary>
  [TestCase("return [.. a, 1];", "a spread beside other elements"), TestCase("return [1, .. a];", "a spread beside other elements"), TestCase("return [.. a, .. l];", "a spread beside other elements"), TestCase("List<int> m = [.. a, 1];", "a spread beside other elements")]
  [TestCase("var b = new byte[2]; return [.. b];", "a spread of byte[] in int[]"), TestCase("var b = new List<byte>(); return [.. b];", "a spread of List<byte> in int[]"), TestCase("var b = new byte[2]; List<int> m = [.. b];", "a spread of byte[] in List<int>")]
  [TestCase("char[] c = [.. \"abc\"]; return [c[0]];", "a spread of string in char[]"), TestCase("var h = new HashSet<int>(); return [.. h];", "a spread of HashSet<int> in int[]"), TestCase("string[] t = [\"a\"]; string[] u = [.. t];", "a spread of string[] in string[]"), TestCase("HashSet<int> h = [.. a];", ""), TestCase("IEnumerable<int> e = [.. a];", "a spread of int[] in IEnumerable<int>")]
  [TestCase("return [SumList([.. l])];", "a spread of List<int> in List<int> inside an expression"), TestCase("return [SumList([.. a.AsSpan()])];", "a spread of Span<int> in List<int> inside an expression"), TestCase("return [SumList([.. Table])];", "a spread of int[] in List<int> inside an expression"), TestCase("l.AddRange([.. a]);", "a spread in a collection expression")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
