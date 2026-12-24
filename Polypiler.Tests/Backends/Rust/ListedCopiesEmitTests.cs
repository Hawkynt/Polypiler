using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A list made of arrays a field or a variable still holds holds copies of them: a write of one of its rows would miss
/// the array the other place holds, so such a list is refused unless its rows are only read (#2614, block/blowfish.js).
/// </summary>
[TestFixture]
public sealed class ListedCopiesEmitTests {

  private const string Refusal = "a list of arrays other places hold, whose rows are written";

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("boxes.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("boxes.mjs", source).Module!).Select(problem => problem.Message)];

  private const string Boxes = """
    class B {
      constructor() {
        /** @type {uint32[]} */
        this.a = [1, 2, 3, 4];
        /** @type {uint32[]} */
        this.b = [5, 6, 7, 8];
      }
      /** @param {uint32[][]} rows */
      touch(rows) { rows[0][1] = 9; }
      /** @param {int32} k @returns {uint32} */
      run(k) {
        BODY
        return (this.a[1] + this.b[2]) >>> 0;
      }
    }
    /** @param {int32} k @returns {uint32} */
    export function run(k) { return new B().run(k); }
    """;

  private static string Box(string body) => Boxes.Replace("BODY", body);

  [TestCase("const boxes = [this.a, this.b]; this.b = [0, 0, 0, 0]; for (let n = 0; n < boxes.length; n++) { const box = boxes[n]; box[1] = k; }", TestName = "AListOfFieldArrays_WrittenThroughAVariableOfItsRowAfterAFieldIsStored_IsRefused")]
  [TestCase("const boxes = [this.a, this.b]; boxes[k & 1][2] = 7;", TestName = "AListOfFieldArrays_WhoseRowIsWritten_IsRefused")]
  [TestCase("const boxes = [this.a, this.b]; boxes[0][3]++;", TestName = "AListOfFieldArrays_WhoseRowIsStepped_IsRefused")]
  [TestCase("const boxes = [this.a, this.b]; this.touch(boxes);", TestName = "AListOfFieldArrays_HandedToAMethodThatWritesARow_IsRefused")]
  [TestCase("this.touch([this.a, this.b]);", TestName = "AListOfFieldArraysNoVariableHolds_WhoseRowsAreWritten_IsRefused")]
  public void AListOfCopies_WhoseRowsAreWritten_IsRefused(string body)
    => Assert.That(Problems(Box(body)), Has.Some.Contains(Refusal));

  [Test]
  public void AListOfFieldArrays_WhoseRowsAreOnlyRead_HoldsCopies() {
    var text = Emitted(Box("const boxes = [this.a, this.b]; if (boxes[k & 1][0] > 9) return 0;"));
    Assert.That(text, Does.Contain("vec![").And.Contain(".clone()"), text);
  }

  private const string Locals = """
    /** @param {int32} k @returns {uint32} */
    export function run(k) {
      /** @type {uint32[]} */
      const a = [1, 2, 3, 4];
      BODY
    }
    """;

  /// <summary>A variable read again after the list is made keeps an array the list's copy would part from.</summary>
  [Test]
  public void AListOfAVariableReadAgain_WhoseRowIsWritten_IsRefused()
    => Assert.That(Problems(Locals.Replace("BODY", "const l = [a]; l[0][2] = k; return a[0];")), Has.Some.Contains(Refusal));

  /// <summary>A variable read for the last time gives the list its own vector: a write of the row is a write of the array.</summary>
  [Test]
  public void AListOfAVariableReadForTheLastTime_WhoseRowIsWritten_TakesItsVector() {
    var text = Emitted(Locals.Replace("BODY", "const l = [a]; l[0][2] = k; return l[0][0];"));
    Assert.That(text, Does.Contain("vec![a]"), text);
  }

}
