using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An import gives a module or the reasons there is none, never both (#2795): a module beside an error had functions the
/// interpreter failed on with a <c>NullReferenceException</c>, also those that were imported fine, and a test that took it
/// compared the targets with a broken oracle.
/// </summary>
[TestFixture]
public sealed class JavaScriptImportContractTests {

  private const string Clear = "/** @param {number[]} a */\nfunction clear(a) { for (let i = 0; i < a.length; i++) a[i] = 0; }\n";
  private const string ByIndex = "/** @param {number} n @returns {number} */\nexport function byIndex(n) { const rows = [[n, 1], [n, 2]]; for (let i = 0; i < rows.length; i++) clear(rows[i]); return rows[0][0] + rows[1][1]; }\n";
  private const string Mixed = "/** @param {number} n @returns {number} */\nexport function empty(n) { /** @type {number[][]} */ const rows = []; for (const r of rows) clear(r); return rows.length + n; }\n";

  /// <summary>One function refused beside others, and the only one: the errors, and nothing to run.</summary>
  [TestCase(Clear + ByIndex + Mixed, "PLY1102")]
  [TestCase(Clear + Mixed, "PLY1102")]
  [TestCase("export function f() { return new Proxy({}, {}); }", "PLY1102")]
  public void ARefusedFunction_LeavesNoModule(string source, string code) {
    var result = JavaScriptFrontend.Import("rows.mjs", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code));
      Assert.That(result.Caveats, Is.Empty);
      Assert.That(result.Explanations, Is.Empty);
    });
  }

  /// <summary>Without the refused function the module has no error, and its function computes what node does.</summary>
  [Test]
  public void ASourceWithoutAnError_GivesAModuleThatRuns() {
    var result = JavaScriptFrontend.Import("rows.mjs", Clear + ByIndex);
    Assert.Multiple(() => {
      Assert.That(result.Diagnostics, Is.Empty);
      Assert.That(IrInterpreter.Call(result.Module!, "byIndex", [5.0]), Is.EqualTo(0.0));
    });
  }

  /// <summary>A caveat is no error: it stands beside the module.</summary>
  [Test]
  public void ACaveat_StandsBesideTheModule() {
    var result = JavaScriptFrontend.Import("mask.mjs", "export function low(n) { return n & 255; }");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Not.Null);
      Assert.That(result.Diagnostics, Is.Empty);
      Assert.That(result.Caveats.Select(caveat => caveat.Id), Is.EqualTo(new[] { JavaScriptFrontend.IntegerParameter }));
    });
  }

}
