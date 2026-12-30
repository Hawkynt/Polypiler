using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays of truth values, <c>bool[]</c> (#3194), as variables, parameters, fields, tables and rows, and
/// <c>Array.Fill</c> and <c>Array.Clear</c> of a whole one, held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpTruthArrayTests {

  /// <summary>The elements of an array as the digits of a number, behind a one that keeps the length.</summary>
  private const string Bits = "private static int Bits(bool[] a) { var r = 1; foreach (var b in a) r = r * 2 + (b ? 1 : 0); return r; }";

  private static string Source(string members, string types = "")
    => $"#nullable disable\nusing System; using System.Collections.Generic; using System.Linq; public static class Snippet {{ {members} {Bits} }} {types}";

  private static IrModule AgreesWithDotNet(string source, IEnumerable<object[]> arguments) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    Assert.Multiple(() => {
      foreach (var list in arguments) {
        var call = new PrototypeCall("F", list);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
      }
    });
    return module;
  }

  private static IEnumerable<object[]> Numbers(params int[] values) => values.Select(value => new object[] { value });

  /// <summary>Test design 1: a sieve marks, reads and counts the elements.</summary>
  [Test]
  public void Sieve_MarksItsElements()
    => AgreesWithDotNet(
      Source("public static int F(int n) { var composite = new bool[n + 1]; var count = 0; for (var i = 2; i <= n; ++i) { if (composite[i]) continue; ++count; for (var k = i * i; k <= n; k += i) composite[k] = true; } return count; }"),
      Numbers(0, 1, 2, 3, 4, 30, 97, 100));

  /// <summary>Test design 2: an element is assigned, combined, negated and used in every form a truth value has.</summary>
  [TestCase("a[i] = true;"), TestCase("a[i] = !a[i];"), TestCase("a[i] = a[0] = n > 1;")]
  [TestCase("a[^1] = true;"), TestCase("a[i] = a[0] && a[2] || a[i];"), TestCase("(a[0], a[i]) = (a[i], a[0]);"), TestCase("if (a[i] == a[0]) a[2] = !a[2];")]
  [TestCase("a[i] = a[i] ? n > 1 : a[0];"), TestCase("var k = i; a[k++] = k > 1; a[0] = a[0] != (k == 2);")]
  [TestCase("var b = a; b[i] = !b[i];"), TestCase("a = new[] { a[i], n > 2 };"), TestCase("a = [a[i], true, n > 2];"), TestCase("a = [];")]
  public void Element_IsATruthValue(string statement)
    => AgreesWithDotNet(
      Source($"public static int F(int n) {{ bool[] a = {{ true, false, n > 1 }}; var i = n; {statement} return Bits(a) * 10 + a.Length; }}"),
      Numbers(-1, 0, 1, 2, 3));

  /// <summary>Test design 2: a length below zero traps as .NET's does.</summary>
  [Test]
  public void Length_BelowZero_Traps() => AgreesWithDotNet(Source("public static int F(int n) => Bits(new bool[n]);"), Numbers(-1, 0, 1, 9));

  /// <summary>Test design 3: every place an array of numbers may stand in.</summary>
  [TestCase("public static int F(int n) { var s = new State(n); s.Mark(n - 1); return s.Count() + (s.Seen[0] ? 100 : 0); }", "public sealed class State(int n) { public bool[] Seen { get; } = new bool[n]; private readonly bool[] _twice = new bool[n]; public void Mark(int i) { this._twice[i] = this.Seen[i]; this.Seen[i] = true; } public int Count() { var c = 0; for (var i = 0; i < this.Seen.Length; ++i) c += (this.Seen[i] ? 1 : 0) + (this._twice[i] ? 10 : 0); return c; } }", TestName = "field and property of a class")]
  [TestCase("private static readonly bool[] _signed = [false, true, true, false]; public static int F(int n) => _signed[n] ? _signed.Length : 0;", "", TestName = "constant table")]
  [TestCase("public static readonly bool[] Signed = { false, true, true, false }; public static int F(int n) => Signed[n] ? 1 : 0;", "", TestName = "public constant table")]
  [TestCase("private static readonly bool[] _seen = new bool[4]; public static int F(int n) { var before = _seen[n]; _seen[n] = true; var r = Bits(_seen); _seen[n] = before; return r; }", "", TestName = "state of the module")]
  [TestCase("private static readonly bool[] _odd = Build(); private static bool[] Build() { var t = new bool[5]; for (var i = 0; i < t.Length; ++i) t[i] = (i & 1) != 0; return t; } public static int F(int n) => _odd[n] ? 1 : 0;", "", TestName = "table that is computed")]
  [TestCase("private static readonly bool[] _t = [true, false, true]; public static int F(int n) { var s = 0; foreach (var t in _t) s = s * 2 + (t ? n : 1); return s + Bits(_t); }", "", TestName = "table that is handed on")]
  [TestCase("public static int F(int n) { bool[][] rows = [new bool[n], [true, false]]; rows[0][n - 1] = rows[1][0]; return Bits(rows[0]) * 100 + Bits(rows[1]); }", "", TestName = "rows")]
  [TestCase("public static int F(int n) { var rows = new bool[n][]; for (var y = 0; y < n; ++y) rows[y] = new bool[y + 1]; rows[n - 1][0] = true; return Bits(rows[n - 1]); }", "", TestName = "rows given in a loop")]
  [TestCase("public static int F(int n) { Func<int, bool[]> make = k => new bool[k]; return Bits(make(n)); }", "", TestName = "result of a delegate")]
  [TestCase("public static int F(int n) { G(n, out var a); return Bits(a); } private static void G(int n, out bool[] a) => a = new bool[n];", "", TestName = "out parameter")]
  public void Array_StandsWhereAnArrayOfNumbersMay(string members, string types) => AgreesWithDotNet(Source(members, types), Numbers(0, 1, 2, 3, 4));

  /// <summary>Test design 4: a whole array is filled and cleared; what the value does or reads happens once and first.</summary>
  [TestCase("Array.Fill(a, true);"), TestCase("Array.Fill(a, n > 1);"), TestCase("Array.Fill(a, a[0]);"), TestCase("Array.Fill(a, !a[n - 1]);"), TestCase("Array.Clear(a);")]
  [TestCase("Array.Fill(a, true); Array.Clear(a); a[0] = true; Array.Fill(a, a[^1]);"), TestCase("var c = 0; Array.Fill(a, c++ == 0); a[0] = a[0] != (c == 1);"), TestCase("var b = a; Array.Fill(a, (a = new bool[2]).Length == 2); a[0] = b[0];")]
  [TestCase("if (n > 1) Array.Fill(a, true); else Array.Clear(a);"), TestCase("Array.Clear(Made(a));"), TestCase("var m = new int[n]; Array.Fill(m, 5); a[0] = m[n - 1] == 5; Array.Clear(m); a[n - 1] = m[0] == 0;")]
  public void WholeArray_IsFilledAndCleared(string statement)
    => AgreesWithDotNet(
      Source($"public static int F(int n) {{ _made = 0; var a = new bool[n]; if (n > 0) a[0] = true; {statement} return Bits(a) * 10 + _made; }} private static int _made; private static bool[] Made(bool[] a) {{ ++_made; return a; }}"),
      Numbers(0, 1, 2, 9));

  /// <summary>Test design 4: a table that is filled or cleared is state of the module, and a method may be nothing but the call.</summary>
  [Test]
  public void FilledTable_IsState()
    => AgreesWithDotNet(
      Source("private static readonly bool[] _t = [true, false, true]; public static int F(int n) { if (n == 0) Reset(); else Set(n > 1); return Bits(_t); } private static void Reset() => Array.Clear(_t); private static void Set(bool v) => Array.Fill(_t, v);"),
      Numbers(1, 0, 2, 0));

  /// <summary>Test design 5: the searches of <c>Array</c>, LINQ and lists take the elements.</summary>
  [TestCase("Array.IndexOf(a, true)"), TestCase("Array.TrueForAll(a, static b => b) ? 1 : 0"), TestCase("Array.Exists(a, b => !b) ? 1 : 0"), TestCase("a.Count(b => b)"), TestCase("a.Any(b => b) ? 1 : 0"), TestCase("a.All(b => b) ? 1 : 0")]
  [TestCase("new List<bool>(a).Count"), TestCase("a.Contains(true) ? 1 : 0"), TestCase("Bits(a.Select(b => !b).ToArray())")]
  public void Searches_TakeTheElements(string value)
    => AgreesWithDotNet(Source($"public static int F(int n) {{ var a = new bool[n]; for (var i = 0; i < n; ++i) a[i] = i % 3 == 1; return {value}; }}"), Numbers(0, 1, 2, 5));

  /// <summary>Test design 6: the C# written for the newest and the oldest profile compiles.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void GeneratedCSharp_Compiles(string profile) {
    var target = CSharpProfile.Parse(profile);
    var module = PrototypeFixture.Import(
      "Snippet.cs",
      Source("private static readonly bool[] _t = [true, false, true]; public static int F(int n) { var a = new bool[n]; Array.Fill(a, true); a[n - 1] = _t[n]; bool[][] rows = [a, new bool[2]]; Array.Clear(rows[1]); return Bits(rows[0]) + Bits(rows[1]); }"));
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 7: what the IR has no operation for is refused by name, never written wrong.</summary>
  [TestCase("Array.Copy(a, b, 2);", "Array.Copy of bool[]"), TestCase("Array.Copy(a, 0, b, 1, 2);", "Array.Copy of bool[]"), TestCase("a.CopyTo(b, 0);", "Array.CopyTo of bool[]"), TestCase("Buffer.BlockCopy(a, 0, b, 0, 1);", "Buffer.BlockCopy of bool[]")]
  [TestCase("Array.Clear(a, 0, 1);", "Array.Clear of a part of bool[]"), TestCase("Array.Fill(a, true, 0, 1);", "Array.Fill of a part of bool[]"), TestCase("Array.Fill(value: true, array: a);", "InvocationExpression"), TestCase("Span<bool> s = a; s[0] = true;", "System.Span<bool>")]
  [TestCase("a.AsSpan().Clear();", "MemoryExtensions.AsSpan of a span of bool"), TestCase("var g = new bool[2, 2]; Array.Clear(g, 0, 2);", "Array.Clear of a part of bool[]")]
  public void Operation_WithoutAForm_IsRefusedByName(string statement, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", Source($"public static int F(int n) {{ var a = new bool[3]; var b = new bool[3]; {statement} return Bits(b); }}"));
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith("PLY1002").And.Contains(construct));
    });
  }

}
