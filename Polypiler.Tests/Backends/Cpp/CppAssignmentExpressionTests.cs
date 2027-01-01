using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// An assignment whose value is used is the assignment expression of C++ (#3505); the value of a variable a closure
/// shares is a copy, which a lambda called in place returns.
/// </summary>
[TestFixture]
public sealed class CppAssignmentExpressionTests {

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static readonly IrLocal _t = L("t", IrType.I32);

  private static readonly IrLocal _u = L("u", IrType.I32);

  private static string Emitted(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Emitted(string members) => Emitted(ImportCSharp("public static class C { " + members + " }"));

  private static string Emitted(params IrStmt[] body) => Emitted(new IrModule("M", [Function("f", IrType.I32, [_n, _t, _u], body)]));

  private static IrBlockValue In(IrExpr value, params IrStmt[] body) => new(new IrBlock(body), value);

  private static IrConditional Chosen(IrExpr value) => new(Bin(IrBinaryOp.Greater, R(_n), I(3)), value, I(2));

  [TestCase("public static bool F(int n) { int t; return (t = n) > 4 && t < 9; }", "((t = n) > 4) && (t < 9)", TestName = "a side of a comparison")]
  [TestCase("public static int F(int n) { int t; return G(t = n) + n; } static int G(int x) { return x ^ (x >> 1) ^ (x >> 2); }", "g(t = n)", TestName = "an argument")]
  [TestCase("public static bool F(int n) { bool t = true; return n > 0 && (t = n < 9) || t; }", "((n > 0) && (t = n < 9)) || t", TestName = "a side of a logical operator")]
  [TestCase("public static int F(bool n) { bool t; if (t = n) return 1; return t ? 2 : 3; }", "if ((t = n)) {", TestName = "a condition")]
  [TestCase("public static int F(bool n) { bool t; if (!(t = n)) return 1; return t ? 2 : 3; }", "if (!(t = n)) {", TestName = "a negated condition")]
  [TestCase("public static int F(string n) { string t; return (t = n + \"a\").Length > 3 ? t.Length : 1; }", "(t = n + \"a\").size()", TestName = "the object of a member")]
  [TestCase("public static int F(int[] n) { int[] t; int m = (t = n).Length; t[0] = m; return m + t[0]; }", "(t = n)->size()", TestName = "a shared array")]
  [TestCase("public static int F(int n) { int t = 3; int r = n > 2 ? (t = n) : 1; return r + t; }", "(n > 2) ? (t = n) : 1", TestName = "a choice")]
  public void AnAssignmentUsedAsAValue_IsAnAssignment(string members, string expected) {
    var source = Emitted(members);
    Assert.That(source, Does.Contain(expected));
    Assert.That(source, Does.Not.Contain("[&]"));
  }

  [Test]
  public void ABlockOfOneAssignmentAndItsVariable_IsTheAssignment() => Assert.Multiple(() => {
    var one = Emitted(new IrReturn(Bin(IrBinaryOp.Xor, Chosen(In(R(_t), new IrAssign(_t, R(_n)))), R(_u))));
    Assert.That(one, Does.Contain("? (t = n) : 2").And.Not.Contain("[&]"));
    Assert.That(Emitted(new IrReturn(Chosen(In(R(_t), new IrAssign(_u, R(_n)))))), Does.Contain("[&]() -> std::int32_t {"), "the value is another variable");
    Assert.That(Emitted(new IrReturn(Chosen(In(R(_t), new IrAssign(_u, R(_n)), new IrAssign(_t, R(_u)))))), Does.Contain("[&]() -> std::int32_t {"), "two statements");
    Assert.That(Emitted(new IrReturn(Chosen(In(I(5), new IrAssign(_u, R(_n)))))), Does.Contain("[&]() -> std::int32_t {"), "the value is no variable");
  });

  [Test]
  public void ABlockInsideAClosure_IsTheAssignment()
    => Assert.That(Emitted(JavaScriptFrontend.Import("m.js", "export function f(n) { n = n | 0; const g = (/** @type {number} */ k) => { let t = 0; const r = k > 2 ? (t = k * 2) + 1 : 1; return r + t; }; return g(n); }").Module!), Does.Contain("((t = static_cast<double>(k) * 2.0) + 1.0)").And.Not.Contain("[&]() -> double"));

  [Test]
  public void AnAssignmentInsideOneOfItsOwnVariable_IsHeldFirst() => Assert.Multiple(() => {
    Assert.That(Emitted(new IrAssign(_t, Bin(IrBinaryOp.Xor, new IrBind(_t, R(_n)), I(1))), new IrReturn(R(_t))), Does.Contain("held_1 = static_cast<std::int32_t>((t = n) ^ 1);\n  t = held_1;"));
    Assert.That(Emitted(new IrReturn(Bin(IrBinaryOp.Xor, new IrBind(_t, Bin(IrBinaryOp.Xor, new IrBind(_t, R(_n)), I(1))), I(2)))), Does.Match(@"\[&\]\(\) \{ auto (\w+) = static_cast<std::int32_t>\(\(t = n\) \^ 1\); t = \1; return t; \}\(\)"));
  });

  [Test]
  public void AVariableAClosureShares_KeepsTheCopy()
    => Assert.That(Emitted("public static int F(int n) { int t = 0; System.Func<int> g = () => t + 1; int r = (t = n) * 2; return r + g(); }"), Does.Contain("[&]() { (*t) = n; return (*t); }()"));

  /// <summary>Every kind of value, beside reads of its variable, in choices, in assignments of its own variable, and thrown out of.</summary>
  private const string Program = """
    using System;
    public class Box { public int[] Other; public int[] Data; public Box(int[] other, int[] data) { this.Other = other; this.Data = data; } }
    public static class C {
      static int Twice(int x) { return x + x; }
      static int Sum(int[] a, Func<int> change) { int s = a[0]; s = s * 10 + change(); return s * 10 + a[0]; }
      public static int Numbers(int n) { int t = 1; int u; int r = t + (t = n * 3); r = r * 10 + (t = r) + t; if ((u = Twice(t = r + 1)) > 9 && (t = u) != 3) r += t; t = (t = n) + 1; r += t; t = n > 2 ? (t = 7) : 5; return r * 10 + t; }
      public static int Loops(int n) { int t = n; int r = 0; while ((t = t - 1) > 0) r += t; do r = r * 2; while ((t = t + 1) < 3); for (int i = 0; (t = i * 2) < n; ++i) r += t; return r; }
      public static int Truths(int n) { bool a; bool b = !(a = n > 2); if (a = !b) n += 10; if ((b = a) || n > 5) n += 100; bool c = a = b; return c && a ? n : -n; }
      public static int Texts(int n) { string t; string u = n > 1 ? "a text that is longer than fifteen" : "b"; int r = (t = u + "c").Length; if ((t = u) == u && (t = "x" + t).Length > 3) r += t.Length * 100; return r + (t = "q").Length + t.Length; }
      public static int Objects(int n) { Box b; int[] d; var made = new Box(new int[] { 3, 4, n }, new int[] { n, 2 }); int[] s; int r = (s = made.Other)[2] + s.Length; if ((b = made).Data.Length == 2) b.Data[1] = 8; d = (d = b.Data).Length > 1 ? d : new int[1]; d[0] = d[0] + 1; return r * 100 + made.Data[0] * 10 + made.Data[1]; }
      public static int Shared(int n) { int[] t = new int[] { 1 }; Func<int> change = () => { t = new int[] { 4 }; return 2; }; int r = Sum(t = new int[] { n }, change); return r * 10 + t[0]; }
      public static int Throws(int n) { int t = 5; int[] a = new int[] { 7 }; try { if ((t = a[n]) > 0) t += 1; } catch (IndexOutOfRangeException) { return t; } return t; }
    }
    """;

  [Test, Category("Slow")]
  public void TheProgram_GivesWhatTheInterpreterGives([Values(0, 1, 2)] int standard) {
    var module = ImportCSharp(Program);
    var calls = new[] { "Numbers", "Loops", "Truths", "Texts", "Objects", "Shared", "Throws" }.SelectMany(name => new[] { 0, 1, 2, 5 }.Select(n => (Name: name, N: n))).ToList();
    var expected = calls.Select(call => $"{call.Name} {Convert.ToString(Eval(module, call.Name, call.N), CultureInfo.InvariantCulture)}");
    var legal = Legalize(module, AllProfiles[standard]);
    var header = CppEmitter.Emit(legal, AllProfiles[standard]).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Path;
    var prints = calls.Select(call => $"  std::cout << \"{call.Name} \" << c::{call.Name.ToLowerInvariant()}({call.N}) << '\\n';\n");
    var output = CompileAndRun(legal, AllProfiles[standard], $"#include \"{header}\"\n#include <iostream>\nint main() {{\n{string.Concat(prints)}}}\n");
    Assert.That(output.Trim().ReplaceLineEndings("\n").Split('\n'), Is.EqualTo(expected));
  }

}
