using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An array read as a sequence is the array, not a copy of it (#3490): a loop sees what was stored since
/// the sequence was made, and what its own body stores. The expected values are .NET's.
/// </summary>
[TestFixture]
public sealed class VBScriptArraySequenceTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;
    public sealed class H { public int[] A = new int[2]; }
    public struct P { public int X; public P(int x) { X = x; } }
    public static class T {
      static int[] G = new int[] { 1, 2 };
      static int Sum(IEnumerable<int> q) { var n = 0; foreach (var x in q) n = n * 10 + x; return n; }
      static int Through(int[] a, int[] b) { IEnumerable<int> q = a; b[0] = 7; return Sum(q); }
      static int[] Given(H h) { return h.A; }
      public static int Later() { var a = new int[2]; IEnumerable<int> q = a; a[0] = 7; return Sum(q); }
      public static int InTheLoop() { var a = new int[] { 1, 2, 3 }; IEnumerable<int> q = a; var n = 0; foreach (var x in q) { a[2] = 9; n = n * 10 + x; } return n; }
      public static int Twice() { var a = new int[] { 1, 2 }; IEnumerable<int> q = a; var n = Sum(q); a[1] = 5; return n * 100 + Sum(q); }
      public static int Replaced() { var a = new int[] { 1, 2 }; IEnumerable<int> q = a; a[0] = 3; a = new int[] { 8, 9 }; return Sum(q); }
      public static int OfAField() { var h = new H(); IEnumerable<int> q = h.A; h.A[1] = 7; return Sum(q); }
      public static int OfAGlobal() { IEnumerable<int> q = G; G[0] = 7; return Sum(q); }
      public static int OfAResult() { var h = new H(); IEnumerable<int> q = Given(h); h.A[0] = 7; return Sum(q); }
      public static int OfAParameter() { var a = new int[] { 1, 2 }; return Through(a, a); }
      public static int Chosen() { var a = new int[] { 1, 2 }; var b = new int[] { 3, 4 }; IEnumerable<int> q = a.Length == 2 ? a : b; a[0] = 7; return Sum(q); }
      public static int BesideAnAlias() { var a = new int[] { 1, 2 }; IEnumerable<int> q = a; var b = a; b[0] = 7; return Sum(q); }
      public static int BesideAView() { var a = new int[] { 1, 2 }; IEnumerable<int> q = a; var s = a.AsSpan(); s[1] = 7; return Sum(q); }
      public static int BesideAClosure() { var a = new int[] { 1, 2 }; IEnumerable<int> q = a; Action f = () => a[1] = 7; f(); return Sum(q); }
      public static int OfStructures() { var a = new P[] { new P(1), new P(2) }; IEnumerable<P> q = a; a[0] = new P(7); a[1].X = 8; var n = 0; foreach (var p in q) n = n * 10 + p.X; return n; }
      public static int OfLongs() { var a = new long[] { 1, 2 }; IEnumerable<long> q = a; a[1] = long.MaxValue; var n = 0L; foreach (var x in q) n = x; return n == long.MaxValue ? 1 : 0; }
      public static int OfStrings() { var a = new string[] { "a", "b" }; IEnumerable<string> q = a; a[1] = "xyz"; var n = 0; foreach (var x in q) n = n * 10 + x.Length; return n; }
      public static int LeftEarly() { var a = new int[] { 1, 2, 3 }; IEnumerable<int> q = a; a[0] = 5; var n = 0; foreach (var x in q) { if (x == 3) break; if (x == 2) continue; n += x; } return n; }
      public static int NoElements() { var a = new int[0]; IEnumerable<int> q = a; return Sum(q) + 3; }
      public static int NeverChanged() { var a = new int[] { 4, 5 }; IEnumerable<int> q = a; return Sum(q); }
      public static int ChangedBefore() { var a = new int[2]; a[1] = 6; return Sum(a); }
    }
    """;

  private static readonly (string Function, int Value)[] _values = [
    ("Later", 70), ("InTheLoop", 129), ("Twice", 1215), ("Replaced", 32), ("OfAField", 7), ("OfAGlobal", 72), ("OfAResult", 70), ("OfAParameter", 72), ("Chosen", 72),
    ("BesideAnAlias", 72), ("BesideAView", 17), ("BesideAClosure", 17), ("OfStructures", 78), ("OfLongs", 1), ("OfStrings", 13), ("LeftEarly", 5), ("NoElements", 3), ("NeverChanged", 45), ("ChangedBefore", 6)
  ];

  private static IrModule Module(string members) => ImportCSharpRaw($"using System; using System.Collections.Generic; public static class T {{ {members} }}");

  [Test]
  public void TheInterpreter_GivesTheValuesOfNet() {
    var module = ImportCSharpRaw(Source);
    Assert.That(_values.Select(row => (row.Function, IrInterpreter.Call(module, row.Function, []))), Is.EqualTo(_values.Select(row => (row.Function, (object?)row.Value))));
  }

  [Test, Category("EndToEnd")]
  public void AnArrayReadAsASequence_IsSeenAsItIs() {
    var driver = string.Join('\n', _values.Select(row => $"WScript.Echo \"{row.Function} \" & {row.Function}()"));
    Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(Source)), driver), Is.EqualTo(_values.Select(row => $"{row.Function} {row.Value}")));
  }

  /// <summary>An array nothing changes stays a VBScript array.</summary>
  [TestCase("public static int F() { var a = new int[] { 4, 5 }; IEnumerable<int> q = a; var n = a[0]; foreach (var x in q) n += x; return n; }", "Set q = ply_arr_seq(ply_share(a))")]
  public void AnArrayNothingChanges_StaysAVBScriptArray(string members, string written)
    => Assert.That(LegalizedEmit(Module(members)), Does.Contain(written).And.Contain("n = a("));

  /// <summary>An iterator and a lambda keep arrays of a form of their own: a sequence of one that changes is refused.</summary>
  [TestCase("static IEnumerable<int> S() { var a = new int[2]; IEnumerable<int> q = a; a[0] = 7; foreach (var x in q) yield return x; } public static int F() { var n = 0; foreach (var x in S()) n += x; return n; }")]
  [TestCase("public static int F() { Func<int[], int> g = a => { IEnumerable<int> q = a; a[0] = 7; var n = 0; foreach (var x in q) n += x; return n; }; return g(new int[2]); }")]
  public void ASequenceOfAnArrayThatStaysACopy_IsRefusedByName(string members)
    => Assert.That(VBScriptEmitter.Check(Module(members)).Select(problem => problem.ToString()),
      Has.Some.Contains("PLY2650").And.Contains("the array a read as a sequence"));

  /// <summary>The same places are written while the array does not change.</summary>
  [Test, Category("EndToEnd")]
  public void ASequenceOfSuchAnArrayThatStaysAsItIs_Runs() {
    var module = Module("""
      static IEnumerable<int> S() { var a = new int[] { 1, 2 }; IEnumerable<int> q = a; foreach (var x in q) yield return x; }
      public static int F() { var n = 0; foreach (var x in S()) n = n * 10 + x; return n; }
      public static int G() { Func<int[], int> g = a => { IEnumerable<int> q = a; var n = 0; foreach (var x in q) n = n * 10 + x; return n; }; return g(new int[] { 3, 4 }); }
      """);
    Assert.That(RunLines(LegalizedEmit(module), "WScript.Echo F()\nWScript.Echo G()"), Is.EqualTo(new[] { "12", "34" }));
  }

  /// <summary>An iterator that hands on every element of an array hands on copies of its structures, and takes the array as it is then.</summary>
  [Test, Category("EndToEnd")]
  public void YieldFromAnArray_GivesItsElements() {
    var x = new IrField("x", IrType.I32, false);
    var point = new IrStructType("P", [x]);
    var type = IrType.Struct(point);
    var (a, item, n) = (L("a", IrType.Array(type)), L("item", type), L("n", IrType.I32));
    var module = new IrModule("M", [
      Function("Items", false, IrType.Sequence(type, true), [a], new IrYieldFrom(new IrArraySequence(R(a))), new IrStore(R(a), I(0), new IrStructNew(type, [I(9)]))),
      Function("F", IrType.I32, [], new IrDeclare(a, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(type), [new IrStructNew(type, [I(1)]), new IrStructNew(type, [I(2)])])), new IrDeclare(n, I(0)),
        new IrForEachSequence(item, new IrCall("Items", IrType.Sequence(type, true), [R(a)]), Block(new IrAssign(n, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(n), I(10)), new IrFieldLoad(R(item), x))))), new IrReturn(R(n)))
    ]) { Types = [point] };
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(12));
    Assert.That(RunLines(LegalizedEmit(module), "WScript.Echo F()"), Is.EqualTo(new[] { "12" }));
  }

  /// <summary>No array is no sequence.</summary>
  [Test, Category("EndToEnd")]
  public void NoArray_IsAnError() {
    var (a, item) = (L("a", IrType.Array(IrType.I32)), L("item", IrType.I32));
    var module = new IrModule("M", [Function("F", IrType.I32, [a], new IrForEachSequence(item, new IrArraySequence(R(a)), Block(new IrReturn(R(item)))), new IrReturn(I(0)))]);
    Assert.That(RunLines(LegalizedEmit(module), "On Error Resume Next\nDim q\nq = F(Null)\nWScript.Echo Err.Source"), Is.EqualTo(new[] { "NullReferenceException" }));
  }

}
