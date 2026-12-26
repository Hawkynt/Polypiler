using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// One array under several names: a view of a field's, a global's or a list's array (#3386), a structure
/// that holds it (#3441), a view, a closure or both beside it in a call (#3474). The expected values are
/// .NET's.
/// </summary>
[TestFixture]
public sealed class VBScriptOneArrayTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;
    public sealed class H { public int[] A = new int[4]; public Memory<int> M; public Func<int> Read; }
    public sealed class Taker { public int N; public Taker(int[] a) { a[1] = 6; N = 100; } }
    public struct S { public int[] A; public int N; public S(int[] a, int n) { A = a; N = n; } }
    public static class T {
      static int[] G = new int[3];
      static int Both(int[] a, Span<int> s) { a[0] = 7; s[1] = 8; return a[1] * 10 + s[0]; }
      static int ReadBoth(int[] a, Span<int> s) { s[1] = 8; return a[1]; }
      static Action Later(int[] a) { return () => a[0] = 7; }
      static void Raise(int[] a) { var s = a.AsSpan(); s[0] = 7; throw new InvalidOperationException("x"); }
      static int ThroughG(int[] a) { var s = a.AsSpan(); s[0] = 7; return G[0]; }
      static int Two(int[] a, int[] b) { var s = a.AsSpan(); s[0] = 7; return b[0]; }
      static int Call(int[] a, Action f) { f(); return a[0]; }
      static int[] Kept(H h) { var a = new int[2]; h.M = a.AsMemory(); return a; }
      static IEnumerable<int> Items(int[] a) { yield return a[0]; a[1] = 5; yield return a[1]; }
      static void Set(int[] a) { a[0] = 7; }
      static int Give(int[] a) { a[0] = 7; return a[1]; }
      static void SetRaise(int[] a) { a[0] = 7; throw new InvalidOperationException("x"); }
      static IEnumerable<int> OwnArray() { var a = new int[] { 1, 2 }; Func<int> g = () => a[0] * 10 + a[1]; Set(a); var t = new Taker(a); yield return g() + t.N; }
      static int Replace(int[] a) { Func<int> f = () => a[0]; a[0] = 7; a = new int[] { 3 }; return f(); }
      static int Sum(S s) { s.A[0] = 5; s.N = 9; return s.A[0] + s.N; }
      static S Make(int n) { var a = new int[2]; a[0] = n; return new S(a, n); }
      public static int KeptField() { var h = new H(); var s = h.A.AsSpan(); s[0] = 7; return h.A[0]; }
      public static int KeptGlobal() { var s = G.AsSpan(1, 2); s[0] = 7; return G[1]; }
      public static int KeptElement() { var l = new List<int[]>(); l.Add(new int[2]); var s = l[0].AsSpan(); s[1] = 7; return l[0][1]; }
      public static int CopyIntoField() { var h = new H(); var s = new int[] { 1, 2, 3, 4 }; s.AsSpan().CopyTo(h.A); return h.A[3]; }
      public static int FieldSeenByView() { var h = new H(); var s = h.A.AsSpan(1); h.A[1] = 7; return s[0] * 10 + s.Length; }
      public static int ChosenView() { var a = new int[2]; var b = new int[2]; var s = (a.Length == 2 ? a : b).AsSpan(); s[0] = 7; return a[0] * 10 + b[0]; }
      public static int CapturedView() { var a = new int[2]; Func<int> f = () => a[0]; var s = a.AsSpan(); s[0] = 7; return f(); }
      public static int ViewThenAlias() { var a = new int[2]; var s = a.AsSpan(); var b = a; s[0] = 7; return b[0]; }
      public static int ReturnedBesideItsMemory() { var h = new H(); var a = Kept(h); h.M.Span[1] = 7; return a[1]; }
      public static int ArrayAndView() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); var r = Both(a, s); return r * 100 + a[0] * 10 + a[1]; }
      public static int ReadArrayAndView() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); return ReadBoth(a, s); }
      public static int RaisedWithAView() { var a = new int[] { 1, 2 }; try { Raise(a); } catch (InvalidOperationException) { } return a[0]; }
      public static int GlobalAndParameter() { G[0] = 1; return ThroughG(G); }
      public static int OneArrayTwice() { var a = new int[] { 1, 2 }; return Two(a, a); }
      public static int After() { var a = new int[] { 1, 2 }; var f = Later(a); f(); return a[0]; }
      public static int ArrayAndClosure() { var a = new int[] { 1, 2 }; return Call(a, () => a[0] = 7); }
      public static int IteratorLater() { var a = new int[2]; var q = Items(a); a[0] = 7; var n = 0; foreach (var x in q) n = n * 10 + x; return n * 10 + a[1]; }
      public static int CalledAndReferenced() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Action<int[]> f = Set; Set(a); var r = s[0]; s[0] = 1; f(a); return r * 10 + s[0]; }
      public static int GivenAndReferenced() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Func<int[], int> f = Give; return Give(a) * 100 + s[0] * 10 + f(a); }
      public static int RaisedAndReferenced() { var a = new int[] { 1, 2 }; var s = a.AsSpan(); Action<int[]> f = SetRaise; try { SetRaise(a); } catch (InvalidOperationException) { } return s[0]; }
      public static int InAnIterator() { var n = 0; foreach (var x in OwnArray()) n += x; return n; }
      public static int CapturedReplaced() { var a = new int[] { 1 }; return Replace(a) * 10 + a[0]; }
      public static int CapturedEachPass() { var l = new List<Func<int>>(); for (var i = 0; i < 2; ++i) { var a = new int[1]; l.Add(() => a[0]); var b = a; b[0] = i + 3; } return l[0]() * 10 + l[1](); }
      public static int InAStructure() { var a = new int[2]; var s = new S(a, 1); a[0] = 7; return s.A[0]; }
      public static int CopiedStructure() { var s = new S(new int[2], 1); var t = s; t.A[0] = 7; t.N = 2; return s.A[0] * 10 + s.N; }
      public static int PassedStructure() { var s = new S(new int[2], 1); var r = Sum(s); return r * 100 + s.A[0] * 10 + s.N; }
      public static int OutOfAStructure() { var s = new S(new int[2], 1); var b = s.A; b[1] = 7; return s.A[1]; }
      public static int ViewOfAStructure() { var s = new S(new int[2], 1); var v = s.A.AsSpan(); v[1] = 7; return s.A[1]; }
      public static int CapturedAlias() { var a = new int[2]; Func<int> g = () => a[0]; var b = a; b[0] = 7; return g(); }
      public static int CapturedLater() { var a = new int[2]; var b = a; b[0] = 1; int[] c = null; c = a; Func<int> h = () => c[0]; return h(); }
      public static int CapturedOptional() { var a = new int[2]; int[]? o = a; Func<int> h = () => o![0]; a[0] = 7; return h(); }
      public static unsafe int BytesOfAField() { var h = new H(); fixed (int* p = h.A) { var b = (byte*)p; b[5] = 7; return h.A[1] + b[5]; } }
      public static int MovedIntoAStructure() { var s = Make(6); return s.A[0] * 10 + s.N; }
    }
    """;

  private static readonly (string Function, int Value)[] _values = [
    ("KeptField", 7), ("KeptGlobal", 7), ("KeptElement", 7), ("CopyIntoField", 4), ("FieldSeenByView", 73), ("ChosenView", 70), ("CapturedView", 7), ("ViewThenAlias", 7), ("ReturnedBesideItsMemory", 7),
    ("ArrayAndView", 8778), ("ReadArrayAndView", 8), ("RaisedWithAView", 7), ("GlobalAndParameter", 7), ("OneArrayTwice", 7), ("After", 7), ("ArrayAndClosure", 7), ("IteratorLater", 755), ("CalledAndReferenced", 77), ("GivenAndReferenced", 272), ("RaisedAndReferenced", 7), ("InAnIterator", 176), ("CapturedReplaced", 37), ("CapturedEachPass", 34),
    ("InAStructure", 7), ("CopiedStructure", 71), ("PassedStructure", 1451), ("OutOfAStructure", 7), ("ViewOfAStructure", 7), ("CapturedAlias", 7), ("CapturedLater", 1), ("CapturedOptional", 7), ("BytesOfAField", 1799), ("MovedIntoAStructure", 66)
  ];

  private static string Script(string members)
    => LegalizedEmit(ImportCSharpRaw($"using System; using System.Collections.Generic; public struct S {{ public int[] A; public S(int[] a) {{ A = a; }} }} public static class T {{ {members} }}"));

  /// <summary>An array one name reaches after the other, a view that is only read and a function only other scripts call need no holder.</summary>
  [TestCase("static S Make(int n) { var a = new int[2]; a[0] = n; return new S(a); } public static int F() { var s = Make(6); return s.A[0]; }")]
  [TestCase("public static int F() { var a = new int[2]; a[0] = 7; var s = new S(a); return s.A[0]; }")]
  [TestCase("static int[] G = new int[] { 1, 2 }; public static int F() { ReadOnlySpan<int> s = G; return s[1]; }")]
  [TestCase("public static int F(int[] a) { var s = a.AsSpan(); s[0] = 7; return a[0]; }")]
  [TestCase("static int[] Join(int[] a, int[] b) { var r = new int[a.Length + b.Length]; a.AsSpan().CopyTo(r); b.AsSpan().CopyTo(r.AsSpan(a.Length)); return r; } public static int F() { var a = new int[1]; a[0] = 7; return Join(a, new int[2])[0]; }")]
  [TestCase("public static int F(int[] a) { Action f = () => a[0] = 7; f(); return a[0]; }")]
  [TestCase("static IEnumerable<int[]> S() { for (var i = 0; i < 2; ++i) { var a = new int[1]; a[0] = i; yield return a; } } public static int F() { var n = 0; foreach (var x in S()) n += x[0]; return n; }")]
  public void AnArrayWithOneNameAtATime_StaysAVBScriptArray(string members)
    => Assert.That(Script(members), Does.Not.Contain("ply_Arr").And.Not.Contain("ply_share"));

  /// <summary>An iterator keeps arrays of its own form: one that changes after it is yielded, or in the loop, is refused (#3441).</summary>
  [TestCase("static IEnumerable<int[]> S(int[] a) { yield return a; a[0] = 7; yield return a; } public static int F() { var n = 0; foreach (var x in S(new int[1])) n += x[0]; return n; }", "the shared array a assigned to the sequence")]
  [TestCase("static int[] G = new int[1]; static IEnumerable<int[]> S() { yield return G; } public static int F() { foreach (var x in S()) x[0] = 7; return G[0]; }", "the array G assigned to the sequence")]
  public void AnArrayYieldedAndChanged_IsRefusedByName(string members, string copy)
    => Assert.That(VBScriptEmitter.Check(ImportCSharpRaw($"using System; using System.Collections.Generic; public static class T {{ {members} }}")).Select(problem => problem.ToString()),
      Has.Some.Contains("PLY2650").And.Contains(copy));

  /// <summary>The holder of a shared array is the buffer of its views; a script without such a view keeps the holder it had.</summary>
  [Test]
  public void AViewOfASharedArray_IsOneOfItsHolder() {
    var script = Script("static int[] G = new int[3]; public static int F() { var s = G.AsSpan(); s[1] = 7; return G[1]; }");
    var holder = script[script.IndexOf("Class ply_Arr", StringComparison.Ordinal)..];
    Assert.That(script, Does.Contain("Set s = ply_span_from_buf(ply_share_buf(G, 5, 4), 0, -1)"));
    // The buffer class has these members too, so only the holder's own text counts.
    Assert.That(holder[..holder.IndexOf("End Class", StringComparison.Ordinal)], Does.Contain("Public ElemKind").And.Contain("Public ElemSize").And.Contain("Public Sub SetElem"));
    Assert.That(Script("static int[] G = new int[3]; public static int F() { var s = G; s[1] = 7; return G[1]; }"),
      Does.Contain("Class ply_Arr").And.Not.Contain("SetElem"));
  }

  [Test]
  public void TheInterpreter_GivesTheValuesOfNet() {
    var module = ImportCSharpRaw(Source);
    Assert.That(_values.Select(row => (row.Function, IrInterpreter.Call(module, row.Function, []))), Is.EqualTo(_values.Select(row => (row.Function, (object?)row.Value))));
  }

  [Test, Category("EndToEnd")]
  public void AnArrayUnderSeveralNames_IsOneArray() {
    var driver = string.Join('\n', _values.Select(row => $"WScript.Echo \"{row.Function} \" & {row.Function}()"));
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(Source)), driver), Is.EqualTo(_values.Select(row => $"{row.Function} {row.Value}")));
  }

}
