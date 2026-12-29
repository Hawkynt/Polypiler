using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>An exception of a finally block takes the place of the one that is on its way (#4171).</summary>
[TestFixture]
public sealed class CppThrowingFinallyTests {

  private const string Types = "public struct P { public int X; } public class Q { public int V; public void Set(int v) { this.V = v; } public virtual void Turn() { this.V = -this.V; } public int At(int[] a) => a[this.V]; } public class R : IDisposable { public int V; public void Dispose() { this.V += 1; } } "
    + "static int G; static void Calm(int n) { G = n; if (n > 0) Calm(n - 1); } static void Loud(int n) { if (n > 3) throw new ArgumentException(\"l\"); } static void Far(int n) { if (n > 0) Far(n - 1); Loud(n); }";

  private static string Written(string members) {
    var profile = CppProfile.Cpp20;
    var module = ImportCSharp($"using System; using System.Collections.Generic; public static class C {{ {Types} {members} }}");
    return CppEmitter.Emit(Legalize(module, profile), profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  private static string Block(string block) => Written($"public static int F(int n, int[] a, Q q, List<int> l, Func<int, int> f) {{ int s = 0; var p = new P(); var o = new Q(); try {{ Loud(n); }} finally {{ {block} }} return s + p.X + o.V; }}");

  /// <summary>Equivalence classes: what cannot throw keeps the guard alone.</summary>
  [TestCase("s = n * 3 + (n >> 2);", TestName = "arithmetic")]
  [TestCase("s = n / 7;", TestName = "a division by a constant")]
  [TestCase("s++;", TestName = "a step")]
  [TestCase("p.X = n;", TestName = "a field of a struct")]
  [TestCase("o.V = n; s = o.V;", TestName = "a field of an object that is there")]
  [TestCase("G = n;", TestName = "a static field")]
  [TestCase("Calm(n);", TestName = "a function that calls itself")]
  [TestCase("o.Set(n);", TestName = "a method")]
  [TestCase("o.Turn();", TestName = "a virtual method")]
  [TestCase("Console.WriteLine(\"s\");", TestName = "a line of text")]
  [TestCase("l = new List<int>();", TestName = "a new list")]
  [TestCase("a = new int[4];", TestName = "a new array")]
  [TestCase("for (int i = 0; i < n; i++) { if (i == 3) continue; s += i; } switch (n) { case 1: s = 2; break; default: s = 3; break; }", TestName = "loops and choices")]
  public void ABlockThatCannotThrow_KeepsTheGuard(string block) => Assert.That(Block(block), Does.Contain("auto ply_guard1 = ply_finally([&]() {").And.Not.Contain("catch (...)").And.Not.Contain("PlyThrowingGuard"));

  /// <summary>Equivalence classes: what may throw runs in a handler.</summary>
  [TestCase("if (n > 1) throw new FormatException();", TestName = "a throw")]
  [TestCase("a[n] = 1;", TestName = "an element that is written")]
  [TestCase("s = a[n];", TestName = "an element that is read")]
  [TestCase("s = 10 / n;", TestName = "a division")]
  [TestCase("s = checked(n + 1);", TestName = "a checked sum")]
  [TestCase("checked { s++; }", TestName = "a checked step")]
  [TestCase("Loud(n);", TestName = "a function that throws")]
  [TestCase("Far(n);", TestName = "a function that calls one that throws")]
  [TestCase("q.V = n;", TestName = "a field of an object that may be missing")]
  [TestCase("s = q.V;", TestName = "a field that is read of an object that may be missing")]
  [TestCase("q.Set(n);", TestName = "a method of an object that may be missing")]
  [TestCase("s = o.At(a);", TestName = "a method that reads an element")]
  [TestCase("l.RemoveAt(n);", TestName = "a list")]
  [TestCase("a = new int[n];", TestName = "a new array whose length may be negative")]
  [TestCase("s = f(n);", TestName = "a function value")]
  public void ABlockThatMayThrow_RunsInAHandler(string block) {
    var code = Block(block);
    Assert.That(code, Does.Contain("auto ply_guard1 = ply_finally_throwing([&]() {").And.Contain("    try {\n      loud(n);\n    } catch (...) {\n      ply_guard1.run();\n      throw;\n    }\n"));
    Assert.That(code, Does.Not.Contain("struct PlyScopeGuard"));
  }

  /// <summary>The Dispose of a using throws or does not.</summary>
  [TestCase("", "ply_finally(", false)]
  [TestCase("public class T : IDisposable { public void Dispose() { throw new FormatException(); } }", "ply_finally_throwing(", true)]
  public void AUsing_RunsInAHandlerWhereDisposeMayThrow(string type, string guard, bool isThrowing) {
    var code = Written($"{type} public static int F(int n) {{ using (var r = new {(isThrowing ? "T" : "R")}()) {{ Loud(n); }} return n; }}");
    Assert.That(code, Does.Contain($"auto ply_dispose1 = {guard}[&]() {{ if (r != nullptr) r->dispose(); }});"));
    Assert.That(code.Contains("ply_dispose1.run();", StringComparison.Ordinal), Is.EqualTo(isThrowing));
  }

  private const string Program = """
    using System;
    public static class Fin {
      public class Res : IDisposable { public int Mode; public int[] Log; public Res(int m, int[] l) { this.Mode = m; this.Log = l; } public virtual void Dispose() { this.Log[0] = this.Log[0] * 10 + 1; if (this.Mode % 2 == 1) throw new InvalidOperationException("dispose"); } }
      public class Loud : Res { public Loud(int m, int[] l) : base(m, l) { } public override void Dispose() { this.Log[0] = this.Log[0] * 10 + 2; if (this.Mode > 1) throw new FormatException("loud"); } }
      public class Calm : IDisposable { public int Closed; public void Dispose() { this.Closed += 1; } }
      static int Kind(Exception e) => e is ArgumentException ? 1 : e is InvalidOperationException ? 2 : e is FormatException ? 3 : e is DivideByZeroException ? 4 : e is IndexOutOfRangeException ? 5 : 6;
      static void Body(int n) { if ((n & 1) != 0) throw new ArgumentException("body"); }
      static void Last(int n) { if ((n & 2) != 0) throw new InvalidOperationException("last"); }
      static int Deep(int n) { try { if (n > 0) throw new ArgumentException("a"); return 1; } finally { if (n > 1) throw new InvalidOperationException("b"); } }
      public static int F(int n) { try { return Deep(n); } catch (InvalidOperationException) { return 2; } catch (Exception) { return 3; } }
      public static int Order(int n) { int s = 1; try { try { Body(n); s = s * 10 + 2; } finally { s = s * 10 + 3; Last(n); s = s * 10 + 4; } s = s * 10 + 5; } catch (Exception e) { s = s * 10 + Kind(e); } return s; }
      static int Given(int n, int[] log) { int s = n; try { Body(n); return s; } finally { s += 100; log[0] = s; Last(n); } }
      public static int Value(int n) { var log = new int[1]; int r; try { r = Given(n, log); } catch (Exception e) { r = -Kind(e); } return r * 1000 + log[0]; }
      public static int Loop(int n) { int s = 0; for (int i = 0; i < 6; i++) { try { try { if (i == 1) continue; if (i == 4 && n < 8) break; if (i == n) throw new FormatException("x"); s += 1; } finally { s += 10; if (i == n - 2) throw new InvalidOperationException("y"); } s += 100; } catch (Exception e) { s += 1000 * Kind(e); } } return s; }
      public static int Nested(int n) { int s = 0; try { try { try { Body(n); } finally { s = s * 10 + 1; Last(n); } } finally { s = s * 10 + 2; if ((n & 4) != 0) throw new FormatException("mid"); } } catch (Exception e) { s = s * 10 + Kind(e); } return s; }
      public static int Clause(int n) { int s = 0; try { try { Body(n); s = 7; } catch (ArgumentException) { s = 1; if (n > 4) throw new FormatException("c"); } finally { s = s * 10 + 2; Last(n); } } catch (Exception e) { s = s * 10 + Kind(e); } return s; }
      public static int Again(int n) { int s = 0; try { try { Body(n); } catch (ArgumentException) { try { throw; } finally { s = s * 10 + 1; Last(n); } } } catch (Exception e) { s = s * 10 + Kind(e); } return s; }
      public static int Inside(int n) { int s = 0; try { try { Body(n); } finally { try { Last(n); s = 1; } catch (InvalidOperationException) { s = 2; } } } catch (Exception e) { s = s * 10 + Kind(e); } return s; }
      public static int Trap(int n) { int s = 0; int[] a = new int[2]; try { try { Body(n); } finally { s = 1; a[n / 2] = 10 / (n - 2); } } catch (Exception e) { s = s * 10 + Kind(e); } return s * 100 + a[0] + a[1]; }
      public static int Scope(int n) { var log = new int[1]; try { using (var r = new Res(n >> 1, log)) { Body(n); log[0] = 5; } } catch (Exception e) { return log[0] * 10 + Kind(e); } return log[0]; }
      static int Held(int n, int[] log) { using var a = new Res(n >> 1, log); using Res b = new Loud(n >> 1, log); Body(n); return 40 + log[0]; }
      public static int Usings(int n) { var log = new int[1]; int r; try { r = Held(n, log); } catch (Exception e) { r = Kind(e); } return log[0] * 100 + r; }
      public static int Empty(int n) { int s = 0; try { using (Res r = n > 3 ? null : new Res(n, new int[1])) { Body(n); s = 1; } } catch (Exception e) { s = 10 + Kind(e); } return s; }
      static string Text(int n) { string t = "abcdefghijklmnopqrstuvwxyz"; try { Body(n); return t + n; } finally { Last(n); } }
      public static int Texts(int n) { try { return Text(n).Length; } catch (Exception e) { return Kind(e); } }
      public static int Quiet(int n) { int s = 0; var c = new Calm(); try { using (c) { try { Body(n); s = 1; } finally { s += 20; } } } catch (ArgumentException) { s += 300; } return s * 10 + c.Closed; }
      static int Down(int n) { if (n <= 0) return 0; try { if (n % 3 == 0) throw new ArgumentException("d"); return Down(n - 1) + 1; } finally { if (n % 4 == 0) throw new FormatException("e"); } }
      public static int Deeper(int n) { try { return Down(n); } catch (Exception e) { return 100 * Kind(e); } }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 15.</summary>
  private const string Values = """
    F: 1 3 2 2 2 2 2 2 2 2 2 2 2 2 2 2
    Order: 12345 1341 1232 132 12345 1341 1232 132 12345 1341 1232 132 12345 1341 1232 132
    Value: 100 -899 -1898 -1897 4104 -895 -1894 -1893 8108 -891 -1890 -1889 12112 -887 -1886 -1885
    Loop: 3252 353 5152 5252 2253 2253 2464 353 565 565 565 565 565 565 565 565
    Nested: 12 121 122 122 123 123 123 123 12 121 122 122 123 123 123 123
    Clause: 72 12 722 122 72 123 722 122 72 123 722 122 72 123 722 122
    Again: 0 11 0 12 0 11 0 12 0 11 0 12 0 11 0 12
    Inside: 1 11 2 21 1 11 2 21 1 11 2 21 1 11 2 21
    Trap: 95 1090 1400 1110 1500 1500 1500 1500 1500 1500 1500 1500 1500 1500 1500 1500
    Scope: 51 11 512 12 51 11 512 12 51 11 512 12 51 11 512 12
    Usings: 2140 2101 2102 2102 2103 2103 2102 2102 2103 2103 2102 2102 2103 2103 2102 2102
    Empty: 1 12 1 12 1 11 1 11 1 11 1 11 1 11 1 11
    Texts: 27 1 2 2 27 1 2 2 27 1 2 2 28 1 2 2
    Quiet: 211 3201 211 3201 211 3201 211 3201 211 3201 211 3201 211 3201 211 3201
    Deeper: 0 1 2 100 300 300 100 100 300 100 100 100 300 300 300 100
    """;

  /// <summary>Body, clause and block that throw, alone and together, and every way out of a try, by the interpreter and by C++.</summary>
  [Test, Category("Slow")]
  public void EveryWayOutOfATry_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "fin", Values, [.. Enumerable.Range(0, 16)], standard);

}
