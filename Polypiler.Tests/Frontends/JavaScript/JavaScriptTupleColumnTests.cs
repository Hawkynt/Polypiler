using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The columns of a table of tuples of constants (#4160, compression/brotli-dictionary.data.js's
/// <c>TRANSFORMS.map(t => t[0])</c>): map makes the Array of the position's values in the rows' order (ECMA-262 §23.1.3.21), which is
/// that position's constants. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTupleColumnTests {

  private const string Source = """
    const TRANSFORMS = [["", 0, ""], ["", 0, " "], [" ", 3, " "], ["-", -1, ""]];
    const PREFIXES = TRANSFORMS.map(t => t[0]);
    const TYPES = TRANSFORMS.map(t => t[1]);
    const SUFFIXES = TRANSFORMS.map((t) => { return t[2]; });
    /** @param {int32} i @returns {int32} */
    export function run(i) { return PREFIXES[i].length + TYPES[i]; }
    /** @param {int32} i @returns {int32} */
    export function suffix(i) { return SUFFIXES[i].length * 10 + TRANSFORMS.length; }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("columns.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence: a column of strings and one of integers, a negated number, an arrow with a block, the first
  /// and the last row, and the table's length beside its columns.
  /// </summary>
  [TestCase("run", 0, 0, TestName = "TheColumns_OfTheFirstRow")]
  [TestCase("run", 2, 4, TestName = "TheColumns_OfARowWithAPrefixAndAType")]
  [TestCase("run", 3, 0, TestName = "TheColumns_OfTheLastRowWithANegatedNumber")]
  [TestCase("suffix", 1, 14, TestName = "TheColumnOfAnArrowWithABlock_BesideTheLength")]
  [TestCase("suffix", 3, 4, TestName = "TheColumnOfAnArrowWithABlock_OfAnEmptyString")]
  public void AColumnOfATable(string function, int i, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [i])), Is.EqualTo(expected), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method(function).Invoke(null, [i])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// A column of a value that is no constant, an arrow of two parameters, a position the rows lack and one that is no constant make no
  /// table of constants: the rows stay Arrays of elements of two kinds, whose column holds what node's does (#4159).
  /// </summary>
  [TestCase("const T = [['a', k], ['b', 2]]; const c = T.map(t => t[1]); return typeof c[0] + c[0];", "number0", "number1", "number2", TestName = "AColumnOfAValueThatIsNoConstant")]
  [TestCase("const T = [['a', 1], ['b', 2]]; const c = T.map((t, i) => t[1]); return typeof c[0] + c[0];", "number1", "number1", "number1", TestName = "AColumnOfAnArrowOfTwoParameters")]
  [TestCase("const T = [['a', 1], ['b', 2]]; const c = T.map(t => t[2]); return typeof c[0] + c[0];", "undefinedundefined", "undefinedundefined", "undefinedundefined", TestName = "AColumnOfAPositionTheRowsLack")]
  [TestCase("const T = [['a', 1], ['b', 2]]; const c = T.map(t => t[k]); return typeof c[0] + c[0];", "stringa", "number1", "undefinedundefined", TestName = "AColumnOfAPositionThatIsNoConstant")]
  public void AColumnThatIsNoTableOfConstants_HoldsTheRowsValues(string body, string first, string second, string third) {
    var imported = JavaScriptFrontend.Import("variants.mjs", $$"""
      /** @param {int32} k @returns {string} */
      export function run(k) { {{body}} }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(imported.Module!.Types.OfType<IrClassType>().Select(type => type.Name), Does.Not.Contain("TRow"));
    Assert.That(Enumerable.Range(0, 3).Select(k => IrInterpreter.Call(imported.Module, "run", [k])), Is.EqualTo(new[] { first, second, third }));
  }

}
