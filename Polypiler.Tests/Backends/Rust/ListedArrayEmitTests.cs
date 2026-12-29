using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An array added to a list and written afterwards through its variable (#2497): the list holds the array the
/// variable names, so in Rust, whose list owns a vector of its own, the addition moves after the variable's last use
/// in the block and takes the vector as it is then. Where anything between could see the difference - a read of the
/// list, a way out of the block, a handler, a list the caller or a callee holds - the addition stays, and a copy
/// written afterwards is refused.
/// </summary>
[TestFixture]
public sealed class ListedArrayEmitTests {

  private static string Emitted(string body, string parameter = "n") {
    var module = JavaScriptFrontend.Import("rows.mjs", $$"""
      /** @param {{{(parameter == "n" ? "number" : "int32[][]")}}} {{parameter}} @returns {number} */
      function f({{parameter}}) {
        {{body}}
      }
      /** @param {number} n @returns {number} */
      export function g(n) { {{(parameter == "n" ? "return f(n);" : "/** @type {int32[][]} */ const rows = [new Int32Array(1)]; return f(rows) + n;")}} }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  private static string Refusal(string body, string parameter = "n") {
    var module = JavaScriptFrontend.Import("rows.mjs", $$"""
      /** @param {{{(parameter == "n" ? "number" : "int32[][]")}}} {{parameter}} @returns {number} */
      function f({{parameter}}) {
        {{body}}
      }
      /** @param {number} n @returns {number} */
      export function g(n) { {{(parameter == "n" ? "return f(n);" : "/** @type {int32[][]} */ const rows = [new Int32Array(1)]; return f(rows) + n;")}} }
      """).Module!;
    return string.Join("\n", RustCrates.Check(module).Select(diagnostic => diagnostic.Message));
  }

  private const string Written = "'an array a collection holds written afterwards through its variable'";

  private const string Rows = "/** @type {int32[][]} */ const rows = [];";
  private const string Row = "/** @type {int32[]} */ const cells = new Int32Array(3);";
  private const string Fill = "for (let c = 0; c < 3; ++c) cells[c] = r + c + n;";

  [Test]
  public void ARowFilledAfterItIsAdded_IsAddedAfterTheWrites() {
    var text = Emitted($"{Rows} for (let r = 0; r < 3; ++r) {{ {Row} rows.push(cells); {Fill} }} return rows[2][1];");
    Assert.That(text, Does.Contain("    }\n        rows.push(cells);\n    }"));
  }

  [Test]
  public void ARowAddedAfterItIsFilled_IsMovedAsItIs() {
    var text = Emitted($"{Rows} for (let r = 0; r < 3; ++r) {{ {Row} {Fill} rows.push(cells); }} return rows[2][1];");
    Assert.That(text, Does.Contain("rows.push(cells);"));
  }

  [TestCase("if (n > 5) break;", TestName = "ARowAddedBeforeABreak_StaysAndIsRefused")]
  [TestCase("if (n > 5) return 0;", TestName = "ARowAddedBeforeAReturn_StaysAndIsRefused")]
  [TestCase("if (rows.length > 5) n = 0;", TestName = "ARowAddedBeforeAReadOfTheList_StaysAndIsRefused")]
  public void ARowWithSomethingBetween_StaysAndIsRefused(string between)
    => Assert.That(Refusal($"{Rows} for (let r = 0; r < 3; ++r) {{ {Row} rows.push(cells); {between} {Fill} }} return rows.length;"), Does.Contain(Written));

  [Test]
  public void ARowOnlyReadAfterItIsAdded_IsCopied() {
    var text = Emitted($"{Rows} for (let r = 0; r < 3; ++r) {{ {Row} {Fill} rows.push(cells); if (rows.length > 5) break; n += cells[0]; }} return rows.length + n;");
    Assert.That(text, Does.Contain("rows.push(cells.clone());"));
  }

  [Test]
  public void ARowAddedInAFunctionWithAHandler_StaysAndIsRefused()
    => Assert.That(Refusal($"{Rows} try {{ for (let r = 0; r < 3; ++r) {{ {Row} rows.push(cells); {Fill} }} }} finally {{ n = 0; }} return rows.length;"), Does.Contain(Written));

  [Test]
  public void ARowDeclaredOutsideTheBlock_StaysAndIsRefused()
    => Assert.That(Refusal($"{Rows} {Row} const r = 1; {{ rows.push(cells); {Fill} }} return rows.length + cells[0];"), Does.Contain(Written));

  [Test]
  public void ARowReassignedRightAfter_IsMoved() {
    // The variable is given another array before anything reads it again: the push is its last read, which moves (#2625).
    var text = Emitted($"{Rows} for (let r = 0; r < 3; ++r) {{ /** @type {{int32[]}} */ let cells = new Int32Array(3); rows.push(cells); cells = new Int32Array(3); {Fill} }} return rows.length;");
    Assert.That(text, Does.Contain("rows.push(cells);"));
  }

  [Test]
  public void ARowOfAListTheFunctionIsGiven_StaysAndIsRefused()
    => Assert.That(Refusal("for (let r = 0; r < 3; ++r) { /** @type {int32[]} */ const cells = new Int32Array(3); rows.push(cells); cells[0] = r; } return rows.length;", "rows"), Does.Contain(Written));

  /// <summary>Another variable of the name and type written in a later block is another array (#2497): the row is added as it is.</summary>
  [Test]
  public void ARowAdded_AndAnotherOfItsNameWrittenLater_IsAdded() {
    var text = Emitted("for (let r = 0; r < 3; ++r) { /** @type {int32[]} */ const cells = new Int32Array(3); cells[0] = r; rows.push(cells); } "
      + "let s = 0; for (let r = 0; r < 2; ++r) { /** @type {int32[]} */ const cells = new Int32Array(3); cells[1] = r; s += cells[1]; } return rows.length + s;", "rows");
    Assert.That(text, Does.Contain(".push(cells"));
  }

  [Test]
  public void ARowOfAListGivenAway_StaysAndIsRefused() {
    var module = JavaScriptFrontend.Import("given.mjs", """
      /** @param {int32[][]} l @returns {number} */
      function size(l) { return l.length; }
      /** @param {number} n @returns {number} */
      export function f(n) {
        /** @type {int32[][]} */ const rows = [];
        for (let r = 0; r < 3; ++r) { /** @type {int32[]} */ const cells = new Int32Array(3); rows.push(cells); cells[0] = n; }
        return size(rows);
      }
      """).Module!;
    Assert.That(RustCrates.Check(module).Select(diagnostic => diagnostic.Message), Has.Some.Contain(Written));
  }

  /// <summary>A list another place holds may be read through that place: the addition to it stays where it stands (#2852).</summary>
  [Test]
  public void ARowAddedToAListAnotherVariableHolds_StaysAndIsCopied() {
    var text = Emitted($"{Rows} const p = rows; {Row} p.push(cells); const count = rows.length; return cells[0] + count;");
    Assert.That(text.IndexOf("push(cells.clone());", System.StringComparison.Ordinal), Is.InRange(0, text.IndexOf("cells[0]", System.StringComparison.Ordinal)), text);
  }

}
