using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// <c>slice</c> of an Array whose elements are no numbers (#2636) - <c>this.standardGrid[r].slice()</c> of <c>classical/bifid.js</c> -
/// copies it through a list, as one of BigInts is: the IR makes views of numbers only. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptReferenceArraySliceTests {

  private const string Sliced = """
    /** @param {number} n @returns {string} */
    export function f(n) {
      const rows = [['A', 'B', 'C'], ['D', 'E', 'F'], []];
      const copy = [];
      for (let r = 0; r < rows.length; r++) copy.push(rows[r].slice());
      copy[0][0] = 'Z';
      const tail = rows[1].slice(1);
      const last = rows[1].slice(-1);
      const flags = [true, false, n > 1];
      const kept = flags.slice(1);
      kept[0] = true;
      return rows[0][0] + copy[0][0] + copy[2].length + tail.join('') + last.join('') + (flags[1] ? 'T' : 'F') + (kept[0] ? 'T' : 'F') + (kept[1] ? 'T' : 'F');
    }
    """;

  /// <summary>
  /// Happy path (rows of strings copied and the copy written), boundaries (an empty row, slice(1), slice(-1)) and the equivalence
  /// class of booleans; node's text.
  /// </summary>
  [TestCase(0.0, "AZ0EFFFTF")]
  [TestCase(2.0, "AZ0EFFFTT")]
  public void SliceOfAnArrayOfReferences_Copies(double n, string node) {
    var imported = JavaScriptFrontend.Import("sliced.mjs", Sliced, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(imported.Module!, "f", [n]), Is.EqualTo(node));
    Assert.That(compiled.Method("f").Invoke(null, [n]), Is.EqualTo(node));
  }

  /// <summary>Error path: fill of a part of an Array of strings is refused by name, not left to the verifier.</summary>
  [Test]
  public void FillOfAPartOfAnArrayOfStrings_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("sliced.mjs", "/** @returns {number} */ export function f() { const a = ['x', 'y', 'z']; a.fill('w', 1); return a.length; }", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("fill on string[]"));
}
