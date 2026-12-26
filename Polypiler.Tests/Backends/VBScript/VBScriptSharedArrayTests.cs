using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Arrays two holders share and one of them changes (#1785). The places an array moves between form a
/// class; a class with a copy a run could tell from sharing and a stored element holds its arrays in a
/// <c>ply_Arr</c>, given on with <c>Set</c>, and every other array stays a VBScript array. A shared
/// array copied where it cannot stay shared - a function value, a collection - is refused with
/// <c>PLY2650</c>. The interpreter is the oracle, and cscript runs what is written.
/// </summary>
[TestFixture]
public sealed class VBScriptSharedArrayTests {

  /// <summary>Classes whose arrays are aliased and changed, through each kind of place, and what <c>T.F()</c> returns.</summary>
  private static readonly object[] _shared = [
    new object[] { "local", "public static class T { public static int F() { var a = new int[2]; var b = a; b[0] = 7; return a[0]; } }", 7 },
    new object[] { "local given again", "public static class T { public static int F() { var a = new int[2]; var b = new int[5]; b = a; b[0] = 7; return a[0] + b.Length; } }", 9 },
    new object[] { "local given another array", "public static class T { public static int F() { var a = new int[2]; a[0] = 3; var b = a; var n = b[0]; b = new int[5]; b[0] = 9; return a[0] + n + b.Length + b[0]; } }", 20 },
    new object[] { "conditional", "public static class T { public static int F() { return G(true) * 10 + G(false); } public static int G(bool c) { var a = new int[2]; var x = new int[2]; var b = c ? a : x; b[0] = 7; return a[0]; } }", 70 },
    new object[] { "global", "public static class T { static int[] _g = new int[2]; public static int F() { var b = _g; b[0] = 7; return _g[0]; } }", 7 },
    new object[] { "global read while another function changes it", "public static class T { static readonly int[] Table = { 1, 2 }; public static int F() { var b = Table; return G() + b[0]; } public static int G() { Table[0] = 7; return 0; } }", 7 },
    new object[] { "result", "public static class T { public static int[] Id(int[] p) { return p; } public static int F() { var a = new int[2]; Id(a)[0] = 7; return a[0]; } }", 7 },
    new object[] { "result of a conditional", "public static class T { public static int[] Pick(bool c, int[] p, int[] q) { return c ? p : q; } public static int F() { var a = new int[2]; var z = new int[1]; Pick(true, a, z)[0] = 7; Pick(false, a, z)[0] = 2; return a[0] * 10 + z[0]; } }", 72 },
    new object[] { "parameter", "public static class T { public static void W(int[] p) { var q = p; q[1] = 5; } public static int F() { var a = new int[2]; W(a); return a[1]; } }", 5 },
    new object[] { "field", "public sealed class Box { public int[] Items = new int[0]; } public static class T { public static int F() { var a = new int[2]; var box = new Box(); box.Items = a; box.Items[0] = 7; return a[0]; } }", 7 },
    new object[] { "field given to a local", "public sealed class Box { public int[] Items = new int[2]; } public static class T { public static int F() { var box = new Box(); var b = box.Items; b[0] = 7; b[1]++; return box.Items[0] + box.Items[1]; } }", 8 },
    new object[] { "field passed to a function", "public sealed class Box { public int[] Items = new int[2]; } public static class T { public static void W(int[] p) { p[0] = 7; } public static int F() { var box = new Box(); W(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "field passed to a method", "public sealed class Box { public int[] Items = new int[2]; public void W(int[] p) { p[0] = 7; } } public static class T { public static int F() { var box = new Box(); box.W(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "field passed to a static method", "public sealed class Box { public int[] Items = new int[2]; public static void W(int[] p) { p[0] = 7; } } public static class T { public static int F() { var box = new Box(); Box.W(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "field passed to an override", "public abstract class A { public abstract int W(int[] p); } public sealed class B : A { public override int W(int[] p) { p[0] = 7; return 0; } } public sealed class Box { public int[] Items = new int[2]; } public static class T { public static int F() { A a = new B(); var box = new Box(); a.W(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "field passed to one of two overrides", "public abstract class A { public abstract int S(int[] p); } public class B : A { public override int S(int[] p) { return p.Length; } } public class C : A { public override int S(int[] p) { p[0] = 7; return 0; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static A Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); var n = Pick(true).S(box.Items); Pick(false).S(box.Items); return box.Items[0] + n; } }", 10 },
    new object[] { "field passed to an interface method", "public interface I { int S(int[] p); } public class B : I { public int S(int[] p) { return p.Length; } } public class C : I { public int S(int[] p) { p[0] = 7; return 0; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static I Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); Pick(false).S(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "field passed to a constructor", "public sealed class Box { public int[] Items = new int[2]; } public sealed class Taker { public Taker(int[] p) { p[0] = 7; } } public static class T { public static int F() { var box = new Box(); new Taker(box.Items); return box.Items[0]; } }", 7 },
    new object[] { "field returned by a method", "public sealed class Box { public int[] Items = new int[2]; public int[] Get() { return Items; } } public static class T { public static int F() { var box = new Box(); box.Get()[1] = 6; return box.Items[1]; } }", 6 },
    new object[] { "field filled", "public sealed class Box { public int[] Items = new int[3]; } public static class T { public static int F() { var box = new Box(); var b = box.Items; System.Array.Fill(b, 4); return box.Items[0] + box.Items[2]; } }", 8 },
    new object[] { "field copied into", "public sealed class Box { public int[] Items = new int[3]; } public static class T { public static int F() { var box = new Box(); var b = box.Items; System.Array.Copy(new int[] { 1, 2, 3 }, 0, b, 0, 3); return box.Items[0] + box.Items[2]; } }", 4 },
    new object[] { "local declared without a value", "public static class T { public static int F() { var a = new int[2]; int[] b; b = a; b[0] = 7; return a[0]; } }", 7 },
    new object[] { "result measured", "public static class T { public static int[] Id(int[] p) { return p; } public static int F() { var a = new int[3]; Id(a)[0] = 7; return a[0] + Id(a).Length; } }", 10 },
    new object[] { "inside a lambda", "public static class T { public static int F() { System.Func<int> g = () => { var x = new int[1]; var y = x; y[0] = 3; return x[0]; }; return g(); } }", 3 },
    new object[] { "record equality","public sealed record P(int[] Items); public static class T { public static int F() { var a = new int[2]; var p = new P(a); var q = new P(a); a[0] = 1; p.Items[1] = 2; return (p == q ? 100 : 0) + q.Items[0] + q.Items[1]; } }", 103 }
  ];

  [TestCaseSource(nameof(_shared))]
  public void AnArrayAliasedAndChanged_IsShared(string place, string source, int result) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty, place);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result), place);
    Assert.That(Emit(module), Does.Contain("Class ply_Arr"), place);
  }

  [TestCaseSource(nameof(_shared))]
  [Category("EndToEnd")]
  public void AnArrayAliasedAndChanged_RunsAsTheInterpreterComputes(string place, string source, int result)
    => Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), "WScript.Echo F()"), Is.EqualTo(new[] { result.ToString(System.Globalization.CultureInfo.InvariantCulture) }), place);

  /// <summary>Arrays shared through a list or a map (#1799), and what <c>T.F()</c> returns.</summary>
  private static readonly object[] _sharedInCollections = [
    new object[] { "map element changed", "public static class T { public static int F() { var m = new System.Collections.Generic.Dictionary<int, int[]>(); m[1] = new int[2]; m[1][0] = 7; return m[1][0]; } }", 7 },
    new object[] { "list element changed", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); l[0][0] = 7; return l[0][0]; } }", 7 },
    new object[] { "list element given to a local", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); var b = l[0]; b[0] = 7; return l[0][0]; } }", 7 },
    new object[] { "local added to a list", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); var a = new int[2]; l.Add(a); l[0][0] = 7; return a[0]; } }", 7 },
    new object[] { "list element returned", "public static class T { public static int[] G(System.Collections.Generic.List<int[]> l) { return l[0]; } public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); G(l)[0] = 7; return l[0][0]; } }", 7 },
    new object[] { "list element passed to a function", "public static class T { public static void W(int[] p) { p[0] = 7; } public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); W(l[0]); return l[0][0]; } }", 7 },
    new object[] { "loop over a list", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); foreach (var x in l) x[0] = 7; return l[0][0]; } }", 7 },
    new object[] { "list of a local", "public static class T { public static int F() { var a = new int[2]; var l = new System.Collections.Generic.List<int[]> { a }; a[0] = 7; return l[0][0]; } }", 7 },
    new object[] { "aliased local added", "public static class T { public static int F() { var a = new int[2]; var b = a; b[0] = 1; var l = new System.Collections.Generic.List<int[]>(); l.Add(a); return l[0][0]; } }", 1 },
    new object[] { "list element given to a field", "public sealed class Box { public int[] Items = new int[2]; } public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); var box = new Box(); box.Items = l[0]; box.Items[0] = 7; return l[0][0]; } }", 7 },
    new object[] { "list elements of a conditional", "public static class T { public static int F() { return G(true) * 10 + G(false); } public static int G(bool c) { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); l.Add(new int[2]); var b = c ? l[0] : l[1]; b[0] = 7; return l[0][0]; } }", 70 },
    new object[] { "loop over a map", "public static class T { public static int F() { var m = new System.Collections.Generic.Dictionary<int, int[]>(); m[1] = new int[2]; foreach (var entry in m) entry.Value[0] = 7; return m[1][0]; } }", 7 },
    new object[] { "list set and insert", "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); var a = new int[1]; var b = new int[1]; l.Add(new int[1]); l[0] = a; l.Insert(0, b); l[0][0] = 3; l[1][0] = 4; return a[0] * 10 + b[0]; } }", 43 },
    new object[] { "map add and try add", "public static class T { public static int F() { var m = new System.Collections.Generic.Dictionary<int, int[]>(); var a = new int[1]; m.Add(1, a); m.TryAdd(2, a); m[2][0] = 6; return a[0] + m[1][0]; } }", 12 }
  ];

  [TestCaseSource(nameof(_sharedInCollections))]
  public void AnArrayInACollectionAliasedAndChanged_IsShared(string place, string source, int result) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty, place);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result), place);
    Assert.That(Emit(module), Does.Contain("Class ply_Arr"), place);
  }

  [TestCaseSource(nameof(_sharedInCollections))]
  [Category("EndToEnd")]
  public void AnArrayInACollectionAliasedAndChanged_RunsAsTheInterpreterComputes(string place, string source, int result)
    => Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), "WScript.Echo F()"), Is.EqualTo(new[] { result.ToString(System.Globalization.CultureInfo.InvariantCulture) }), place);

  /// <summary>A global whose initializer is the array of a global declared before it, changed through the second.</summary>
  private static IrModule GlobalOfGlobal() {
    var held = new IrGlobal("held", IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), I(2)));
    var other = new IrGlobal("other", IrType.Array(IrType.I32), new IrGlobalRef(held));
    return new IrModule("M", [
      Function("F", IrType.I32, [],
        new IrStore(new IrGlobalRef(other), I(0), I(7)),
        new IrReturn(new IrArrayLoad(new IrGlobalRef(held), I(0))))
    ], []) { Globals = [held, other] };
  }

  [Test]
  public void AGlobalInitializedWithAnotherGlobalsArray_IsShared() {
    var module = GlobalOfGlobal();
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(7));
  }

  [Test]
  [Category("EndToEnd")]
  public void AGlobalInitializedWithAnotherGlobalsArray_RunsAsTheInterpreterComputes()
    => Assert.That(RunLines(LegalizedEmit(GlobalOfGlobal()), "WScript.Echo F()"), Is.EqualTo(new[] { "7" }));

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  /// <summary>A local given an array by an assignment used as a value, then changed through it; and one declared with no value.</summary>
  private static IrModule BoundLocal() {
    var made = L("a", Ints);
    var bound = L("b", Ints);
    return new IrModule("M", [
      Function("F", IrType.I32, [],
        new IrDeclare(made, new IrNewArray(Ints, I(2))),
        new IrDeclare(bound, null),
        new IrStore(new IrBind(bound, R(made)), I(0), I(7)),
        new IrReturn(new IrBinary(IrBinaryOp.Add, new IrArrayLoad(R(made), I(0)), new IrArrayLoad(R(bound), I(0)))))
    ], []);
  }

  [Test]
  public void AnArrayGivenByAnAssignmentUsedAsAValue_IsShared() {
    var module = BoundLocal();
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(14));
    Assert.That(Emit(module), Does.Contain("Set b = ply_share(Null)"));
  }

  [Test]
  [Category("EndToEnd")]
  public void AnArrayGivenByAnAssignmentUsedAsAValue_RunsAsTheInterpreterComputes()
    => Assert.That(RunLines(LegalizedEmit(BoundLocal()), "WScript.Echo F()"), Is.EqualTo(new[] { "14" }));

  /// <summary>The optional of a shared array a call gives is the holder itself (#3434).</summary>
  [Test]
  public void TheOptionalOfASharedArray_IsItsHolder() {
    var parameter = L("p", Ints);
    var local = L("a", Ints);
    var module = new IrModule("M", [
      Function("Id", Ints, [parameter], new IrReturn(R(parameter))),
      Function("F", IrType.I32, [],
        new IrDeclare(local, new IrNewArray(Ints, I(2))),
        new IrStore(new IrCall("Id", Ints, [R(local)]), I(0), I(7)),
        new IrExprStmt(new IrSome(new IrCall("Id", Ints, [R(local)]))),
        new IrReturn(new IrArrayLoad(R(local), I(0))))
    ], []);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(7));
  }

  /// <summary>A structure and a task keep a copy of their own, so a shared array given to one is refused (#3434).</summary>
  [Test]
  public void ASharedArrayGivenToAStructureOrATask_IsRefusedByName() {
    var structure = ImportCSharpRaw("public struct S { public int[] A; public S(int[] a) { A = a; } } public static class T { public static int F() { var a = new int[2]; var b = a; b[1] = 1; var s = new S(a); a[0] = 7; return s.A[0]; } }");
    Assert.That(VBScriptEmitter.Check(structure).Select(problem => problem.Message), Has.Some.Contains("the shared array a assigned to the field A"));

    var (local, second, task) = (L("a", Ints), L("b", Ints), IrType.Async(Ints));
    var given = new IrModule("M", [
      Function("F", IrType.Async(IrType.I32), [],
        new IrDeclare(local, new IrNewArray(Ints, I(2))),
        new IrDeclare(second, R(local)),
        new IrStore(R(second), I(0), I(7)),
        new IrExprStmt(new IrArrayLength(new IrAwait(new IrAsync(IrAsyncOp.FromResult, task, [R(local)])))),
        new IrReturn(new IrArrayLoad(R(local), I(0))))
    ], []);
    Assert.That(VBScriptEmitter.Check(given).Select(problem => problem.Message), Has.Some.Contains("the shared array a assigned to the result of a task"));
  }

  /// <summary>Test design 3: arrays aliased but never changed, or changed but never aliased, and what <c>T.F()</c> returns.</summary>
  private static readonly object[] _native = [
    new object[] { "aliased, never changed", "public static class T { static int[] _g = new int[] { 1, 2 }; public static int F() { var b = _g; return b[0] + G(); } public static int G() { return _g[1]; } }", 3 },
    new object[] { "field aliased, never changed", "public sealed class Box { public int[] Items = new int[] { 4, 5 }; } public static class T { public static int F() { var box = new Box(); var b = box.Items; return b[0] + box.Items[1]; } }", 9 },
    new object[] { "changed, never aliased", "public static class T { public static int F() { var a = new int[2]; a[0] = 7; a[1]++; return a[0] + a[1]; } }", 8 },
    new object[] { "moved, then changed", "public static class T { public static int F() { var t = new int[3]; t[0] = 5; var a = t; a[1] = 2; return a[0] + a[1] + a.Length; } }", 10 }
  ];

  [TestCaseSource(nameof(_native))]
  public void AnArrayNotBothAliasedAndChanged_StaysAVBScriptArray(string place, string source, int result) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty, place);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result), place);
    Assert.That(Emit(module), Does.Not.Contain("ply_Arr").And.Not.Contain("ply_share"), place);
  }

  [TestCaseSource(nameof(_native))]
  [Category("EndToEnd")]
  public void AnArrayNotBothAliasedAndChanged_RunsAsTheInterpreterComputes(string place, string source, int result)
    => Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), "WScript.Echo F()"), Is.EqualTo(new[] { result.ToString(System.Globalization.CultureInfo.InvariantCulture) }), place);

  /// <summary>Test design 2: shared arrays copied where they cannot stay shared, and the copy each names.</summary>
  private static readonly object[] _refused = [
    new object[] { "public static class T { public static int F() { var a = new int[2]; var b = a; System.Action<int[]> w = p => { p[0] = 7; }; w(b); return a[0]; } }", "the shared array b passed to a function value" },
    new object[] { "public static class T { public static int F() { var a = new int[2]; var b = a; b[0] = 1; int[] c = null; c = a; System.Func<int> h = () => c[0]; return h(); } }", "the shared array a assigned to c" },
    new object[] { "public static class T { public static int F() { var a = new int[2]; var b = a; b[0] = 1; System.Func<int[]> g = () => a; return g()[0]; } }", "the array a assigned to b" },
    new object[] { "public static class T { public static int F() { System.Func<int[]> g = () => { var x = new int[1]; var y = x; y[0] = 3; return x; }; return g()[0]; } }", "the shared array x assigned to the result" },
    new object[] { "public static class T { static int[] _g = new int[2]; static int[] G() { return _g; } public static int F() { var b = _g; b[0] = 7; foreach (var x in S()) return x[0]; return 0; } static System.Collections.Generic.IEnumerable<int[]> S() { yield return G(); } }", "the shared array the result of G assigned to the sequence" },
    new object[] { "public static class T { public static int F(bool c) { var a = new int[2]; var b = a; b[0] = 1; var k = new int[2]; System.Func<int> g = () => k[0]; (c ? a : k)[0] = 5; return g(); } }", "the array k changed where a shared array may be" }
  ];

  [TestCaseSource(nameof(_refused))]
  public void ASharedArrayCopiedWhereItCannotStayShared_IsRefusedByName(string source, string copy) {
    var module = ImportCSharpRaw(source);
    var problems = VBScriptEmitter.Check(module);
    Assert.That(problems.Select(problem => problem.Code), Has.All.EqualTo(VBScriptEmitter.UnsupportedConstructCode));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains(copy));
  }

}
