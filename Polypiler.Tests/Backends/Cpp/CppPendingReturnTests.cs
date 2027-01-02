using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A <c>finally</c> block and a <c>Dispose</c> work on the variable a <c>return</c> has given away, and the caller sees what they write (#4948).</summary>
[TestFixture]
public sealed class CppPendingReturnTests {

  private const string Types = "public class O : IDisposable { public int V; public void Dispose() { this.V += 50; } } static int T; static void Zero(int[] a) { a[0] = 0; }";

  private static string Written(string members) {
    var profile = CppProfile.Cpp20;
    var module = ImportCSharp($"using System; using System.Collections.Generic; public static class C {{ {Types} {members} }}");
    return CppEmitter.Emit(Legalize(module, profile), profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
  }

  private static string Returned(string type, string made, string block) => Written($"static {type} A(int n) {{ var x = {made}; var y = new int[2]; try {{ return x; }} finally {{ {block} }} }} public static void F(int n) {{ A(n); }}");

  /// <summary>Equivalence classes: what a block does with the variable.</summary>
  [TestCase("int[]", "new int[] { n }", "x[0]++;", TestName = "an element is written")]
  [TestCase("int[]", "new int[n]", "T = x.Length;", TestName = "the length is read")]
  [TestCase("int[]", "new int[] { n }", "x = new int[] { 7 };", TestName = "another array is assigned")]
  [TestCase("int[]", "new int[] { n }", "Zero(x);", TestName = "a function writes it")]
  [TestCase("List<int>", "new List<int>()", "x.Add(n);", TestName = "a list grows")]
  [TestCase("string", "\"a\" + n", "T = x.Length;", TestName = "a text is read")]
  [TestCase("O", "new O()", "x.V = 3;", TestName = "a field is written")]
  [TestCase("int[]", "new int[] { n }", "try { T = 1; } finally { x[0] = 2; }", TestName = "a block inside the block")]
  public void AVariableTheBlockNames_IsLeftAlone(string type, string made, string block) => Assert.That(Returned(type, made, block), Does.Contain("return std::as_const(x);").And.Contain("#include <utility>"));

  /// <summary>Equivalence classes: nothing of the block needs the variable.</summary>
  [TestCase("int[]", "new int[] { n }", "T = n;", TestName = "a static field")]
  [TestCase("int[]", "new int[] { n }", "y[0] = n;", TestName = "another array")]
  [TestCase("string", "\"a\" + n", "T = y.Length;", TestName = "the length of another one")]
  public void AVariableTheBlockDoesNotName_IsReturnedAsItWas(string type, string made, string block) => Assert.That(Returned(type, made, block), Does.Contain("return x;").And.Not.Contain("std::as_const"));

  /// <summary>Boundaries: a return with no block pending, a number, a closure of its own, and the return of an object from its method.</summary>
  [TestCase("static int[] A(int n) { var x = new int[] { n }; try { x[0]++; } finally { x[0]++; } return x; } public static int F(int n) => A(n)[0];", TestName = "behind the try")]
  [TestCase("public static int F(int n) { int x = n; try { return x; } finally { x = 4; T = x; } }", TestName = "a number")]
  [TestCase("public static int F(int n) { var x = new int[] { n }; try { Func<int, int[]> g = k => { var z = new int[] { k }; return z; }; return g(3)[0]; } finally { x[0]++; } }", TestName = "a closure inside the try")]
  [TestCase("public class S { public int V; public S Self() { try { return this; } finally { this.V++; } } } public static int F(int n) => new S().Self().V;", TestName = "the object of the method")]
  public void AnyOtherReturn_HasNoCopy(string members) => Assert.That(Written(members), Does.Not.Contain("std::as_const"));

  /// <summary>Boundaries: every block around a return counts, those of a handler and of a using too; a container is shared only where something writes it.</summary>
  [TestCase("static int[] A(int n) { var x = new int[] { n }; try { try { return x; } finally { T = 1; } } finally { x[0]++; } } public static int F(int n) => A(n)[0];", "std::make_shared", TestName = "the outer block")]
  [TestCase("static int[] A(int n) { var x = new int[] { n }; try { Zero(x); return new int[1]; } catch (Exception) { return x; } finally { x[0]++; } } public static int F(int n) => A(n)[0];", "std::make_shared", TestName = "a handler")]
  [TestCase("static O A(int n) { using (var x = new O()) { return x; } } public static int F(int n) => A(n).V;", "x->dispose()", TestName = "a using")]
  [TestCase("public static int F(int n) { Func<int, int[]> g = k => { var x = new int[] { k }; try { return x; } finally { x[0]++; } }; return g(n)[0]; }", "std::make_shared", TestName = "a closure with a try")]
  [TestCase("public static int F(int n) { Func<int, int> g = k => { Func<int, int[]> h = j => { var x = new int[] { j }; try { return x; } finally { x[0]++; } }; return h(k)[0]; }; return g(n); }", "std::make_shared", TestName = "a closure in a closure")]
  public void EveryPendingBlock_Counts(string members, string expected) => Assert.That(Written(members), Does.Contain("return std::as_const(x);").And.Contain(expected));

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Pend {
      public class O : IDisposable { public int V; public int[] D = new int[2]; public O In; public void Dispose() { this.V += 50; if (this.In != null) this.In.V++; } public int[] Row() { try { return this.D; } finally { this.D[0] = 6; } } }
      public class Log { List<int> log = new List<int>(); public List<int> Take(int n) { var x = this.log; this.log = new List<int>(); try { x.Add(n); return x; } finally { this.log.Add(x.Count); x.Add(4); } } public int First() => this.log[0]; }
      static int t;
      static List<int> ReadList(int n) { var x = new List<int> { n, 2 }; if (n == 3) return new List<int>(); try { x.Add(5); return x; } finally { t += x.Count; } }
      public static int Lists(int n) { t = 0; var r = ReadList(n); return t * 100 + r.Count; }
      static byte[] ReadArray(int n) { var x = new byte[n + 2]; if (n == 3) return new byte[1]; try { x[0] = 7; return x; } finally { t += x.Length + x[0]; } }
      public static int Arrays(int n) { t = 0; var r = ReadArray(n); return t * 100 + r.Length; }
      static string ReadText(int n) { string x = "a text longer than the room a std::string has in itself " + n; if (n == 3) return "z"; try { return x; } finally { t += x.Length; } }
      public static int Texts(int n) { t = 0; var r = ReadText(n); return t * 100 + r.Length; }
      static O Change(int n) { var x = new O { V = n }; if (n == 3) return new O(); try { return x; } finally { x.V += 5; x.D[1] = 8; } }
      public static int Objects(int n) { var r = Change(n); return r.V * 10 + r.D[1]; }
      static O Scope(int n) { using (var x = new O { V = n }) { if (n == 3) return new O(); return x; } }
      public static int Usings(int n) => Scope(n).V;
      static O Scopes(int n) { using var a = new O { V = n }; using var b = new O { V = 2, In = a }; if (n > 2) return a; return b; }
      public static int TwoUsings(int n) { var r = Scopes(n); return r.V * 10 + (r.In == null ? 0 : r.In.V); }
      static byte[] Clear(int n) { var x = new byte[4]; if (n == 2) return new byte[3]; try { x[1] = 5; return x; } finally { Array.Clear(x); } }
      public static int Cleared(int n) { var r = Clear(n); return r.Length * 100 + r[1]; }
      static int[] Replace(int n) { var x = new int[] { n, 1 }; try { return x; } finally { x = new int[] { 50, 60, 70 }; x[0]++; } }
      public static int Replaced(int n) { var r = Replace(n); return r.Length * 100 + r[0]; }
      static void Write(int[] a) { a[0] = 77; }
      static int[] Call(int n) { var x = new int[] { n, 1 }; try { return x; } finally { Write(x); } }
      public static int Called(int n) { var r = Call(n); return r.Length * 100 + r[0]; }
      static int[] Hand(int[] x) { try { return x; } finally { x[0]++; } }
      public static int Parameters(int n) { var q = new int[] { n, 3 }; var r = Hand(q); r[1] = 9; return r[0] * 100 + q[0] * 10 + q[1]; }
      static List<int> Loop(int n) { var x = new List<int>(); for (int i = 0; ; i++) { try { x.Add(i); if (i == n) return x; } finally { x.Add(100); } } }
      public static int Loops(int n) { var r = Loop(n); return r.Count * 1000 + r[r.Count - 1]; }
      static List<int> Nest(int n) { var x = new List<int> { n }; try { try { return x; } finally { x.Add(1); } } finally { x.Add(x.Count); } }
      public static int Nested(int n) { var r = Nest(n); return r.Count * 1000 + r[r.Count - 1]; }
      static List<int> Catch(int n) { var x = new List<int> { n }; try { if (n == 1) throw new Exception("a"); return x; } catch (Exception) { x.Add(3); return x; } finally { x.Add(8); } }
      public static int Handlers(int n) { var r = Catch(n); return r.Count * 1000 + r[r.Count - 1]; }
      static int[] Choose(int n) { var x = new int[] { n, 1 }; var y = new int[] { 4 }; try { return n > 1 ? x : y; } finally { x[0] += 5; y[0] += 6; } }
      public static int Choices(int n) { var r = Choose(n); return r.Length * 100 + r[0]; }
      static Dictionary<int, int> Map(int n) { var x = new Dictionary<int, int>(); try { x[1] = n; return x; } finally { x[2] = 5; } }
      public static int Maps(int n) { var r = Map(n); return r.Count * 100 + r[1]; }
      static int[][] Grid(int n) { var x = new int[][] { new int[] { n, 1 }, new int[] { 3 } }; try { return x; } finally { x[0][0] += 20; x[1] = new int[] { 8, 9 }; } }
      public static int Rows(int n) { var r = Grid(n); return r[0][0] * 10 + r[1].Length; }
      static int[] Row(int n) { var x = new int[][] { new int[] { n, 1 }, new int[] { 3 } }; try { return x[0]; } finally { x[0][0] += 20; } }
      public static int OneRow(int n) { var r = Row(n); return r[0] * 10 + r.Length; }
      static List<int> Copy(int n) { var x = new List<int> { n, 2 }; try { return new List<int>(x); } finally { x[0] = 50; x.Clear(); } }
      public static int Copies(int n) { var r = Copy(n); return r[0] * 10 + r.Count; }
      public static int Closures(int n) { Func<int, int[]> g = k => { var x = new int[] { k, 4 }; try { return x; } finally { x[0] += 9; } }; var r = g(n); return r[0] * 10 + r[1]; }
      public static int Methods(int n) { var s = new Log(); var r = s.Take(n); return r.Count * 100 + s.First() * 10 + r[1]; }
      public static int Fields(int n) { var o = new O(); var r = o.Row(); r[1] = n; return r[0] * 100 + o.D[1]; }
      static int[] Trap(int n) { var x = new int[] { n, 2, 3 }; try { return x; } finally { x[n] = 9; } }
      public static int Traps(int n) { try { return Trap(n)[1]; } catch (IndexOutOfRangeException) { return -4; } }
      static string Missing(string a, int n) { string x = n > 1 ? a : null; try { return x; } finally { x = "q"; } }
      public static int Nulls(int n) { var r = Missing("a text longer than the room a std::string has in itself " + n, n); return r == null ? -1 : r.Length; }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 4.</summary>
  private const string Values = """
    Lists: 303 303 303 0 303
    Arrays: 902 1003 1104 1 1306
    Texts: 5757 5757 5757 1 5757
    Objects: 58 68 78 0 98
    Usings: 50 51 52 0 54
    TwoUsings: 571 572 573 540 550
    Cleared: 400 400 300 400 400
    Replaced: 200 201 202 203 204
    Called: 277 277 277 277 277
    Parameters: 119 229 339 449 559
    Loops: 2100 4100 6100 8100 10100
    Nested: 3002 3002 3002 3002 3002
    Handlers: 2008 3008 2008 2008 2008
    Choices: 110 110 207 208 209
    Maps: 200 201 202 203 204
    Rows: 202 212 222 232 242
    OneRow: 202 212 222 232 242
    Copies: 2 12 22 32 42
    Closures: 94 104 114 124 134
    Methods: 214 214 214 214 214
    Fields: 600 601 602 603 604
    Traps: 2 9 2 -4 -4
    Nulls: -1 -1 57 57 57
    """;

  /// <summary>What a block and a Dispose find in the variable, and what the caller finds in the result, by the interpreter and by C++ under the sanitizers.</summary>
  [Test, Category("Slow")]
  public void WhatABlockDoesWithTheResult_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "pend", Values, [.. Enumerable.Range(0, 5)], standard);

  /// <summary>The same for a JavaScript module, by node.</summary>
  [Test, Category("Slow")]
  public void AFinallyOfJavaScript_GivesTheValuesOfNode() {
    var module = JavaScriptFrontend.Import("pend.mjs", """
      let t = 0;
      function change(n) { const x = [n, 2]; try { return x; } finally { x[0] += 5; x.push(3); } }
      export function changed(n) { const r = change(n); return r.length * 100 + r[0]; }
      function read(n) { let x = "a text longer than the room a std::string has in itself"; if (n === 3) { return "z"; } try { x = x + "b"; return x; } finally { t += x.length; } }
      export function texts(n) { t = 0; const r = read(n); return t * 100 + r.length; }
      function fill(n) { const x = new Uint8Array(4); try { x[1] = n; return x; } finally { x.fill(9); } }
      export function filled(n) { const r = fill(n); return r[1]; }
      """).Module!;
    var output = CompileAndRun(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20, """
      #include "pend.hpp"
      #include <iostream>

      int main() {
        for (int n = 0; n < 5; ++n)
          std::cout << pend::changed(n) << ' ' << pend::texts(n) << ' ' << +pend::filled(n) << '\n';
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd(), Is.EqualTo("""
      305 5656 9
      306 5656 9
      307 5656 9
      308 1 9
      309 5656 9
      """.ReplaceLineEndings("\n")));
  }

}
