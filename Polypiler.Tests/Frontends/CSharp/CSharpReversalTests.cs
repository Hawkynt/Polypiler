using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Reversals of arrays, lists and spans in place (#3932), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpReversalTests {

  private static string Source(string body) => $$"""
    using System; using System.Collections.Generic; using System.Linq;
    public struct Pair { public int A; public byte B; }
    public sealed class Node(int id) { public readonly int Id = id; }
    public sealed class Box { public byte[] Data = [1, 2, 3, 4, 5]; public void Turn() => Array.Reverse(this.Data); }
    public static class Snippet {
      private static readonly byte[] Table = [1, 2, 3];
      private static readonly byte[] Turned = [4, 5, 6];
      private static int _calls;
      private static int[] Made(int n) { ++_calls; var a = new int[n]; for (var i = 0; i < n; ++i) a[i] = i * i + 1; return a; }
      private static int Sum(ReadOnlySpan<int> s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      public static int F(int n) { _calls = 0; {{body}} }
    }
    """;

  private static string AgreesWithDotNet(string body) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    foreach (var argument in new[] { -1, 0, 1, 2, 3, 4, 5, 8 }) {
      var call = new PrototypeCall("F", [argument]);
      var expected = SpanFixtures.Outcome(built.Method("F"), call);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(expected), call.ToString());
      Assert.That(SpanFixtures.Outcome(written.Method("F"), call), Is.EqualTo(expected), $"{call} as written back\n{text}");
    }

    return text;
  }

  /// <summary>Test design 1 and 2: each form, over none, one, an even and an odd number of elements.</summary>
  [TestCase("var a = Made(n); Array.Reverse(a); return Sum(a);")]
  [TestCase("var a = Made(n); a.AsSpan().Reverse(); return Sum(a);")]
  [TestCase("var a = Made(8); a.AsSpan(1, n).Reverse(); return Sum(a);")]
  [TestCase("var a = Made(8); if (n < 7) Array.Reverse(a, 2, n); return Sum(a);")]
  [TestCase("var a = Made(8); if (n < 6) Array.Reverse(a, n, 3); return Sum(a);")]
  [TestCase("var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i * 7); l.Reverse(); return Sum(l.ToArray());")]
  [TestCase("var a = Made(8); Span<int> s = a; s[1..].Reverse(); MemoryExtensions.Reverse(s[..4]); return Sum(a);")]
  public void Form_ReversesAsInDotNet(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: element types.</summary>
  [TestCase("byte[] a = [1, (byte)n, 3]; Array.Reverse(a); return a[0] * 100 + a[1] * 10 + a[2];")]
  [TestCase("double[] a = [1.5, n]; Array.Reverse(a); return (int)(a[0] * 10 + a[1]);")]
  [TestCase("char[] a = ['x', (char)(n + 60)]; Array.Reverse(a); return a[0] * 1000 + a[1];")]
  [TestCase("bool[] a = [n > 2, false, true]; Array.Reverse(a); return (a[0] ? 1 : 0) + (a[2] ? 2 : 0);")]
  [TestCase("string[] a = [\"one\", \"three\"]; Array.Reverse(a); return a[0].Length * 10 + a[1].Length;")]
  [TestCase("var a = new Pair[3]; a[0].A = n; a[2].B = 7; Array.Reverse(a); a[0].A = 5; return a[2].A * 100 + a[0].B * 10 + a[2].B;")]
  [TestCase("var l = new List<Node> { new(1), new(n), new(3) }; l.Reverse(); return l[0].Id * 100 + l[1].Id * 10 + l[2].Id;")]
  [TestCase("var l = new List<Pair> { new() { A = n }, new() { A = 2 } }; l.Reverse(); return l[0].A * 100 + l[1].A;")]
  public void Element_IsOfAnyType(string body) => AgreesWithDotNet(body);

  /// <summary>Test design 3: what is reversed; it is evaluated once.</summary>
  [TestCase("var b = new Box(); b.Turn(); Array.Reverse(b.Data, 0, 2); return b.Data[0] * 10 + b.Data[4];")]
  [TestCase("Array.Reverse(Made(n < 0 ? 0 : n)); return _calls;")]
  [TestCase("Array.Reverse(Turned); var r = Turned[0] * 100 + Turned[2] * 10 + Table[1]; Array.Reverse(Turned); return r * 10 + Turned[0];")]
  [TestCase("Array.Reverse(Turned, 1, 2); var r = Turned[1]; Array.Reverse(Turned, 1, 2); return r * 10 + Turned[1];")]
  [TestCase("var a = Made(3); for (var i = 0; i < 3; ++i) { Array.Reverse(a); a[0] += i; } return Sum(a);")]
  [TestCase("var l = new List<int> { 1, 2, 3 }; var r = 0; foreach (var x in new int[] { 1, 2 }) { l.Reverse(); r = r * 10 + l[0]; } return r;")]
  [TestCase("var l = new List<int> { 1, 2, 3 }; var m = new List<int> { 4, 5 }; var r = 0; foreach (var x in l) { m.Reverse(); r = r * 10 + m[0]; } return r;")]
  public void Reversed_IsAnyPlace(string body) => AgreesWithDotNet(body);

  /// <summary>The loop stands in the function, with no call of the library.</summary>
  [Test]
  public void Output_HasNoCall() => Assert.That(AgreesWithDotNet("var a = Made(3); Array.Reverse(a); return a[0];"), Does.Not.Contain("Reverse"));

  /// <summary>Test design 4: a part that ends behind the array traps as every view outside its array does, where .NET throws an <c>ArgumentException</c> that is no <c>ArgumentOutOfRangeException</c>.</summary>
  [TestCase("Array.Reverse(a, 2, n)")]
  [TestCase("Array.Reverse(a, n, 3)")]
  public void Part_BehindTheEndTraps(string call) {
    var source = Source($"var a = Made(8); {call}; return Sum(a);");
    var outcome = PrototypeFixture.InterpretedOutcome(PrototypeFixture.Import("Snippet.cs", source), new("F", [7]));
    Assert.That((outcome, SpanFixtures.Outcome(GeneratedCSharp.CompileSource(source).Method("F"), new("F", [7]))), Is.EqualTo(("trap: argument out of range", "trap: index out of range")));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("var a = new int[2][]; for (var i = 0; i < 2; ++i) a[i] = new int[1]; Array.Reverse(a); return 0;", "Array.Reverse on an array of arrays")]
  [TestCase("var a = new int[2, 2]; Array.Reverse(a); return 0;", "Array.Reverse of an array of several dimensions")]
  [TestCase("var a = new bool[4]; Array.Reverse(a, 1, 2); return 0;", "Array.Reverse of a part of")]
  [TestCase("var l = new List<int> { 1, 2 }; l.Reverse(0, 2); return l[0];", "List<int>.Reverse")]
  [TestCase("var l = new List<int> { 1, 2 }; foreach (var x in l) l.Reverse(); return l[0];", "List.Reverse of the list a foreach walks")]
  [TestCase("var a = new int[2]; for (var i = 0; i < n; Array.Reverse(a)) ++i; return a[0];", "Array.Reverse as the step of a for")]
  [TestCase("var a = new int[2]; Array.Reverse(array: a); return a[0];", "PLY1002")]
  [TestCase("return new int[] { 1, n }.AsEnumerable().Reverse().First();", "Enumerable.Reverse")]
  public void OtherReversal_IsRefused(string body, string named) => Refused(Source(body), named);

  /// <summary>C# before version 13 has no span in an iterator, so a part is refused there; a whole array is not.</summary>
  [Test]
  public void Part_InAnIteratorIsRefused() {
    const string source = "using System; using System.Collections.Generic; public static class Snippet { public static IEnumerable<int> F(int n) { var a = new int[] { 1, 2, 3 }; REVERSE; yield return a[0]; } }";
    Refused(source.Replace("REVERSE", "Array.Reverse(a, 0, 2)"), "a reversal of a part in an async method or an iterator");
    Assert.That(CSharpFrontend.Import("Snippet.cs", source.Replace("REVERSE", "Array.Reverse(a)")).Module, Is.Not.Null);
  }

  private static void Refused(string source, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.ToString())), Does.Contain(CSharpFrontend.Unsupported).And.Contain(named));
  }

}
