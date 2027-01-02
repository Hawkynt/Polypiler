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

  /// <summary>The round keys of <c>block/darkcrypt-dfc.js</c> (#3161): a pair of the running halves, each round's list an element of the array handed back.</summary>
  private const string Rounds = """
    /** @param {uint32[]} x @param {uint32[]} y @returns {uint32[]} */
    function xor64(x, y) {
      /** @type {uint32[]} */
      const w = [(x[0] ^ y[0]) >>> 0, (x[1] ^ y[1]) >>> 0];
      return w;
    }
    /** @param {int32} k @returns {uint32[][][]} */
    function keysOf(k) {
      /** @type {uint32[][][]} */
      const keys = new Array(4);
      /** @type {uint32[]} */
      let left = [k, 1];
      /** @type {uint32[]} */
      let right = [2, k];
      for (let r = 0; r < 4; r++) {
        left = xor64(right, left);
        const t = left; left = right; right = t;
        /** @type {uint32[][]} */
        const pair = [left, right];
        keys[r] = pair;
      }
      return keys;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const keys = keysOf(k);
      let s = 0;
      for (let r = 0; r < 4; r++) { USE }
      return s;
    }
    """;

  private static string Round(string use) => Rounds.Replace("USE", use);

  /// <summary>Every row a list of the type gives, wherever the list went, is only read: the list holds copies.</summary>
  [Test]
  public void AListOfVariablesGivenToAnArray_WhoseRowsOfItsTypeAreOnlyRead_HoldsCopies() {
    var text = Emitted(Round("s = s * 7 + keys[r][0][0] + keys[r][1][1];"));
    // rustfmt 1.99.0 opens the vector on the line of the calls too wide for their arguments (#4092).
    Assert.That(text, Does.Contain("Some(Rc::new(RefCell::new(vec![\n            Some(left.clone()),\n            Some(right.clone()),\n        ])));"), text);
  }

  [TestCase("keys[r][1][0] = 5; s = s + keys[r][0][1];", TestName = "AListOfVariablesGivenToAnArray_WhoseRowIsWrittenElsewhere_IsRefused")]
  [TestCase("for (const row of keys[r]) s = s + row[0];", TestName = "AListOfVariablesGivenToAnArray_WhoseRowsAreWalked_IsRefused")]
  [TestCase("const last = keys[r].pop(); last[0] = 9; s = s + last[0];", TestName = "AListOfVariablesGivenToAnArray_WhoseRowIsTakenOffAndWritten_IsRefused")]
  [TestCase("const last = keys[r].pop(); const two = last; two[0] = 9; s = s + last[0];", TestName = "AListOfVariablesGivenToAnArray_WhoseRowIsTakenOffAndWrittenByAnotherName_IsRefused")]
  public void AListOfVariablesGivenToAnArray_WhoseRowsMayBeWritten_IsRefused(string use)
    => Assert.That(Problems(Round(use)), Has.Some.Contains(Refusal));

  /// <summary>A row taken off and only read; a variable of another function with the same name, `w` of xor64, is another one (#4830).</summary>
  [TestCase("const last = keys[r].pop(); s = s + last[0];", TestName = "AListOfVariablesGivenToAnArray_WhoseRowIsTakenOffAndRead_HoldsCopies")]
  [TestCase("const w = keys[r].pop(); s = s + w[0];", TestName = "AListOfVariablesGivenToAnArray_WhoseRowIsTakenOffUnderAnotherFunctionsName_HoldsCopies")]
  public void AListOfVariablesGivenToAnArray_WhoseRowIsOnlyRead_IsNotRefused(string use)
    => Assert.That(Problems(Round(use)), Is.Empty);

}
