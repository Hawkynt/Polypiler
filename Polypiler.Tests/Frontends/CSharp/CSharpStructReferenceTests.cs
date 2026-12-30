using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Structs passed by <c>ref</c>, <c>out</c> and <c>in</c> (#4475): what the module computes, interpreted and written
/// back as C#, against the C# compiler's build of the same source, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class CSharpStructReferenceTests {

  private const string Types = "public struct P { public int X; public int Y; } public readonly struct Q { public readonly int A; public readonly byte B; public Q(int a, byte b) { A = a; B = b; } public int Sum() => A + B; } "
    + "public readonly record struct R(int X, int Y); public struct Box { public P In; public int Z; } ";

  private static string Snippet(string members, string body) => $"using System; {Types} public static class Snippet {{ {members} public static int F(int n) {{ {body} }} }}";

  private static void AgreesWithDotNet(string members, string body) {
    var source = Snippet(members, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 2, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }
  }

  /// <summary>Test design 1: each mode, and what is done with the struct through it.</summary>
  [TestCase("private static void M(ref P p) => p = new P { X = p.Y, Y = p.X + 1 };", "var p = new P { X = n, Y = 3 }; M(ref p); M(ref p); return p.X * 10 + p.Y;", TestName = "structs: ref, the whole of it")]
  [TestCase("private static void M(ref P p, int by) { p.X = by; p.Y += p.X; p.X++; --p.Y; }", "var p = new P { X = n, Y = 3 }; M(ref p, n * 2); return p.X * 10 + p.Y;", TestName = "structs: ref, its fields")]
  [TestCase("private static bool T(int[] d, int i, out R r) { if (i < 0 || i >= d.Length) { r = default; return false; } r = new R(d[i], i); return true; }", "return T([4, 5, 6], n, out var r) ? r.X * 10 + r.Y : r.X - 1;", TestName = "structs: out")]
  [TestCase("private static int M(in Q q, in R r) => q.Sum() * 3 + r.X - r.Y;", "var q = new Q(n, 7); return M(in q, new R(n, 2)) + M(q, default);", TestName = "structs: in")]
  [TestCase("private static int M(ref readonly Q q) => q.A * 3 + q.B;", "var q = new Q(n, 7); return M(in q);", TestName = "structs: ref readonly")]
  [TestCase("private static void Up(ref int x) => x += 2; private static void M(ref P p) { Up(ref p.X); Up(ref p.Y); Up(ref p.X); }", "var p = new P { X = n }; M(ref p); return p.X * 10 + p.Y;", TestName = "structs: a field passed on")]
  [TestCase("private static void N(ref P p) => p.Y = p.X + 4; private static void M(ref P p) { p.X *= 3; N(ref p); }", "var p = new P { X = n }; M(ref p); return p.X * 10 + p.Y;", TestName = "structs: passed on")]
  [TestCase("private static void M(ref P p) { var q = p; q.X = 9; p.Y = q.X; }", "var p = new P { X = n }; M(ref p); return p.X * 10 + p.Y;", TestName = "structs: a copy is its own")]
  [TestCase("private static void M(ref P p) => (p.X, p.Y) = (p.Y, p.X);", "var p = new P { X = n, Y = 4 }; M(ref p); return p.X * 10 + p.Y;", TestName = "structs: two fields exchanged")]
  [TestCase("private static void M(ref Box b) { b.In.X += 5; b.Z = b.In.X; }", "var b = new Box { Z = n }; b.In.X = n; M(ref b); return b.In.X * 10 + b.Z;", TestName = "structs: a field of a field")]
  public void Parameter_IsTheStruct(string members, string body) => AgreesWithDotNet(members, body);

  /// <summary>Test design 2: the type, the place that is named and the function that takes it.</summary>
  [TestCase("private static void M(out (int A, int B) t, int n) => t = (n, n + 1);", "M(out var t, n); return t.A * 10 + t.B;", TestName = "kinds: a tuple")]
  [TestCase("private static bool M(int n, out DateTime d) { if (n < 1) { d = default; return false; } d = new DateTime(2020, n, 3); return true; }", "return M(n, out var d) ? d.Month : d.Year;", TestName = "kinds: a date")]
  [TestCase("private static void M(ref TimeSpan t) => t += TimeSpan.FromSeconds(5);", "var t = TimeSpan.FromSeconds(n); M(ref t); return (int)t.TotalSeconds;", TestName = "kinds: a duration")]
  [TestCase("private static void M(ref ReadOnlySpan<byte> s) => s = s[1..];", "ReadOnlySpan<byte> s = new byte[] { 1, 2, 3 }; M(ref s); if (n > 1) M(ref s); return s[0] * 10 + s.Length;", TestName = "kinds: a span")]
  [TestCase("private static void M(byte[] a, out Span<byte> s) => s = a.AsSpan(1);", "var a = new byte[3]; M(a, out var s); s[n & 1] = 5; return a[1] * 10 + a[2] + s.Length;", TestName = "kinds: a span given out")]
  [TestCase("private static void M(ref Memory<byte> m) => m = m[1..];", "var a = new byte[4]; Memory<byte> m = a; M(ref m); m.Span[0] = (byte)n; return a[1] * 10 + m.Length;", TestName = "kinds: a memory")]
  [TestCase("private struct E { } private static int M(ref E e) => 3;", "var a = new E[1]; return M(ref a[0]) + n;", TestName = "kinds: a struct without fields")]
  [TestCase("private static void M(ref P p) => p.X += 3;", "var a = new P[2]; M(ref a[1]); M(ref a[n & 1]); return a[0].X * 10 + a[1].X;", TestName = "places: an element")]
  [TestCase("private static void M(ref P p) => p.X += 3;", "var b = new Box(); M(ref b.In); b.In.X += n; M(ref b.In); return b.In.X;", TestName = "places: a field")]
  [TestCase("private static int M(int n, out R r) { r = new R(n, 1); return r.X; }", "return M(n, out _) + M(3, out R r) + r.Y;", TestName = "places: a discard")]
  [TestCase("public sealed class C { P _p; void M(ref P p) => p.X += _p.Y + 1; public int G(int n) { _p = new P { Y = n }; M(ref _p); M(ref _p); return _p.X; } }", "return new C().G(n);", TestName = "functions: a method of an object")]
  [TestCase("", "var p = new P { X = n }; M(ref p); return p.X; static void M(ref P p) => p.X *= 3;", TestName = "functions: a local function")]
  public void Form_IsTheSame(string members, string body) => AgreesWithDotNet(members, body);

  /// <summary>Test design 3: two names for one place, a place outside and a trap between two writes.</summary>
  [TestCase("private static int M(ref P p, ref P q) { p.X = 4; q.X += 3; return p.X; }", "var p = new P { X = n }; return M(ref p, ref p) * 10 + p.X;", TestName = "bounds: one struct twice")]
  [TestCase("private static int M(ref P p, ref int x) { x = 4; p.X += 3; p = new P { X = p.X * 2 }; return x; }", "var p = new P { X = n }; return M(ref p, ref p.X) * 10 + p.X;", TestName = "bounds: the struct and its field")]
  [TestCase("private static void M(ref P p) => p.X += 3;", "var a = new P[2]; M(ref a[n]); return a[0].X * 10 + a[1].X;", TestName = "bounds: an index outside")]
  [TestCase("private static void M(ref P p, int n) { p.X = 7; p.Y = 12 / n; }", "var p = new P { X = 1 }; try { M(ref p, n); } catch (DivideByZeroException) { p.X += 100; } return p.X * 10 + p.Y;", TestName = "bounds: a trap between two writes")]
  public void Place_IsOne(string members, string body) => AgreesWithDotNet(members, body);

  /// <summary>Test design 3: an <c>out</c> struct whose fields are written behind the whole of it, wherever that stands.</summary>
  [TestCase("p = default; p.X = n; p.Y = 3; return;", TestName = "given: in front")]
  [TestCase("if (n > 1) { p = new P { Y = 1 }; p.X = n; } else { p = default; p.Y -= n; }", TestName = "given: in each branch")]
  [TestCase("if (n > 1) p = default; else p = new P { X = 5 }; p.Y = n;", TestName = "given: by both branches")]
  [TestCase("if (Try(n, out p)) p.X += 3;", TestName = "given: by the condition")]
  [TestCase("Try(n, out p); for (var i = 0; i < 3; ++i) { p.X += i; p.Y = p.X; }", TestName = "given: in front of a loop")]
  [TestCase("switch (n) { case 1: p = default; p.X = 5; break; default: p = new P { X = 2 }; --p.X; break; }", TestName = "given: in a section")]
  [TestCase("p = new P { X = n, Y = 2 }; Up(ref p.X); (p.X, p.Y) = (p.Y, p.X);", TestName = "given: a field passed on")]
  [TestCase("p = new P { X = n }; ++p.X; p.Y++; p.Y--; p.Y += -p.X; if (!(p.X > 3)) p.Y = ~p.Y;", TestName = "given: steps of the fields")]
  [TestCase("if (!Try(n, out p) && p.X > 2) return; p.Y = -p.X;", TestName = "given: read in the condition")]
  public void OutStruct_IsGivenAsAWhole(string body)
    => AgreesWithDotNet($"private static void Up(ref int x) => x += 2; private static bool Try(int n, out P p) {{ p = new P {{ X = n, Y = 1 }}; return n > 1; }} private static void M(int n, out P p) {{ {body} }}", "M(n, out var p); return p.X * 10 + p.Y;");

  /// <summary>Test design 4: an <c>out</c> struct that is given field by field, on each path or on one.</summary>
  [TestCase("p.X = n; p.Y = 3;", TestName = "refused: field by field")]
  [TestCase("if (n > 1) { p = default; return; } p.X = n; p.Y = 3;", TestName = "refused: field by field on one path")]
  [TestCase("(p.X) = n; p.Y = 3;", TestName = "refused: a field in parentheses")]
  [TestCase("(p.X, p.Y) = (n, 3);", TestName = "refused: the fields of a tuple")]
  [TestCase("Set(n, out p.X); p.Y = 1;", TestName = "refused: a field as an out argument")]
  [TestCase("p.X = n; p.Y = 3; p = new P { X = p.X };", TestName = "refused: the whole behind the fields")]
  [TestCase("p.X = n; p.X++; p.Y = p.X;", TestName = "refused: a field stepped")]
  [TestCase("while (true) { p.X = n; p.Y = 3; break; }", TestName = "refused: in a loop")]
  public void OutStruct_GivenByField_IsRefused(string body)
    => Assert.That(Refusal($"private static void Set(int n, out int x) => x = n; private static void M(int n, out P p) {{ {body} }}", "M(n, out var p); return p.X * 10 + p.Y;"), Does.Contain("the out parameter p of a struct, which is given field by field"));

  /// <summary>Test design 4: the first field of a field, and an expression as the body.</summary>
  [TestCase("private static void M(int n, out Box b) { b.In.X = n; b.In.Y = 1; b.Z = 2; }", "M(n, out var b); return b.Z;", TestName = "refused: a field of a field")]
  [TestCase("private static void M(int n, out One o) => o.X = n; private struct One { public int X; }", "M(n, out var o); return o.X;", TestName = "refused: an expression as the body")]
  public void OutStruct_OfAnyShape_IsRefused(string members, string body)
    => Assert.That(Refusal(members, body), Does.Contain("of a struct, which is given field by field"));

  /// <summary>Test design 4: C# asks for no value of a struct that holds nothing, the IR does.</summary>
  [Test]
  public void OutStruct_WithoutFields_IsRefused()
    => Assert.That(Refusal("private struct E { public static int S = 1; } private static int M(out E e) => 3;", "return M(out var e) + n;"), Does.Contain("the out parameter e of a struct without fields"));

  /// <summary>Test design 4: a method that writes its struct has no form, by reference or not.</summary>
  [Test]
  public void MethodThatWritesTheStruct_IsRefused()
    => Assert.That(Refusal("public struct W { public int X; public void Up() => ++X; } private static void M(ref W w) => w.Up();", "var a = new W[1]; M(ref a[0]); return a[0].X;"), Does.Contain("the method Up of a struct, which writes the struct"));

  private static string Refusal(string members, string body) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(members, body));
    Assert.That(result.Module, Is.Null);
    return string.Join('\n', result.Diagnostics.Select(diagnostic => diagnostic.ToString()));
  }
}
