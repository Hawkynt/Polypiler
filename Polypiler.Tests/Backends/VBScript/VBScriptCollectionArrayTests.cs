using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An array in a collection, and a field passed to an array parameter (#1784). VBScript copies an array
/// when a list or a map stores it and again when one gives it back. It also passes a field to a
/// <c>ByRef</c> parameter as a temporary. So where the IR shares the array and a run could tell, the
/// copy is refused with <c>PLY2650</c>, naming it. An array the collection only lends to be indexed or
/// measured is translated, and so is a field passed to a parameter the callee only reads. The
/// interpreter is the oracle, and cscript runs what is written.
/// </summary>
[TestFixture]
public sealed class VBScriptCollectionArrayTests {

  private const string Box = "public sealed class Box { public int[] Items = new int[2]; }";

  /// <summary>Classes and methods whose copy any run could tell from sharing, and the copy each names.</summary>
  private static readonly object[] _refused = [
    new object[] { "public static int F() { var l = new System.Collections.Generic.List<int[]>(); var a = new int[2]; l.Add(a); l[0][0] = 7; return a[0]; }", "the array a assigned to a collection" },
    new object[] { "public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); l[0][0] = 7; return l[0][0]; }", "an array of a collection changed" },
    new object[] { "public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); var b = l[0]; b[0] = 7; return l[0][0]; }", "an array of a collection assigned to b" },
    new object[] { "public static int F() { var m = new System.Collections.Generic.Dictionary<int, int[]>(); m[1] = new int[2]; m[1][0] = 7; return m[1][0]; }", "an array of a collection changed" },
    new object[] { "public static int[] G(System.Collections.Generic.List<int[]> l) { return l[0]; } public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); G(l)[0] = 7; return l[0][0]; }", "an array of a collection assigned to the result" },
    new object[] { "public static void W(int[] p) { p[0] = 7; } public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); W(l[0]); return l[0][0]; }", "an array of a collection passed to the parameter p of W" },
    new object[] { "public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); foreach (var x in l) x[0] = 7; return l[0][0]; }", "an array of a collection assigned to x" },
    new object[] { "public static int F() { var a = new int[2]; var l = new System.Collections.Generic.List<int[]> { a }; a[0] = 7; return l[0][0]; }", "the array a assigned to a collection" }
  ];

  [TestCaseSource(nameof(_refused))]
  public void ACopyARunCouldTellFromSharing_IsRefusedByName(string methods, string copy) {
    var module = ImportCSharp(methods);
    var problems = VBScriptEmitter.Check(module);
    Assert.That(problems.Select(problem => problem.Code), Has.All.EqualTo(VBScriptEmitter.UnsupportedConstructCode));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains(copy).And.Some.Contains("which VBScript would copy where the IR shares it"));
  }

  /// <summary>A field passed to an array parameter the callee writes: VBScript passes a temporary.</summary>
  [Test]
  public void AFieldPassedToAParameterTheCalleeWrites_IsRefusedByName() {
    var module = ImportCSharpRaw(Box + """
      public static class T {
        public static void W(int[] p) { p[0] = 7; }
        public static int F() { var box = new Box(); W(box.Items); return box.Items[0]; }
      }
      """);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(7));
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array the field Items passed to the parameter p of W"));
  }

  /// <summary>A field passed through a delegate: the callee is unknown, so it may write.</summary>
  [Test]
  public void AFieldPassedThroughADelegate_IsRefusedByName() {
    var module = ImportCSharpRaw(Box + """
      public static class T {
        public static int F() { var box = new Box(); System.Action<int[]> w = p => { p[0] = 7; }; w(box.Items); return box.Items[0]; }
      }
      """);
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array the field Items passed to a function value"));
  }

  /// <summary>Classes whose copy of an array any run could tell, through a method, a constructor or another holder.</summary>
  private static readonly object[] _refusedRaw = [
    new object[] { "public sealed class Box { public int[] Items = new int[2]; public void W(int[] p) { p[0] = 7; } } public static class T { public static int F() { var box = new Box(); box.W(box.Items); return box.Items[0]; } }", "the array the field Items passed to the parameter p of W" },
    new object[] { "public abstract class A { public abstract int W(int[] p); } public sealed class B : A { public override int W(int[] p) { p[0] = 7; return 0; } } public sealed class Box { public int[] Items = new int[2]; } public static class T { public static int F() { A a = new B(); var box = new Box(); a.W(box.Items); return box.Items[0]; } }", "the array the field Items passed to the parameter p of W" },
    new object[] { "public sealed class Box { public int[] Items = new int[2]; } public sealed class Taker { public Taker(int[] p) { p[0] = 7; } } public static class T { public static int F() { var box = new Box(); new Taker(box.Items); return box.Items[0]; } }", "the array the field Items passed to the parameter p of" },
    new object[] { "public sealed class Box { public int[] Items = new int[2]; } public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); var box = new Box(); box.Items = l[0]; box.Items[0] = 7; return l[0][0]; } }", "an array of a collection assigned to the field Items" },
    new object[] { "public static class T { public static int F(bool c) { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); l.Add(new int[2]); var b = c ? l[0] : l[1]; b[0] = 7; return l[0][0]; } }", "an array of a collection assigned to b" },
    new object[] { "public static class T { public static int F() { var m = new System.Collections.Generic.Dictionary<int, int[]>(); m[1] = new int[2]; foreach (var entry in m) entry.Value[0] = 7; return m[1][0]; } }", "which VBScript would copy where the IR shares it" },
    new object[] { "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[2]); System.Func<int[]> g = () => l[0]; g()[0] = 7; return l[0][0]; } }", "an array of a collection assigned to the result" },
    new object[] { "public abstract class A { public abstract int S(int[] p); } public class B : A { public override int S(int[] p) { return p.Length; } } public class C : A { public override int S(int[] p) { p[0] = 7; return 0; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static A Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); Pick(false).S(box.Items); return box.Items[0]; } }", "the array the field Items passed to the parameter p of S" },
    new object[] { "public interface I { int S(int[] p); } public class B : I { public int S(int[] p) { return p.Length; } } public class C : I { public int S(int[] p) { p[0] = 7; return 0; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static I Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); Pick(false).S(box.Items); return box.Items[0]; } }", "the array the field Items passed to the parameter p of S" }
  ];

  [TestCaseSource(nameof(_refusedRaw))]
  public void ACopyThroughAMethodOrAnotherHolder_IsRefusedByName(string source, string copy) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains(copy));
  }

  /// <summary>Classes whose field is passed to a method or a constructor that only reads it, and what <c>F()</c> returns.</summary>
  private static readonly object[] _writtenRaw = [
    new object[] { "public sealed class Box { public int[] Items = new int[2]; public int S(int[] p) { return p[0] + p.Length; } } public static class T { public static int F() { var box = new Box(); box.Items[0] = 4; return box.S(box.Items); } }", 6 },
    new object[] { "public abstract class A { public abstract int S(int[] p); } public sealed class B : A { public override int S(int[] p) { return p.Length; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static int F() { A a = new B(); var box = new Box(); return a.S(box.Items); } }", 3 },
    new object[] { "public sealed class Box { public int[] Items = new int[2]; } public sealed class Taker { public int N; public Taker(int[] p) { N = p[0] + p.Length; } } public static class T { public static int F() { var box = new Box(); box.Items[0] = 5; return new Taker(box.Items).N; } }", 7 },
    new object[] { "public static class T { public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[] { 2 }); System.Func<int> g = () => l[0][0]; return g(); } }", 2 },
    new object[] { "public abstract class A { public abstract int S(int[] p); } public class B : A { public override int S(int[] p) { return p.Length; } } public class C : A { public override int S(int[] p) { return p[0]; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static A Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); box.Items[0] = 4; return Pick(true).S(box.Items) + Pick(false).S(box.Items); } }", 7 },
    new object[] { "public interface I { int S(int[] p); } public class B : I { public int S(int[] p) { return p.Length; } } public class C : I { public int S(int[] p) { return p[0]; } } public sealed class Box { public int[] Items = new int[3]; } public static class T { public static I Pick(bool b) { if (b) return new B(); return new C(); } public static int F() { var box = new Box(); box.Items[0] = 4; return Pick(true).S(box.Items) + Pick(false).S(box.Items); } }", 7 }
  ];

  [TestCaseSource(nameof(_writtenRaw))]
  public void AFieldOnlyReadOrAnArrayOnlyIndexed_IsWritten(string source, int result) {
    var module = ImportCSharpRaw(source);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result));
  }

  [TestCaseSource(nameof(_writtenRaw))]
  [Category("EndToEnd")]
  public void AFieldOnlyReadOrAnArrayOnlyIndexed_RunsAsTheInterpreterComputes(string source, int result)
    => Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(source)), "WScript.Echo F()"), Is.EqualTo(new[] { result.ToString(System.Globalization.CultureInfo.InvariantCulture) }));

  /// <summary>An array of a collection handed to an operation that is neither indexing nor measuring it.</summary>
  [Test]
  public void AnArrayOfACollectionHandedToAnotherOperation_IsRefusedByName() {
    var module = ImportCSharp("public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[] { 4 }); return System.Array.IndexOf(l[0], 4); }");
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("an array of a collection assigned to another holder"));
  }

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  /// <summary>A function of a collection parameter that stores a fresh array kept by a local, then reads the local.</summary>
  private static IrModule Storing(IrType collectionType, System.Func<IrExpr, IrExpr, IrExpr> store) {
    var collection = L("c", collectionType);
    var kept = L("a", Ints);
    return new IrModule("M", [
      Function("F", IrType.I32, [collection],
        new IrDeclare(kept, new IrNewArray(Ints, I(2))),
        new IrExprStmt(store(R(collection), R(kept))),
        new IrReturn(new IrArrayLoad(R(kept), I(0))))
    ], []);
  }

  /// <summary>Every operation that stores an element refuses an array a local still holds.</summary>
  [Test]
  public void EveryStoringOperation_RefusesAnArrayALocalKeeps() {
    var list = IrType.List(Ints);
    var map = IrType.Map(IrType.I32, Ints, MapOrder.Insertion);
    var modules = new[] {
      Storing(list, (c, a) => new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [c, I(0), a])),
      Storing(list, (c, a) => new IrCollection(IrCollectionOp.ListSet, IrType.Void, [c, I(0), a])),
      Storing(map, (c, a) => new IrCollection(IrCollectionOp.MapAdd, IrType.Void, [c, I(1), a])),
      Storing(map, (c, a) => new IrCollection(IrCollectionOp.MapTryAdd, IrType.Bool, [c, I(1), a])),
      Storing(list, (c, a) => new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrCollection(IrCollectionOp.ListOf, list, [a]), a]))
    };
    foreach (var module in modules)
      Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array a assigned to a collection"));
  }

  /// <summary>A static method of a class given a field it changes.</summary>
  [Test]
  public void AFieldPassedToAStaticMethodThatChangesIt_IsRefusedByName() {
    var module = ImportCSharpRaw("public sealed class Box { public int[] Items = new int[2]; public static void W(int[] p) { p[0] = 7; } } public static class T { public static int F() { var box = new Box(); Box.W(box.Items); return box.Items[0]; } }");
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array the field Items passed to the parameter p of"));
  }

  /// <summary>Methods whose arrays no run can tell from copies, and what <c>F()</c> returns.</summary>
  private static readonly object[] _written = [
    new object[] { "public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[] { 3, 4 }); return l[0][0] + l[0].Length; }", 5 },
    new object[] { "public static int F() { var a = new int[2]; a[0] = 3; var l = new System.Collections.Generic.List<int[]>(); l.Add(a); var x = l[0]; return x[0] + x.Length; }", 5 },
    new object[] { "public static int F() { var m = new System.Collections.Generic.Dictionary<string, int[]>(); m[\"k\"] = new int[3]; m[\"k\"] = new int[4]; return m[\"k\"].Length; }", 4 },
    new object[] { "public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[] { 1 }); l.Add(new int[] { 2, 3 }); var s = 0; foreach (var x in l) s += x[0] * x.Length; return s; }", 5 },
    new object[] { "public static int S(int[] p) { return p[0] + p.Length; } public static int F() { var l = new System.Collections.Generic.List<int[]>(); l.Add(new int[] { 4, 0 }); return S(new int[] { 1 }) + l[0][0]; }", 6 }
  ];

  [TestCaseSource(nameof(_written))]
  public void ACopyNoRunCanTell_IsWritten(string methods, int result) {
    var module = ImportCSharp(methods);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result));
  }

  [TestCaseSource(nameof(_written))]
  [Category("EndToEnd")]
  public void ACopyNoRunCanTell_RunsAsTheInterpreterComputes(string methods, int result) {
    var module = ImportCSharp(methods);
    Assert.That(RunLines(LegalizedEmit(module), "WScript.Echo F()"), Is.EqualTo(new[] { FormatExpected(IrInterpreter.Call(module, "F", [])) }));
  }

  private const string ReadingCallee = """
    public static class T {
      public static int S(int[] p) { var n = 0; for (var i = 0; i < p.Length; ++i) n += p[i]; return n; }
      public static int F() { var box = new Box(); box.Items[0] = 4; box.Items[1] = 2; return S(box.Items); }
    }
    """;

  /// <summary>Test design 3: a field passed to a parameter the callee only reads.</summary>
  [Test]
  public void AFieldPassedToAParameterTheCalleeOnlyReads_IsWritten() {
    var module = ImportCSharpRaw(Box + ReadingCallee);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(6));
  }

  [Test]
  [Category("EndToEnd")]
  public void AFieldPassedToAParameterTheCalleeOnlyReads_RunsAsTheInterpreterComputes()
    => Assert.That(RunLines(LegalizedEmit(ImportCSharpRaw(Box + ReadingCallee)), "WScript.Echo F()"), Is.EqualTo(new[] { "6" }));

}
