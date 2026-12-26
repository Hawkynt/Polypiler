using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An array shared by two holders (#1772). The IR shares an array between two variables, but VBScript
/// copies it on assignment. A copy any run could tell from sharing is shared through a holder
/// (#1785, <see cref="VBScriptSharedArrayTests"/>), or refused with <c>PLY2650</c> where it is a
/// lambda's parameter, naming the array and the copy. A copy no run can tell from sharing is still written. That covers
/// moving an array a block has just made, and a copy only indexed while its source does not change.
/// An array an expression makes is assigned as it is. The interpreter is the oracle, and cscript runs
/// what is written.
/// </summary>
[TestFixture]
public sealed class VBScriptArrayAliasTests {

  /// <summary>Methods whose copy of an array any run could tell from sharing, and the copy each names.</summary>
  private static readonly object[] _refused = [
    new object[] { "static System.Collections.Generic.IEnumerable<int[]> S() { var a = new int[2]; yield return a; a[0] = 7; yield return a; } public static int F() { var n = 0; foreach (var x in S()) n += x[0]; return n; }", "the array a assigned to the sequence" }
  ];

  [TestCaseSource(nameof(_refused))]
  public void ACopyARunCouldTellFromSharing_IsRefusedByName(string methods, string copy) {
    var module = ImportCSharp(methods);
    var problems = VBScriptEmitter.Check(module);
    Assert.That(problems.Select(problem => problem.Code), Has.All.EqualTo(VBScriptEmitter.UnsupportedConstructCode));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains(copy).And.Some.Contains("which VBScript would copy where the IR shares it"));
    Assert.That(() => Emit(module), Throws.ArgumentException.With.Message.Contains(copy));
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
