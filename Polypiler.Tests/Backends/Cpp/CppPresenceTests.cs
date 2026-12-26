using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Where C++ tests a reference for <c>null</c> (#3471): at the first use, and again only where something may have
/// given its place another value. A case is the body of a method and how often its text names <c>ply_nonnull</c> or
/// <c>ply_deref</c>.
/// </summary>
[TestFixture]
public sealed class CppPresenceTests {

  private const string Cell = """
    public class Cell {
      public int V;
      public Cell Next;
      public int[] Data;
      public List<int> Items;
      public Cell(int v) { V = v; }
      public void Cut() { Next = null; }
      public int Own() { Next = new Cell(1); int a = Next.V; Cut(); return a + Next.V; }
      public int Look() => V;
    }
    """;

  /// <summary>The text of <c>F</c> in the C++ of a class with it.</summary>
  private static string Written(string body, TargetPassOptions? passes = null) {
    var module = ImportCSharp($$"""
      using System; using System.Collections.Generic;
      {{Cell}}
      public class Lock : IDisposable { public void Dispose() { } }
      public static class Snippet {
        static Cell shared = new Cell(1);
        static int count = 0;
        static bool IsSet(Cell c) => c.Next == null || c.Data == null;
        static int Pure(int x) => x * 2 + count;
        static IEnumerable<int> Up(int n) { for (int i = 0; i < n; ++i) yield return i; }
        static void Swap() { shared = null; }
        static void Clear(Cell c) { c.Next = null; c.Data = null; }
        public static bool Use(Cell c) { Swap(); Clear(c); count = 1; return IsSet(c) || shared == null; }
        public static int F(Cell c, Cell d, int n) { {{body}} }
      }
      """);
    return Regex.Match(Source(module, passes), @"^std::int32_t f\(.*?^\}$", RegexOptions.Multiline | RegexOptions.Singleline).Value;
  }

  private static string Source(IrModule module, TargetPassOptions? passes = null)
    => CppEmitter.Emit(CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static int Tests(string text) => Regex.Count(text, "ply_nonnull\\(|ply_deref\\(");

  // Test design 1 and 2: the second use, by kind of place.
  [TestCase("c.V = 1; c.V = 2; return c.V;", 1)]
  [TestCase("var e = new Cell(1); e.V = 2; return e.Look();", 0)]
  [TestCase("var e = c; e.V = 2; return e.V;", 1)]
  [TestCase("c.V = 1; var e = c; return e.V;", 1)]
  [TestCase("c.V = 1; d = c; return d.V;", 1)]
  [TestCase("c.Next.V = 1; return c.Next.V;", 2)]
  [TestCase("c.Next = new Cell(2); return c.Next.V;", 1)]
  [TestCase("shared.V = 1; return shared.V;", 1)]
  [TestCase("shared = new Cell(3); return shared.V;", 0)]
  [TestCase("c.Data[0] = 1; return c.Data[0] + c.Data.Length;", 2)]
  [TestCase("int a = c.Data.Length; return c.Data[a - 1];", 2)]
  [TestCase("c.Data = new int[2]; c.Data[1] = 4; return c.Data[1];", 1)]
  // Test design 3: what a condition shows, and where.
  [TestCase("if (c == null) return 0; return c.V;", 0)]
  [TestCase("if (null == c) return 0; return c.V;", 0)]
  [TestCase("if (c != null) return c.V; return 0;", 0)]
  [TestCase("if (c != null) n = 1; return c.V;", 1)]
  [TestCase("if (c == null) return c.V; return 0;", 1)]
  [TestCase("if (!(c == null)) return c.V; return 0;", 0)]
  [TestCase("if (c != null && c.V > 1) return c.V; return 0;", 0)]
  [TestCase("if (c == null || c.V > 1) return 0; return c.V;", 0)]
  [TestCase("if (c == null || d == null) return 0; return c.V * d.V;", 0)]
  [TestCase("if (c == null && d == null) return 0; return c.V;", 1)]
  [TestCase("return c == null ? 0 : c.V;", 0)]
  [TestCase("bool b = c != null && c.V > 0; return b ? c.V : 0;", 1)]
  [TestCase("int a = n > 0 ? c.V : c.V + 1; return a + c.V;", 2)]
  [TestCase("var e = n > 0 ? new Cell(1) : new Cell(2); return e.V;", 0)]
  [TestCase("var e = n > 0 ? new Cell(1) : null; return e.V;", 1)]
  // Test design 4: operands C++ takes in any order.
  [TestCase("return c.V + c.V;", 2)]
  [TestCase("int a = c.V + c.V; return a + c.V;", 2)]
  [TestCase("c.V = c.V + 1; return c.V;", 1)]
  [TestCase("c.V = 1; return c.V + c.V;", 1)]
  // Test design 5: loops.
  [TestCase("while (c.V > 0) c.V = c.V - 1; return c.V;", 1)]
  [TestCase("for (int i = 0; i < n; ++i) c.V = i; return c.V;", 2)]
  [TestCase("while (true) { c.V = 1; if (c.V > n) break; } return c.V;", 2)]
  [TestCase("for (int i = 0; i < c.V; ++i) { if (i == 3) continue; d.V = i; } return c.V;", 2)]
  [TestCase("do { c.V = c.V - 1; } while (c.V > 0); return n;", 2)]
  [TestCase("c.V = 1; do { c.V = c.V - 1; } while (c.V > 0); return c.V;", 1)]
  [TestCase("c.V = n; while (n > 0) { n = n - c.V; c = c.Next; } return n;", 2)]
  [TestCase("var l = new List<Cell>(); l.Add(c); c.V = 1; foreach (var e in l) n = n + c.V + e.V; return n;", 2)]
  // Test design 6: what takes the knowledge away.
  [TestCase("c.V = 1; c = d; return c.V;", 2)]
  [TestCase("c.V = 1; c = null; return c.V;", 2)]
  [TestCase("c.Next = new Cell(2); d.Next = null; return c.Next.V;", 3)]
  [TestCase("c.Next = new Cell(2); n = Pure(n); return c.Next.V;", 1)]
  [TestCase("c.Next = new Cell(2); Clear(d); return c.Next.V;", 2)]
  [TestCase("c.Next = new Cell(2); c.Cut(); return c.Next.V;", 2)]
  [TestCase("shared = new Cell(2); n = Pure(n); return shared.V;", 0)]
  [TestCase("shared = new Cell(2); Swap(); return shared.V;", 1)]
  [TestCase("shared = new Cell(2); shared = c; return shared.V;", 1)]
  [TestCase("c.V = 1; Action a = () => { c = null; }; a(); return c.V;", 2)]
  [TestCase("c.V = 1; Func<int> a = () => n + 1; return a() + c.V;", 1)]
  [TestCase("try { c.V = 1; } catch (Exception) { return c.V; } return c.V;", 3)]
  [TestCase("c.V = 1; try { c = c.Next; } catch (Exception) { return c.V; } return c.V;", 4)]
  [TestCase("c.V = 1; switch (n) { case 1: c = d; break; default: n = c.V; break; } return c.V;", 3)]
  [TestCase("c.V = 1; switch (n) { case 1: n = c.V; break; default: n = 2; break; } return c.V;", 1)]
  [TestCase("if (n > 0) { var e = new Cell(1); n = e.V; } { var e = c; n = n + e.V; } return n;", 1)]
  [TestCase("c.Next = new Cell(2); foreach (var x in Up(3)) n = n + x; return c.Next.V;", 2)]
  [TestCase("c.Next = new Cell(2); using (var r = new Lock()) { n = c.V; } return c.Next.V;", 2)]
  [TestCase("try { n = c.V; } catch (InvalidOperationException e) { n = e.Message.Length; } return c.V;", 2)]
  // An assignment that is a value, and what runs inside an expression.
  [TestCase("Cell e; if ((e = c) == null) return 0; return e.V;", 0)]
  [TestCase("Cell e; while ((e = c.Next) != null) c = e; return c.V;", 1)]
  [TestCase("if (n > 0 && (d = c.Next) != null) return d.V; return 0;", 1)]
  [TestCase("return n > 0 && c.Own() * 10 + c.Next.V > 3 ? 1 : 0;", 2)]
  [TestCase("c.V = 1; return n > 0 && c.Own() * 10 + c.Next.V > 3 ? 1 : 0;", 2)]
  [TestCase("if (c == d) return c.V; return 0;", 1)]
  [TestCase("while (false) c.V = 1; return c.V;", 1)]
  [TestCase("if (n < 0 || true) c.V = 1; return c.V;", 1)]
  [TestCase("if (false) return 1; c.V = 1; return c.V;", 1)]
  [TestCase("if (null != c) return c.V; return 0;", 0)]
  public void AReference_IsTestedOnce(string body, int tests) {
    var text = Written(body);
    Assert.That(Tests(text), Is.EqualTo(tests), text);
  }

  /// <summary>A loop that never runs shows nothing; it is written only where the decided conditions stay (#3451).</summary>
  [Test]
  public void ALoopThatNeverRuns_ShowsNothing() {
    var text = Written("while (false) c.V = 1; return c.V;", new TargetPassOptions { Disabled = new HashSet<string> { CppEmitter.DecidedConditions.Id } });
    Assert.That(text, Does.Contain("while (false)"));
    Assert.That(Tests(text), Is.EqualTo(2), text);
  }

  /// <summary>
  /// Test design 8: a loop written as one call reads its containers in front of the first pass, where what a pass
  /// shows is not known; what was known in front of the loop is.
  /// </summary>
  [TestCase("for (int i = n; i < 2; ++i) { var items = c.Items; items.Add(c.Data[i]); } return n;", "(ply_deref(ply_nonnull(c)->items), ply_deref(ply_nonnull(c)->data), n, 2);")]
  [TestCase("c.V = 1; for (int i = n; i < 2; ++i) { var items = c.Items; items.Add(c.Data[i]); } return n;", "(ply_deref(c->items), ply_deref(c->data), n, 2);")]
  [TestCase("for (int i = 0; i < c.Data.Length; ++i) { var items = c.Items; items.Add(c.Data[i]); } return n;", "(ply_deref(ply_nonnull(c)->items), ply_deref(ply_nonnull(c)->data));")]
  public void ALoopWrittenAsOneCall_KnowsWhatIsKnownInFrontOfIt(string body, string call)
    => Assert.That(Written(body), Does.Contain(call));

  /// <summary>A string that may be <c>null</c> is a <c>std::optional</c>, whose value is read without a test where the source has one.</summary>
  [TestCase("if (s === null) return 0; return s.length;", 0)]
  [TestCase("if (s === null) n = n + 1; n = n + s.length; return n + s.length;", 1)]
  [TestCase("if (s === null) s = 'abc'; return s.length;", 0)]
  public void AString_IsTestedOnce(string body, int tests) {
    var source = Source(JavaScriptFrontend.Import("s.mjs", $$"""
      /** @param {string|null} s @param {int32} n @returns {int32} */
      export function f(s, n) { {{body}} }
      """).Module!);
    var text = source[source.LastIndexOf(" f(", StringComparison.Ordinal)..];
    Assert.That(Tests(text), Is.EqualTo(tests), text);
    Assert.That(text, Does.Contain("s->size()"));
  }

  /// <summary>A field of the object itself, until a method of it writes it.</summary>
  [Test]
  public void AFieldOfTheObject_IsTestedAgainBehindACallThatWritesIt() {
    var source = Source(ImportCSharp("using System.Collections.Generic; " + Cell + " public static class Snippet { public static int F(Cell c) => c.Own(); }"));
    Assert.That(source, Does.Contain(" = this->next->v;\n").And.Contain("ply_nonnull(this->next)->v"));
  }

}
