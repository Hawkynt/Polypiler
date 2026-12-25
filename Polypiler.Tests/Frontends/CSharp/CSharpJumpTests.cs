using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>goto</c> to a label and to a section of a <c>switch</c> (#3234), held against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpJumpTests {

  private static IrModule AgreesWithDotNet(string members) {
    var source = $"#pragma warning disable CS0164\nusing System; using System.Collections.Generic; {(members.Contains("public static class") ? members : $"public static class Snippet {{ {members} }}")}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in new[] { -1, 0, 1, 2, 3, 4, 7 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), $"{call}\n{text}");
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back\n{text}");
      }
    });
    return module;
  }

  private static void Agrees(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}");

  private static string Written(string body) => LegalizedCSharp.Emit(PrototypeFixture.Import("Snippet.cs", $"public static class Snippet {{ public static int F(int n) {{ {body} }} }}"), CSharpProfile.Parse("net10.0"))[0].Content;

  /// <summary>Test design 1: the tail of a hash, and the way out of three loops.</summary>
  [TestCase("var s = 1; switch (n) { case 3: s = s * 7 + 3; goto case 2; case 2: s = s * 7 + 2; goto case 1; case 1: s = s * 7 + 1; break; } return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 4; ++i) for (var j = 0; j < 4; ++j) for (var k = 0; k < 4; ++k) { s = s * 3 + k; if (i + j * k == n) goto done; } done: return s;")]
  public void TheFormsOfTheCorpora_ComputeWhatTheBuildDoes(string body) => Agrees(body);

  /// <summary>Test design 2: where a label stands.</summary>
  [TestCase("var s = 0; for (var i = 0; i < 5; ++i) { if (i == n) goto done; s += i; } done: s += 100; return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 5; ++i) { for (var j = 0; j < 3; ++j) if (i * j == n) goto next; s += i; next:; } return s;")]
  [TestCase("var s = 0; var i = 0; while (i < 5) { ++i; if (i == n) goto next; if (i == 4) continue; s = s * 5 + i; next: ; } return s;")]
  [TestCase("if (n > 1) goto end; n += 10; if (n == 10) goto end; n *= 2; end: return n;")]
  [TestCase("if (n > 0) { if (n % 2 == 0) goto wide; return n; } n += 5; wide: var w = n * 3; return w + 1;")]
  [TestCase("if (n == 1) goto a; if (n == 2) goto b; n += 100; a: n += 10; b: n += 1000; return n;")]
  [TestCase("if (n == 1) goto b; n += 100; if (n == 102) goto a; n += 7; b: n += 10; if (n == 11) goto a; ++n; a: n += 1000; return n;")]
  [TestCase("if (n == 1) goto b; if (n == 2) goto a; n += 7; a: n += 10; if (n == 12) goto c; ++n; b: n *= 3; if (n > 30) goto c; --n; c: return n;")]
  [TestCase("if (n == 1) goto a; if (n == 2) goto b; n = 9; a: b: return n;")]
  [TestCase("goto end; end: return n;")]
  [TestCase("switch (n) { case 1: if (n > 0) goto on; n = 50; on: n += 3; break; case 2: { foreach (var x in new[] { 1, 2, 3 }) if (x == n) goto two; n = 60; two: n += 4; } break; } return n;")]
  [TestCase("unused: n += 1; return n;")]
  [TestCase("var s = 0; for (var i = 0; i < 3; ++i) { if (n == i) goto next; else s += 5; ++s; next: s *= 2; } return s;")]
  [TestCase("switch (n) { case 1: n = 8; break; default: if (n > 2) goto end; break; } n += 40; end: return n;")]
  [TestCase("switch (n) { case 1: case 2: for (;;) { ++n; if (n > 5) goto end; } } end: return n * 2;")]
  public void Label_IsReached(string body) => Agrees(body);

  /// <summary>Test design 2: a variable of the statements a jump skips, read behind the label.</summary>
  [TestCase("if (n > 2) goto end; var a = n * 2; if (a == 2) goto end; n += a; end: a = n + 1; return a * n;")]
  [TestCase("if (n > 2) goto end; int a = 1, b = 2; n += a + b; end: a = 5; b = a + n; return a * b;")]
  [TestCase("if (n > 2) goto end; const int a = 1; n += a; end: return a + n;")]
  [TestCase("switch (n) { case 1: if (n > 0) goto end; var a = n; n += a; end: a = 6; n += a; break; case 2: a = 9; n = a; break; } return n;")]
  [TestCase("if (n > 2) goto end; Span<int> a = [n, 2]; n += a[0]; end: a = new int[] { n, 7 }; return a[0] * a[1];")]
  [TestCase("int v; while (true) { for (var i = 0; i < 9; ++i) if (i == n + 1) { v = i; goto done; } n -= 2; if (n < -5) return 0; } done: return v;")]
  [TestCase("string t; int[] a; double x; bool b; (int, int) p; while (true) { for (var i = 0; i < 9; ++i) if (i == n + 1) { t = \"ab\"; a = [i]; x = i; b = i > 2; p = (i, 2); goto done; } return 0; } done: return t.Length + a[0] + (int)x + (b ? 10 : 20) + p.Item1;")]
  [TestCase("switch (n) { case 1: int v; v = 7; goto case 2; case 2: while (true) { for (var i = 0; i < 9; ++i) if (i == n) { v = i; goto end; } return 5; } end: return v; } return n;")]
  [TestCase("switch (n) { case 1: int v; goto case 2; case 2: v = n; for (;;) { ++v; if (v > 5) goto end; } end: return v; } return n;")]
  [TestCase("int v; if (n > 1) { v = 3; goto end; } if (n < 0) return 0; v = n; end: return v;")]
  public void SkippedVariable_IsInScopeBehindTheLabel(string body) => Agrees(body);

  /// <summary>Test design 3: what a jump leaves.</summary>
  [TestCase("var s = 0; var l = new List<int> { 1, 2, 3 }; foreach (var i in l) { var j = 0; do { while (true) { ++j; if (j == n) goto done; if (j > 4) break; s += i; } ++j; } while (j < 8); } done: return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 4; ++i) { switch (i + n) { case 2: goto next; case 3: foreach (var x in new[] { 1, 2 }) { if (x == 2) goto done; s += x; } break; default: s += 9; break; } s *= 2; next:; } done: return s;")]
  [TestCase("var s = 0; try { for (var i = 0; ; ++i) { try { if (i == n) goto done; if (i == 6) throw new InvalidOperationException(); } finally { s += i; } } done: s += 100; } catch (InvalidOperationException) { s += 1000; } return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 4; ++i) { for (var j = 0; j < 4; ++j) { try { if (i * j == n) goto next; s += j; } catch (InvalidOperationException) { s = 0; } } s += 50; next:; } return s;")]
  [TestCase("var s = 0; do { ++s; for (var j = 0; j < 3; ++j) if (s + j == n) goto next; s += 2; next:; } while (s < 9); return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 9; ++i) { for (var j = 0; j < 3; ++j) { if (j == n) goto next; if (i == n) goto done; if (i + j == 9) goto next; ++s; } s += 10; next:; } done: return s;")]
  [TestCase("Func<int, int> f = x => { for (var i = 0; i < 9; ++i) for (var j = 0; j < 9; ++j) if (i * j == x) { x += i; goto found; } found: return x; }; for (var k = 0; k < 3; ++k) { if (k == n) goto end; n += f(k + 6); } end: return n;")]
  [TestCase("var s = 0; for (var i = 0; i < 3; ++i) for (var j = 0; j < 3; ++j) { if (i + j == n) goto done; for (var k = 0; k < 3; ++k) { if (k * j == n + 1) goto done; s += k; } } done: return s;")]
  public void Loops_AreLeft(string body) => Agrees(body);

  /// <summary>Test design 3: <c>break</c> and <c>continue</c> over statements a jump skips.</summary>
  [TestCase("var s = 0; for (var i = 0; i < 6; ++i) { if (i == n) goto on; if (i == 1) continue; if (i == 4) break; s += i; on: s = s * 3 + 1; } return s;")]
  [TestCase("var s = 0; var i = 0; while (i < 6) { ++i; if (i == n) goto on; switch (i) { case 1: continue; case 2: break; default: ++s; break; } if (i == 5) break; s += i; on: s = s * 3 + 1; } return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 6; ++i) { switch (i) { case 2: if (n > 2) goto on; if (n == 2) continue; if (n == 1) break; s += 7; on: s += 100; break; default: ++s; break; } s *= 2; } return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 6; ++i) { if (i == n) goto outer; for (var j = 0; j < 4; ++j) { if (j == n) goto inner; if (j == 2) continue; if (i == 3) break; s += j; inner: s += 5; } if (i == 4) continue; s += 1000; outer: ++s; } return s;")]
  [TestCase("var s = 0; for (var i = 0; i < 3; ++i) { if (i == n) goto a; if (i == 1) continue; { if (n > 5) goto b; if (n == 4) continue; if (n == 3) break; ++s; b: s += 10; } s += 100; a: s += 1000; } return s;")]
  [TestCase("static int G(ref int k, int n) { var s = 0; for (; k < 9; ++k) { for (var j = 0; j < 3; ++j) if (k + j == n) goto next; s += k; next:; } return s; } var k = 1; return G(ref k, n) * 100 + k;")]
  [TestCase("static int G(ref int k, int n) { var s = 0; for (; k < 9; ++k) { if (k == n) goto on; if (k == 3) continue; s += k; on: s += 50; } return s; } var k = 1; return G(ref k, n) * 100 + k;")]
  public void BreakAndContinue_KeepTheirStatement(string body) => Agrees(body);

  /// <summary>Test design 4 and 5: what a <c>switch</c> is on, the limits of its type among it.</summary>
  [TestCase("var s = 0; switch ((byte)(n + 252)) { case 255: s += 1; goto case 254; case 254: s += 2; goto case 0; case 0: s += 4; break; case 1: s += 8; break; } return s;")]
  [TestCase("var s = 0; switch ((sbyte)(n - 128)) { case -128: s += 1; goto case 127; case 127: s += 2; goto case -127; case -127: s += 4; break; } return s;")]
  [TestCase("var s = 0; switch (unchecked((ulong)(n - 2))) { case ulong.MaxValue: s += 1; goto case 0; case 0: s += 2; goto case ulong.MaxValue - 1; case ulong.MaxValue - 1: s += 4; goto case 1; case 1: s += 8; break; } return s;")]
  [TestCase("var s = 0; switch (unchecked((uint)(n - 2))) { case uint.MaxValue: s += 1; goto case 0; case 0: s += 2; goto case uint.MaxValue - 1; case uint.MaxValue - 1: s += 4; goto case 1; case 1: s += 8; break; } return s;")]
  [TestCase("var s = 0; switch (long.MaxValue - n) { case long.MaxValue: s += 1; goto case long.MinValue; case long.MinValue: s += 2; break; } return s;")]
  [TestCase("var s = 0; switch ((char)('a' + n)) { case 'a': s += 1; goto case 'c'; case 'c': s += 2; goto case 'b'; case 'b': s += 4; break; } return s;")]
  [TestCase("var s = 0; switch (n.ToString()) { case \"1\": s += 1; goto case \"3\"; case \"2\": case \"3\": s += 2; goto default; default: s += 4; break; case \"0\": s += 8; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case > 3: s += 1; goto case 2; case 2: s += 2; goto case 0; case 0: s += 4; break; case 1 or 3: s += 8; break; } return s;")]
  public void Switch_ReachesTheSection(string body) => Agrees(body);

  /// <summary>Test design 4: a <c>switch</c> on an enum, also a narrow one.</summary>
  [TestCase("int"), TestCase("byte"), TestCase("ulong")]
  public void SwitchOnAnEnum_ReachesTheSection(string type) => AgreesWithDotNet(
    $"public enum Kind : {type} {{ None, One, Two, Three }} public static class Snippet {{ public static int F(int n) {{ var s = 0; switch ((Kind)(n & 3)) {{ case Kind.Three: s += 1; goto case Kind.Two; case Kind.Two: s += 2; goto case Kind.One; case Kind.One: s += 4; break; }} return s; }} }}");

  /// <summary>Test design 4 and 5: the forms of a chain, <c>default</c> in every place of it.</summary>
  [TestCase("var s = 0; switch (n) { default: goto case 1; case 1: s += 1; break; case 2: s += 2; break; } return s;")]
  [TestCase("var s = 0; switch (n) { default: s += 4; goto case 1; case 1: s += 1; break; case 2: s += 2; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 1: s += 1; goto default; case 2: s += 2; goto default; case 4: s += 4; goto default; default: s += 8; break; case 3: s += 16; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 1: s += 1; goto case 2; default: s += 4; goto case 2; case 4: case 2: s += 2; goto case 7; case 7: s += 8; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 0: s += 1; goto case 7; case 2: s += 2; goto case 7; case 3: s += 4; goto case 7; case 7: s += 8; goto case 1; case 4: s += 16; goto case 1; case 1: s += 32; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 0: s += 1; goto case 7; case 2: case 3: case 4: s += 2; goto case 7; case 7: s += 8; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 0: s += 1; goto case 7; case 2: case 3: s += 2; goto case 7; default: s += 64; goto case 7; case 7: s += 8; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 3: n = 9; s += 1; goto case 2; case 2: n -= 5; s += n; goto case 1; case 1: s += 4; break; } return s * n;")]
  [TestCase("var s = 0; switch (n) { case 3: { s += 1; { s += 2; goto case 2; } } case 2: if (s > 1) break; s += 8; break; case 1: return 77; } return s;")]
  [TestCase("switch (n) { case 3: ++n; goto case 2; case 2: return n; case 1: goto case 2; default: throw new InvalidOperationException(); }")]
  [TestCase("var s = 0; for (var i = 0; i < 5; ++i) { switch (i) { case 3: ++s; goto case 1; case 1: if (n > 2) continue; if (n == 1) goto done; if (n == 2) break; s += 5; break; } s *= 2; } done: return s;")]
  [TestCase("var s = 0; switch (n) { case 3: if (s == 0) goto on; s = 7; on: goto case 1; case 1: s += 2; break; } return s;")]
  [TestCase("var s = 0; switch (n) { case 3: var a = 5; s += a; goto case 1; case 1: a = 6; s += a; break; } return s;")]
  [TestCase("var k = 0; var s = 0; switch (k++ + n) { case 3: ++s; goto case 1; case 1: s += 2; break; } return s * 10 + k;")]
  [TestCase("var s = 0; Action f = () => n = 50; switch (n) { case 3: f(); goto case 2; case 2: s += 2; goto case 1; case 1: s += 4; break; } return s + n;")]
  public void Sections_RunInTheOrderOfTheJumps(string body) => Agrees(body);

  /// <summary>Test design 6: an exception on the way.</summary>
  [TestCase("var a = new int[3]; for (var i = 0; i < 5; ++i) { for (var j = 0; j < 2; ++j) { a[i] = 12 / n; if (a[i] == 12) goto done; } } done: return a[0];")]
  [TestCase("switch (n) { case 0: n = 4 / n; goto case 1; case 1: return n; } if (n < 3) goto end; throw new InvalidOperationException(\"no\"); end: return 5;")]
  public void Exception_ComesOnTheWay(string body) => Agrees(body);

  /// <summary>Test design 7: everything else is refused by name.</summary>
  [TestCase("again: n -= 3; if (n > 0) goto again; return n;", "a goto backwards or into another section")]
  [TestCase("if (n == 1) goto on; n += 2; on: n -= 3; if (n > 0) goto on; return n;", "a goto backwards or into another section")]
  [TestCase("switch (n) { case 1: goto on; case 2: n = 9; on: ++n; break; } return n;", "a goto backwards or into another section")]
  [TestCase("switch (n) { case 1: if (n > 0) goto case 2; break; case 2: return 5; } return n;", "a goto case that is not the end of its section")]
  [TestCase("switch (n) { case 1: if (n > 0) goto default; break; default: return 5; } return n;", "a goto case that is not the end of its section")]
  [TestCase("switch (n) { case 1: --n; goto case 2; case 2: if (n < 0) return n; goto case 1; } return n;", "sections of a switch that go to each other in a circle")]
  [TestCase("if (n > 1) goto end; G(out var a); n += a; end: a = 3; return n + a; static void G(out int x) => x = 1;", "a variable behind a label that a skipped expression declares, a")]
  [TestCase("System.Span<int> v; if (n > 1) goto end; v = new int[2]; n += v.Length; end: return n;", "a variable of the type span<i32> without a value beside a goto")]
  [TestCase("var k = 2; if (n > 1) goto end; n = G(); end: return n; int G() => k;", "a label in a block with a local function that is a closure")]
  public void OtherJump_IsRefused(string body, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", $"public static class Snippet {{ public static int F(int n) {{ {body} }} }}");
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

  /// <summary>The structured form: tests of the value in a chain, and no loop of one pass where a loop ends at the label.</summary>
  [Test]
  public void WrittenForm_IsStructured() {
    var chain = Written("var s = 0; switch (n) { case 3: s += 3; goto case 2; case 2: s += 2; goto case 1; case 1: ++s; break; } return s;");
    var loops = Written("var s = 0; for (var i = 0; i < 4; ++i) { for (var j = 0; j < 4; ++j) { if (i * j == n) goto next; ++s; } s += 9; next:; } for (var i = 0; i < 9; ++i) if (i == n) goto done; s = 5; done: return s;");
    Assert.Multiple(() => {
      Assert.That(chain, Does.Contain("n >= 2").And.Contain("n == 3").And.Not.Contain("while"));
      Assert.That(loops, Does.Contain("continue;"));
    });
  }

  /// <summary>The interval of a variable a label stands in front of takes its later writes into account.</summary>
  [Test]
  public void LabelledDeclaration_IsNoConstant() => Agrees("long s = 0; var a = new int[8]; if (n > 90) goto on; s = 1; on: long at = 2; at += n + 4000000000; try { a[at] = 1; } catch (IndexOutOfRangeException) { return 7; } return (int)s;");

}
