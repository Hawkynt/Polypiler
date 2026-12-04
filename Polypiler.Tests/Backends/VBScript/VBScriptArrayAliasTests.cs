using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An array shared by two holders (#1772). The IR shares an array between two variables, but VBScript
/// copies it on assignment. So a copy any run could tell from sharing is refused with <c>PLY2650</c>,
/// naming the array and the copy. A copy no run can tell from sharing is still written. That covers
/// moving an array a block has just made, and a copy only indexed while its source does not change.
/// An array an expression makes is assigned as it is. The interpreter is the oracle, and cscript runs
/// what is written.
/// </summary>
[TestFixture]
public sealed class VBScriptArrayAliasTests {

  /// <summary>Methods whose copy of an array any run could tell from sharing, and the copy each names.</summary>
  private static readonly object[] _refused = [
    new object[] { "public static int F() { var a = new int[2]; var b = a; b[0] = 7; return a[0]; }", "the array a assigned to b" },
    new object[] { "public static int F() { var a = new int[0]; var b = a; return b.Length + a.Length; } public static void G(int[] a) { var b = a; b[0] = 1; }", "the array a assigned to b" },
    new object[] { "public static int F() { var a = new int[1]; var b = a; b[0] = 7; return a[0]; }", "the array a assigned to b" },
    new object[] { "public static int F() { var a = new int[2]; a[0] = 3; var b = a; var n = b[0]; b = new int[5]; b[0] = 9; return a[0] + n + b.Length; }", "the array a assigned to b" },
    new object[] { "public static int F() { var a = new int[2]; var b = new int[5]; b = a; b[0] = 7; return a[0] + b.Length; }", "the array a assigned to b" },
    new object[] { "static int[] _g = new int[2]; public static int F() { var b = _g; b[0] = 7; return _g[0]; }", "the array _g assigned to b" },
    new object[] { "static readonly int[] Table = { 1, 2 }; public static int F() { var b = Table; return b[0] + G(); } public static int G() { Table[0] = 7; return 0; }", "the array Table assigned to b" },
    new object[] { "public static int[] Id(int[] p) { return p; } public static int F() { var a = new int[2]; Id(a)[0] = 7; return a[0]; }", "the array p assigned to the result" },
    new object[] { "public static int[] Pick(bool c, int[] p, int[] q) { return c ? p : q; } public static int F() { var a = new int[2]; Pick(true, a, a)[0] = 7; return a[0]; }", "the array p assigned to the result" },
    new object[] { "public static int F(bool c) { var a = new int[2]; var x = new int[2]; var b = c ? a : x; b[0] = 7; return a[0]; }", "the array a assigned to b" },
    new object[] { "public static int F() { var a = new int[2]; System.Func<int> g = () => a[0]; var b = a; b[0] = 7; return g(); }", "the array a assigned to b" }
  ];

  [TestCaseSource(nameof(_refused))]
  public void ACopyARunCouldTellFromSharing_IsRefusedByName(string methods, string copy) {
    var module = ImportCSharp(methods);
    var problems = VBScriptEmitter.Check(module);
    Assert.That(problems.Select(problem => problem.Code), Has.All.EqualTo(VBScriptEmitter.UnsupportedConstructCode));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains(copy).And.Some.Contains("which VBScript would copy where the IR shares it"));
    Assert.That(() => Emit(module), Throws.ArgumentException.With.Message.Contains(copy));
  }

  /// <summary>A global whose initializer is the array of a global declared before it.</summary>
  [Test]
  public void AGlobalInitializedWithAnotherGlobalsArray_IsRefusedByName() {
    var held = new IrGlobal("held", IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), I(2)));
    var other = new IrGlobal("other", IrType.Array(IrType.I32), new IrGlobalRef(held));
    var module = new IrModule("M", [
      Function("F", IrType.I32, [],
        new IrStore(new IrGlobalRef(other), I(0), I(7)),
        new IrReturn(new IrArrayLoad(new IrGlobalRef(held), I(0))))
    ], []) { Globals = [held, other] };
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(7));
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array held assigned to other"));
  }

  /// <summary>A field of a class given an array another holder keeps.</summary>
  [Test]
  public void AnArrayStoredInAField_IsRefusedByName() {
    var module = ImportCSharpRaw("""
      public sealed class Box { public int[] Items = new int[0]; }
      public static class T {
        public static int F() { var a = new int[2]; var box = new Box(); box.Items = a; box.Items[0] = 7; return a[0]; }
      }
      """);
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array a assigned to the field Items"));
  }

  /// <summary>A local given the array a field of a class holds.</summary>
  [Test]
  public void AFieldsArrayGivenToALocal_IsRefusedByName() {
    var module = ImportCSharpRaw("""
      public sealed class Box { public int[] Items = new int[2]; }
      public static class T {
        public static int F() { var box = new Box(); var b = box.Items; b[0] = 7; return box.Items[0]; }
      }
      """);
    Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.Message), Has.Some.Contains("the array the field Items assigned to b"));
  }

  /// <summary>Methods whose copies no run can tell from sharing, and what <c>F()</c> returns.</summary>
  private static readonly object[] _written = [
    new object[] { "public static int F() { var a = new int[2]; a[0] = 7; return a[0]; }", 7 },
    new object[] { "public static int F() { var t = new int[3]; t[0] = 5; var a = t; a[1] = 2; return a[0] + a[1] + a.Length; }", 10 },
    new object[] { "public static int F() { var a = new int[2]; a[0] = 7; var b = a; return b[0] + b.Length; }", 9 },
    new object[] { "public static int F() { var a = new int[1]; a[0] = 4; for (var i = 0; i < 3; ++i) { var b = a; a = new int[1]; a[0] = b[0] + 1; } return a[0]; }", 7 },
    new object[] { "public static int F() { var a = new int[2]; System.Action g = () => { a[0] = 7; }; g(); return a[0]; }", 7 },
    new object[] { "public static int[] Make() { var a = new int[2]; a[1] = 3; return a; } public static int F() { var a = Make(); a[0] = 4; return a[0] + a[1]; }", 7 }
  ];

  [TestCaseSource(nameof(_written))]
  public void ACopyNoRunCanTellFromSharing_IsWritten(string methods, int result) {
    var module = ImportCSharp(methods);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result));
  }

  [TestCaseSource(nameof(_written))]
  [Category("EndToEnd")]
  public void ACopyNoRunCanTellFromSharing_RunsAsTheInterpreterComputes(string methods, int result) {
    var module = ImportCSharp(methods);
    Assert.That(RunLines(LegalizedEmit(module), "WScript.Echo F()"), Is.EqualTo(new[] { FormatExpected(IrInterpreter.Call(module, "F", [])) }));
  }

  /// <summary>An array made by an expression is assigned as it is, with no copy refused.</summary>
  [Test]
  public void AnArrayMadeByAnExpression_IsAssignedAsItIs() {
    var vbs = Emit(ImportCSharp("public static int F() { var a = new int[2]; a[0] = 7; return a[0]; }"));
    Assert.That(vbs, Does.Contain("a = ply_new_arr(2, 0)"));
  }

}
