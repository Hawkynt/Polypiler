using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Loops whose body may change the collection they go through: a checked one ends with the exception of .NET (#4932), a live
/// one goes on to what was added (#4936), and neither reads behind the storage of a <c>std::vector</c>.
/// </summary>
[TestFixture]
public sealed class CppChangedWalkTests {

  /// <summary>Test design of #4932, 1 to 3: every loop over <c>l</c>, <c>m</c> or <c>h</c> is a checked walk.</summary>
  private const string Checked = """
    using System;
    using System.Collections.Generic;
    public sealed class Bag {
      private readonly List<int> _items = new List<int>();
      public List<int> Items => this._items;
      public void Fill(int n) { for (var i = 0; i < n; ++i) this._items.Add(i + 1); }
      private void Grow(int x) { if (x == 2) this._items.Add(x); }
      public int Walk() { var s = 0; try { foreach (var x in this._items) { s = s * 10 + x; this.Grow(x); } } catch (InvalidOperationException) { s = -s; } return s; }
    }
    public sealed class Shelf {
      private sealed class Box { public readonly List<int> Items = new List<int>(); }
      private readonly Box _box = new Box();
      private readonly List<List<int>> _rows = new List<List<int>>();
      public int Nested(int n) { var s = 0; this._box.Items.Add(n); try { foreach (var x in this._box.Items) { s = s * 10 + x; if (x > 1) this._box.Items.Add(x); } } catch (InvalidOperationException) { s = -s; } return s * 10 + this._box.Items.Count; }
      public int Row(int n) { var s = 0; this._rows.Add(new List<int>()); this._rows[0].Add(n); try { foreach (var x in this._rows[0]) { s = s * 10 + x; if (x > 1) this._rows[0].Add(x); } } catch (InvalidOperationException) { s = -s; } return s * 10 + this._rows[0].Count; }
    }
    public static class Walks {
      private static List<int> Of(int n) { var r = new List<int>(); for (var i = 1; i <= n; ++i) r.Add(i); return r; }
      private static void Grow(List<int> l, int x) { if (x == 2) l.Add(x); }
      private static int Run(Func<int, int> f, int x) => f(x);
      public static int Added(int n) { var l = Of(n); var s = 0; try { foreach (var x in l) { s = s * 10 + x; l.Add(x); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int Inserted(int n) { var l = Of(n); var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == 2) l.Insert(0, 7); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int Shortened(int n) { var l = Of(n); var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x > 1) l.RemoveAt(0); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int Cleared(int n) { var l = Of(n); var s = 0; try { foreach (var x in l) { s = s * 10 + x; if (x == 3) l.Clear(); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int NewKey(int n) { var m = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) m[i] = i; var s = 1; try { foreach (var e in m) { s = s * 10 + e.Key; m[e.Key + 2] = 5; } } catch (InvalidOperationException) { s = -s; } return s * 100 + m.Count; }
      public static int FreedSlot(int n) { var m = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) m[i] = i; m.Remove(1); return Reused(m); }
      private static int Reused(Dictionary<int, int> m) { var s = 1; try { foreach (var e in m) { s = s * 10 + e.Key; if (!m.ContainsKey(9)) m.Add(9, 1); } } catch (InvalidOperationException) { s = -s; } return s * 100 + m.Count; }
      public static int NewMember(int n) { var h = new HashSet<int>(); for (var i = 0; i < n; ++i) h.Add(i); var s = 1; try { foreach (var x in h) { s = s * 10 + x; if (h.Add(x / 2 + 2)) s += 1; } } catch (InvalidOperationException) { s = -s; } return s * 100 + h.Count; }
      public static int ByCall(int n) { var l = Of(n); var s = 0; try { foreach (var x in l) { s = s * 10 + x; Grow(l, x); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int ByField(int n) { var b = new Bag(); b.Fill(n); return b.Walk(); }
      public static int ByValue(int n) { var l = Of(n); Func<int, int> f = x => { if (x == 3) l.Add(x); return x; }; var s = 0; try { foreach (var x in l) s = s * 10 + Run(f, x); } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int InCondition(int n) { var l = Of(n); var s = 0; try { foreach (var x in l) { { if (x == 2) l.Add(9); else s += 1; } s = s * 10 + x; } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      private static readonly List<int> _kept = new List<int>();
      private static List<int> Keep(int n) { _kept.Add(n); return _kept; }
      private static Bag Full(int n) { var b = new Bag(); b.Fill(n); return b; }
      public static int OfNested(int n) => new Shelf().Nested(n);
      public static int OfRow(int n) => new Shelf().Row(n);
      public static int OfCall(int n) { var s = 0; foreach (var x in Of(n)) { s = s * 10 + x; Keep(x); } return s; }
      public static int OfChoice(int n) { var l = Of(n); var k = Of(2); var s = 0; try { foreach (var x in n > 2 ? l : k) { s = s * 10 + x; Grow(l, x); } } catch (InvalidOperationException) { s = -s; } return s * 100 + l.Count; }
      public static int OfMember(int n) { var s = 0; foreach (var x in Full(n).Items) { s = s * 10 + x; Keep(x); } return s; }
    }
    """;

  /// <summary>Test design of #4932, 4: no walk of a helper but the one of the map that is cleared.</summary>
  private const string Plain = """
    using System;
    using System.Collections.Generic;
    public static class Plains {
      private static List<int> Of(int n) { var r = new List<int>(); for (var i = 1; i <= n; ++i) r.Add(i); return r; }
      private static int Twice(int x) { var r = new List<int>(); r.Add(x); r.Add(x); return r.Count + r[1]; }
      public static int Left(int n) { var l = Of(n); var s = 0; foreach (var x in l) { s += x; if (x == 2) { l.Add(x); break; } } return s * 100 + l.Count; }
      public static int Returned(int n) { var l = Of(n); foreach (var x in l) if (x == 2) { l.Clear(); return l.Count + 7; } return l.Count; }
      public static int Thrown(int n) { var l = Of(n); try { foreach (var x in l) if (x == 2) { l.Add(x); throw new ArgumentException("x"); } } catch (ArgumentException) { return -l.Count; } return l.Count; }
      public static int Filled(int n) { var l = Of(n); var r = new List<int>(); foreach (var x in l) { r.Add(x * 2); r[0] = x; if (r.Count > 3) r.RemoveAt(0); } return r.Count * 10 + (r.Count > 0 ? r[0] : 0); }
      public static int Inside(int n) { var l = Of(n); var s = 0; foreach (var x in l) s = s * 3 + Twice(x); return s; }
      private static int Parts(List<int> l) { var all = new List<List<int>>(); var part = new List<int>(); foreach (var x in l) { if (part.Count == 2) { all.Add(part); part = new List<int>(); } part.Add(x); } all.Add(part); return all.Count * 10 + part.Count; }
      public static int MadeHere(int n) { var s = 0; var r = new List<int>(); foreach (var x in new List<int>(new[] { n, 2 })) { s = s * 10 + x; r.Add(x); Give(r).Add(x); } return s * 10 + r.Count; }
      private static List<int> Give(List<int> l) => l;
      public static int InParts(int n) => Parts(Of(n));
      public static int RemovedKey(int n) { var m = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) m[i] = i; var s = 1; foreach (var e in m) { s = s * 10 + e.Key; m.Remove(e.Key); m.Remove(e.Key + 1); } return s * 100 + m.Count; }
      public static int ClearedMap(int n) { var m = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) m[i] = i; var s = 1; foreach (var e in m) { s = s * 10 + e.Key; if (e.Key == 1) m.Clear(); } return s * 100 + m.Count; }
    }
    """;

  /// <summary>Test design of #4936, 1 to 3.</summary>
  private const string Live = """
    export function walk(n) { const l = [1, 2, 3]; let s = 0; for (const x of l) { s = (s * 7 + x) | 0; if (l.length < n) l.push(x + 1); } return s; }
    export function shrinks(n) { const l = []; for (let i = 0; i < n; i++) l.push(i + 1); let s = 0; for (const x of l) { s = (s * 7 + x) | 0; l.pop(); } return (s * 10 + l.length) | 0; }
    export function maps(n) { const m = new Map(); m.set(1, 1); let s = 0; for (const [k, v] of m) { s = (s * 7 + k + v) | 0; if (k < n) m.set(k + 1, k); } return s; }
    export function sets(n) { const m = new Set(); m.add(1); let s = 0; for (const k of m) { s = (s * 7 + k) | 0; if (k < n) { m.add(k + 1); m.delete(k); } } return (s * 10 + m.size) | 0; }
    export function clears(n) { const m = new Map(); for (let i = 0; i < n; i++) m.set(i, i); let s = 1; for (const [k, v] of m) { s = s * 10 + v; if (k === 2) m.clear(); } return (s * 10 + m.size) | 0; }
    function more(l, x, n) { if (l.length < n) l.push(x * 2 + 1); }
    class Work { constructor(n) { this.open = [1]; this.limit = n; } run() { let s = 0; for (const x of this.open) { s = (s * 7 + x) | 0; if (this.open.length < this.limit) this.open.push(x + 3); } return s; } }
    export function fields(n) { return new Work(n).run(); }
    class Boss { constructor(n) { this.work = new Work(n); } run() { let s = 0; for (const x of this.work.open) { s = (s * 7 + x) | 0; if (this.work.open.length < this.work.limit) this.work.open.push(x + 3); } return s; } }
    export function nested(n) { return new Boss(n).run(); }
    export function captured(n) { const l = [1]; const f = []; for (const x of l) { f.push(() => x * 2); if (l.length < n) l.push(x + 1); } let s = 0; for (const g of f) s = (s * 7 + g()) | 0; return s; }
    export function rows(n) { const r = []; for (let i = 0; i < 3; i++) { const l = []; l.push(i); r.push(l); } let s = 0; for (const x of r[1]) { s = (s * 7 + x) | 0; if (r[1].length < n) r[1].push(x + 2); } return s; }
    export function called(n) { const l = [1]; let s = 0; for (const x of l) { s = (s * 7 + x) | 0; more(l, x, n); } return s; }
    """;

  private static CppProfile Profile(CppStandard standard) => AllProfiles.Single(profile => profile.Standard == standard);

  private static IrModule Script(string source) => JavaScriptFrontend.Import("live.mjs", source).Module!;

  private static string Text(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Loops(string source) => string.Join('\n', Text(ImportCSharp(source)).Split('\n').Where(line => line.Contains("for (", StringComparison.Ordinal) && line.Contains(" : ", StringComparison.Ordinal)));

  [Test, Category("Slow")]
  public void ACheckedLoop_EndsAsDotNetDoes([Values] CppStandard standard) => GivesTheValuesOfDotNet(Checked, "walks", """
    Added: 0 -98 -97 -96 -95
    Inserted: 0 101 -1197 -1196 -1195
    Shortened: 0 101 -1199 -1198 -1197
    Cleared: 0 101 1202 -12300 -12300
    NewKey: 100 -998 -997 -10096 -101195
    FreedSlot: 100 -998 -998 -997 -996
    NewMember: 100 -1098 -1097 -101296 1012304
    ByCall: 0 101 -1197 -1196 -1195
    ByField: 0 1 -12 -12 -12
    ByValue: 0 101 1202 -12296 -12295
    InCondition: 0 1101 -11197 -11196 -11195
    OfNested: 1 11 -18 -28 -38
    OfRow: 1 11 -18 -28 -38
    OfCall: 0 1 12 123 1234
    OfChoice: 1201 1202 1203 -1196 -1195
    OfMember: 0 1 12 123 1234
    """, [0, 1, 2, 3, 4], standard);

  [Test, Category("Slow")]
  public void ALoopNoStepFollowsAChangeIn_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Plain, "plains", """
    Left: 0 101 303 304 305
    Returned: 0 1 7 7 7
    Thrown: 0 1 -3 -4 -5
    Filled: 0 11 22 33 34
    Inside: 0 3 13 44 138
    MadeHere: 24 124 224 324 424
    InParts: 10 11 12 21 22
    RemovedKey: 100 1000 1000 10200 10200
    ClearedMap: 100 1001 10100 10100 10100
    """, [0, 1, 2, 3, 4], standard);

  [Test, Category("Slow")]
  public void ALiveLoop_GivesTheValuesOfNode([Values] CppStandard standard) {
    var module = Legalize(Script(Live), Profile(standard));
    var output = CompileAndRun(module, Profile(standard), """
      #include "live.hpp"
      #include <iostream>

      int main() {
        for (int n : {0, 1, 3, 5, 40})
          std::cout << live::walk(n) << ' ' << live::shrinks(n) << ' ' << live::maps(n) << ' ' << live::sets(n) << ' ' << live::clears(n) << ' ' << live::called(n) << ' ' << live::fields(n) << ' ' << live::rows(n) << ' ' << live::nested(n) << ' ' << live::captured(n) << '\n';
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd(), Is.EqualTo("""
      66 0 2 11 10 1 1 1 1 2
      66 10 2 11 101 1 1 1 1 2
      66 91 124 661 10120 77 84 75 84 132
      3251 662 6134 32671 10120 3909 4199 3733 4199 6534
      -709834490 -1616914664 -1347192129 200877065 10120 -2037479046 2111954012 -1940456248 2111954012 899168872
      """.ReplaceLineEndings("\n")));
  }

  [Test]
  public void ACheckedLoopAChangeMayBeMetIn_IsACheckedWalk() {
    var loops = Loops(Checked).Split('\n');
    Assert.That(loops, Has.Length.EqualTo(16));
    Assert.That(loops.Where(loop => !loop.Contains("ply_checked_walk(", StringComparison.Ordinal)).Select(loop => loop.Trim()), Is.EqualTo(new[] { "for (std::int32_t x : of(n)) {" }));
  }

  [Test]
  public void ALoopNoStepFollowsAChangeIn_StaysAsItIs() {
    var loops = Loops(Plain).Split('\n');
    Assert.That(loops, Has.Length.EqualTo(9).And.None.Contain("ply_checked_walk("));
    Assert.That(loops.Where(loop => loop.Contains("ply_live_walk(", StringComparison.Ordinal)), Has.One.Items.And.All.Contain("m.entries"));
  }

  [Test]
  public void ALiveLoopThatMayGrow_IsALiveWalk()
    => Assert.That(Text(Script(Live)).Split(" : ply_live_walk("), Has.Length.EqualTo(11));

  [TestCase("const l = [n]; l.push(2); const r = []; for (const x of l) r.push(x + 1); return r.length;", TestName = "C++ live walk: another list")]
  [TestCase("const l = [n]; l.push(2); for (const x of l) { if (x > 1) { l.push(1); break; } } return l.length;", TestName = "C++ live walk: a change, then break")]
  [TestCase("const m = new Map(); m.set(n, 1); let s = 0; for (const [k, v] of m) { s += v; m.delete(k); } return s;", TestName = "C++ live walk: a key that goes")]
  public void ALiveLoopNothingGrowsIn_StaysAsItIs(string body)
    => Assert.That(Text(Script($"export function f(n) {{ {body} }}")), Does.Contain(" : ").And.Not.Contain("ply_live_walk"));

  // Another name of the collection, which its variable alone does not show.
  [TestCase("public static int F(List<int> l) { var r = l; var s = 0; foreach (var x in l) { s += x; r.Add(x); } return s; }", TestName = "C++ checked walk: a second variable")]
  [TestCase("public static int F(List<int> l, List<int> r) { var s = 0; foreach (var x in l) { s += x; r.Add(x); } return s; }", TestName = "C++ checked walk: two parameters")]
  [TestCase("public static int F(List<int> l) { var r = new List<int>(); l = r; var s = 0; foreach (var x in l) { s += x; r.Add(x); } return s; }", TestName = "C++ checked walk: a parameter that is given the list")]
  [TestCase("private static List<int> _k = new List<int>(); public static int F(int n) { var r = new List<int>(); _k = r; var s = 0; foreach (var x in _k) { s += x; r.Add(x); } return s; }", TestName = "C++ checked walk: a field that is given the list")]
  [TestCase("private static void Set(ref List<int> a, List<int> b) { a = b; } public static int F(List<int> l) { var r = new List<int>(); Set(ref r, l); var s = 0; foreach (var x in l) { s += x; r.Add(x); } return s; }", TestName = "C++ checked walk: a call gives the variable the list")]
  [TestCase("public static int F(List<int> l, int n) { var s = 0; foreach (var x in l) { if (x > n) { l.Add(x); if (s > 3) continue; break; } s += x; } return s; }", TestName = "C++ checked walk: continue between the change and the jump")]
  [TestCase("public static int F(List<int> l, int n) { var s = 0; foreach (var x in l) { try { l.Add(x); s /= n; } catch (DivideByZeroException) { s = 1; } } return s; }", TestName = "C++ checked walk: a change in a try")]
  [TestCase("private static bool More(List<int> l) { l.Add(1); return true; } public static int F(List<int> l) { var s = 0; foreach (var x in l) { if (More(l)) s += x; else s--; } return s; }", TestName = "C++ checked walk: a change in a condition")]
  [TestCase("public static int F(List<int> l, int n) { var s = 0; foreach (var x in l) { { var y = x + n; if (y > 3) s++; l.Add(y); } s += x; } return s; }", TestName = "C++ checked walk: a block in the body")]
  [TestCase("public static int F(List<int> l, int n) { var s = 0; foreach (var x in l) { s += x; if (n > 0) s += F(l, n - 1); l.Add(s); } return s; }", TestName = "C++ checked walk: a function that calls itself")]
  [TestCase("public static int F(List<int> l, int n) { var s = 0; foreach (var x in l) { s += x; if (x > n) s++; else if (x < 0) l.Add(s); } return s; }", TestName = "C++ checked walk: in the other branch")]
  [TestCase("private static IEnumerable<int> Up(List<int> l, int n) { l.Add(n); yield return n; } public static int F(List<int> l) { var s = 0; foreach (var x in l) foreach (var y in Up(l, x)) s += y; return s; }", TestName = "C++ checked walk: an iterator changes the list")]
  public void AChangeThatMayBeOfTheCollection_IsSeen(string members) => Assert.That(Loops(Class(members)), Does.Contain("ply_checked_walk("));

  [TestCase("private static List<List<int>> _k = new List<List<int>>(); public static int F(List<int> l) { var r = new List<int>(); _k.Add(r); r.Add(1); foreach (var x in r) l.Add(x); return l.Count; }", TestName = "C++ plain walk: over the list made here")]
  [TestCase("private static List<List<int>> _k = new List<List<int>>(); public static int F(int n) { var r = new List<int>(); var q = new List<int>(); _k.Add(r); _k.Add(q); r.Add(1); foreach (var x in r) q.Add(x); return q.Count; }", TestName = "C++ plain walk: two lists made here")]
  [TestCase("public static int F(List<int> l, int n) { var s = 0; var r = new List<int>(); foreach (var x in r) { s += x; if (n > 0) s += F(l, n - 1); } foreach (var x in l) r.Add(x); return s; }", TestName = "C++ plain walk: in a function that calls itself")]
  [TestCase("private static int Other(List<int> l) { l.Add(1); l.RemoveAt(0); return l.Count; } private static IEnumerable<int> Each(List<int> l) { foreach (var x in l) yield return x; } public static int F(List<int> l) { var s = Other(l); foreach (var y in Each(l)) s += y; return s; }", TestName = "C++ plain walk: an iterator")]
  [TestCase("private static int Other(List<int> l) { l.Add(1); l.RemoveAt(0); return l.Count; } private static IEnumerable<int> Up(int n) { for (var i = 0; i < n; ++i) yield return i; } public static int F(List<int> l) { var s = Other(l); foreach (var x in l) foreach (var y in Up(x)) s += y; return s; }", TestName = "C++ plain walk: over a sequence in the body")]
  public void AChangeOfAnotherList_IsNoneOfTheLoop(string members) => Assert.That(Loops(Class(members)), Is.Not.Empty.And.Not.Contain("ply_checked_walk("));

  [TestCase("public static int F(List<int> l) { foreach (var x in l) l[0] = x + 1; return l[0]; }", "a loop over a list<i32> whose body may write an element", TestName = "C++ refused walk: an element written")]
  [TestCase("public static int F(List<int> l) { foreach (var x in l) { l.Add(x); l.RemoveAt(0); } return l[0]; }", "a loop over a list<i32> whose body may write an element", TestName = "C++ refused walk: as long as before")]
  [TestCase("public static int F(Dictionary<int, int> m) { foreach (var e in m) { m.Remove(e.Key); m[e.Key + 1] = 1; } return m.Count; }", "whose body may both add a key", TestName = "C++ refused walk: a key for another one")]
  [TestCase("public static int F(HashSet<int> m) { foreach (var e in m) { m.Clear(); m.Add(e + 1); } return m.Count; }", "whose body may both add a key", TestName = "C++ refused walk: a set made anew")]
  public void AChangeTheLengthDoesNotTell_IsRefused(string members, string named)
    => Assert.That(CppEmitter.Check(Legalize(ImportCSharp(Class(members)), CppProfile.Cpp20), CppProfile.Cpp20).Select(problem => problem.ToString()), Has.One.Items.And.All.Contain("PLY1450").And.All.Contain(named));

  [Test]
  public void ALiveMapClearedAndAddedTo_IsRefused()
    => Assert.That(CppEmitter.Check(Legalize(Script("export function f(n) { const m = new Map(); m.set(n, 1); let s = 0; for (const [k, v] of m) { s += v; if (s < 9) { m.clear(); m.set(k + 1, 1); } } return s; }"), CppProfile.Cpp20), CppProfile.Cpp20).Select(problem => problem.ToString()), Has.One.Contains("PLY1450"));

  private static string Class(string members) => $"using System; using System.Collections.Generic; public static class S {{ {members} }}";

}
