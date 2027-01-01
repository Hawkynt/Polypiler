using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An array a constructor or a method keeps in a field, <c>this.data = data</c>, is copied into the field's vector; .NET
/// shares it with the caller's variable. Where a caller still names the array after the call and one side writes it, the
/// copy would part the two, so it is refused (#2631); where the caller declared the array and goes on through the object's field, the uses after go through the field (#2838, compression/repair.js); where the caller gives the array away, or
/// nobody writes it after, the copy computes the same.
/// </summary>
[TestFixture]
public sealed class KeptArrayEmitTests {

  private const string Holder = """
    class Holder {
      /** @param {int32[]} data */
      constructor(data) { /** @type {int32[]} */ this.data = data; }
      /** @param {int32} i @returns {int32} */
      at(i) { return this.data[i & 3]; }
    }
    """;

  private const string Poker = """
    class Poker {
      /** @param {int32[]} data */
      constructor(data) { /** @type {int32[]} */ this.cells = data; }
      /** @param {int32} v */
      poke(v) { this.cells[0] = v; }
      /** @param {int32[]} data */
      keep(data) { this.cells = data; }
      /** @param {int32} v */
      pokeThrough(v) { const c = this.cells; c[1] = v; }
    }
    /** @param {int32[]} given @returns {Holder} */
    function wrap(given) { return new Holder(given); }
    /** @param {int32[]} given @param {int32} n @returns {Holder} */
    function deep(given, n) { if (n > 0) return deep(given, n - 1); return new Holder(given); }
    /** @param {int32[]} target */
    function zero(target) { target[0] = 0; }
    /** @returns {int32[]} */
    function fresh() { return [5, 6, 7, 8]; }
    class Pair {
      constructor() { /** @type {int32[]} */ this.left = [1, 2, 3, 4]; }
    }
    """;

  private static string[] Problems(string body)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("kept.mjs", Holder + Poker + body).Module!).Select(problem => problem.Message)];

  private const string Refusal = "'an array a field keeps that its caller writes after'";

  [TestCase("let h = new Holder(data);\n  data[2] = 40;\n  if (k > 9) h = new Holder([1, 2, 3, 4]);\n  return h.at(2);", TestName = "TheCallerWritesTheArrayAfterAndAssignsTheObjectAgain_IsRefused")]
  [TestCase("const p = new Poker(data);\n  p.poke(k);\n  return data[0];", TestName = "TheObjectWritesTheFieldAndTheCallerReadsAfter_IsRefused")]
  [TestCase("let s = 0;\n  for (let r = 0; r < 2; r++) { data[r] = k; const h = new Holder(data); s += h.at(r); }\n  return s;", TestName = "AWriteInTheLoopAroundTheCall_IsRefused")]
  [TestCase("const h = wrap(data);\n  data[2] = 40;\n  return h.at(2);", TestName = "TheCallerOfAFunctionThatHandsTheArrayOnWritesItAfter_IsRefused")]
  [TestCase("const p = new Poker([1, 2, 3, 4]);\n  p.keep(data);\n  data[0] = k;\n  return p.cells[0];", TestName = "TheCallerOfAMethodThatKeepsTheArrayWritesItAfter_IsRefused")]
  [TestCase("const pair = new Pair();\n  const p = new Poker(pair.left);\n  p.poke(k);\n  return pair.left[0];", TestName = "AFieldOfAnotherObjectTheObjectWrites_IsRefused")]
  [TestCase("const p = new Poker(data);\n  p.pokeThrough(k);\n  return data[1];", TestName = "TheObjectWritesTheFieldThroughAVariableAndTheCallerReadsAfter_IsRefused")]
  [TestCase("const h = new Holder(k > 0 ? data : fresh());\n  data[2] = 40;\n  return h.at(2);", TestName = "AChoiceOfTheArrayTheCallerWritesAfter_IsRefused")]
  public void ACallerThatNamesTheArrayAfter_WhileASideWritesIt_IsRefused(string tail)
    => Assert.That(Problems(Body(tail)), Has.Some.Contain(Refusal));

  [TestCase("const h = new Holder([k, 2, 3, 4]);\n  return h.at(0);", TestName = "ANewArray_IsCopied")]
  [TestCase("const h = new Holder(data);\n  return h.at(2);", TestName = "AnArrayGivenAtItsLastUse_IsCopied")]
  [TestCase("const h = new Holder(data);\n  return h.at(2) + data[1];", TestName = "AnArrayNobodyWritesAfter_IsCopied")]
  [TestCase("const h = new Holder(fresh());\n  return h.at(1) + data[1];", TestName = "TheResultOfACall_IsCopied")]
  [TestCase("const h = new Holder(k > 0 ? [k, 1, 2, 3] : fresh());\n  return h.at(1) + data[1];", TestName = "AChoiceOfNewArrays_IsCopied")]
  [TestCase("const h = wrap(data);\n  return h.at(2);", TestName = "AnArrayAFunctionHandsOnAtItsLastUse_IsCopied")]
  [TestCase("const h = deep(data, 2);\n  return h.at(2);", TestName = "AnArrayAFunctionHandsToItselfAtItsLastUse_IsCopied")]
  [TestCase("const pair = new Pair();\n  const h = new Holder(pair.left);\n  return h.at(2) + pair.left[1];", TestName = "AFieldOfAnotherObjectNobodyWrites_IsCopied")]
  [TestCase("const t = new Int32Array([k, 2, 3, 4]);\n  const h = new Holder(t.slice(0, 4));\n  t[2] = 40;\n  return h.at(2) + t[2];", TestName = "ASliceOfATypedArrayTheCallerWritesAfter_IsCopied")]
  [TestCase("const h = new Holder(data.slice(0, 4));\n  data[2] = 40;\n  return h.at(2) + data[2];", TestName = "ASliceTheCallerWritesTheArrayAfter_IsCopied")]
  [TestCase("const h = new Holder(data.slice(1));\n  data[2] = 40;\n  return h.at(2) + data[2];", TestName = "ASliceFromAPosition_IsCopied")]
  [TestCase("const h = new Holder(k > 0 ? data.slice(0, 4) : fresh());\n  data[2] = 40;\n  return h.at(2);", TestName = "AChoiceOfASliceAndANewArray_IsCopied")]
  [TestCase("const h = new Holder(data);\n  const c = data.slice(1, 3);\n  return h.at(2) + c[0];", TestName = "ASliceTakenAfter_WritesNothing_IsCopied")]
  public void ACallerThatGivesTheArrayAway_OrWritesItBeforeOnly_IsNotRefused(string tail)
    => Assert.That(Problems(Body(tail)), Has.None.Contain(Refusal));

  /// <summary>
  /// An array a constructor keeps, used by the caller after the construction (#2838, compression/repair.js): the uses go
  /// through the field, so there is one array again, and nothing is refused.
  /// </summary>
  [TestCase("const h = new Holder(data);\n  data[2] = 40;\n  return h.at(2);", TestName = "TheCallerWritesTheArrayAfter_IsForwarded")]
  [TestCase("const h = new Holder(data);\n  for (let i = 0; i < 4; i++) data[i] = (data[i] + k) | 0;\n  return h.at(2);", TestName = "TheCallerStepsTheArrayAfter_IsForwarded")]
  [TestCase("const h = new Holder(data);\n  data.fill(k);\n  return h.at(2);", TestName = "TheCallerFillsTheArrayAfter_IsForwarded")]
  [TestCase("const h = new Holder(data);\n  zero(data);\n  return h.at(0);", TestName = "TheCallerHandsTheArrayToAFunctionThatWritesItAfter_IsForwarded")]
  [TestCase("const h = new Holder(data);\n  if (k > 0) { data[1] = k; }\n  return h.at(1) + data[1];", TestName = "TheCallerWritesTheArrayInABlockAfter_IsForwarded")]
  public void ACallerThatUsesTheArrayAfter_ThroughTheField_IsNotRefused(string tail)
    => Assert.That(Problems(Body(tail)), Has.None.Contain(Refusal));

  /// <summary>
  /// An element of a local list of arrays handed to a constructor that keeps it (#3807, asymmetric/sike.js's
  /// <c>ladder3pt(pk[0], ..)</c>): the list's arrays nobody writes after stay alike with the field's copy; a write of one of
  /// them after the call, through the list or a variable, or the list handed on, keeps the refusal.
  /// </summary>
  [TestCase("const h = new Holder(rows[0]);\n  return h.at(1) + rows[0][1] + rows[1][0];", false, TestName = "AnElementOfAListNobodyWritesAfter_IsCopied")]
  [TestCase("const h = new Holder(rows[k & 1]);\n  return h.at(1) + rows[1][1];", false, TestName = "AnElementAtAVariableIndex_IsCopied")]
  [TestCase("rows[0][2] = k;\n  const h = new Holder(rows[0]);\n  return h.at(2) + rows[0][1];", false, TestName = "AnElementWrittenBeforeTheCallOnly_IsCopied")]
  [TestCase("const h = wrap(rows[0]);\n  return h.at(1) + rows[0][1];", false, TestName = "AnElementAFunctionHandsOn_IsCopied")]
  [TestCase("const h = new Holder(rows[0]);\n  rows[0][1] = k;\n  return h.at(1);", true, TestName = "AnElementWrittenAfter_IsRefused")]
  [TestCase("const h = new Holder(rows[0]);\n  const r = rows[0];\n  r[2] = k;\n  return h.at(2);", true, TestName = "AnElementWrittenAfterThroughAVariable_IsRefused")]
  [TestCase("const h = new Holder(rows[0]);\n  zero(rows[1]);\n  return h.at(0);", true, TestName = "AnElementAFunctionWritesAfter_IsRefused")]
  [TestCase("const h = new Holder(rows[0]);\n  zeroAll(rows);\n  return h.at(0);", true, TestName = "TheListHandedOnAfter_IsRefused")]
  public void AnElementOfALocalList(string tail, bool refused) {
    var problems = Problems("""

      /** @param {int32[][]} list */
      function zeroAll(list) { list[0][0] = 0; }
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[][]} */
        const rows = [fresh(), fresh()];

      """ + "  " + tail + "\n}\n");
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  [Test]
  public void AnElementOfAListParameter_IsRefused()
    => Assert.That(Problems("""

      /** @param {int32[][]} rows @param {int32} k @returns {int32} */
      export function run(rows, k) {
        const h = new Holder(rows[0]);
        rows[0][1] = k;
        return h.at(1);
      }
      """), Has.Some.Contain(Refusal));

  private const string Parts = """
    class Parts {
      /** @param {int32[]} k1 @param {int32[]} k2 @param {int32[]} k3 */
      constructor(k1, k2, k3) { /** @type {int32[]} */ this.k1 = k1; /** @type {int32[]} */ this.k2 = k2; /** @type {int32[]} */ this.k3 = k3; }
      /** @param {int32} i @returns {int32} */
      at(i) { return (this.k1[i & 1] * 10000 + this.k2[i & 1] * 100 + this.k3[i & 1]) | 0; }
    }
    /** @param {int32} k @returns {int32[]} */
    function part(k) { return [k, 2]; }

    """;

  /// <summary>Functions that write a part and that give one to a second field; each only in the files that call it, as a write anywhere may refuse a shared part.</summary>
  private const string Put = "/** @param {Parts} p */\nfunction put(p) { p.k1[1] = 50; }\n";

  private const string Share = "/** @param {Parts} p */\nfunction share(p) { p.k2 = p.k1; }\n";

  /// <summary>The object that splits a key into parts, or keeps one key as all three; only in the files that use it, as it alone may refuse a written part.</summary>
  private const string Mode = """
    class Mode {
      constructor() { /** @type {Parts|null} */ this._parts = null; }
      /** @param {int32[]} key */
      set key(key) { if (key.length === 6) this._parts = new Parts(key.slice(0, 2), key.slice(2, 4), key.slice(4, 6)); else this._parts = new Parts(key, key, key); }
      /** @returns {int32} */
      Result() { const k1 = this._parts.k1; const k2 = this._parts.k2; const k3 = this._parts.k3; return (k1[0] * 10000 + k2[0] * 100 + k3[0]) | 0; }
    }

    """;

  /// <summary>
  /// The three key parts of modes/ede.js and modes/eee.js (#3747): split by a setter and read by variables, in a file nobody
  /// calls, with one caller and with several; one part given to a second field, <c>keyParts.k3 = k1Part</c>, where nobody writes
  /// it after, or only before. Nothing is refused.
  /// </summary>
  [TestCase("", TestName = "KeyParts_OfAFileWithoutACaller_AreNotRefused")]
  [TestCase("const m = new Mode();\n  m.key = [k, 2, 3, 4, 5, 6];\n  return m.Result();", TestName = "KeyParts_OfOneCaller_AreNotRefused")]
  [TestCase("const m = new Mode();\n  m.key = [k, 2, 3, 4, 5, 6];\n  const o = new Mode();\n  o.key = [k, 9];\n  return (m.Result() + o.Result()) | 0;", TestName = "KeyParts_OfSeveralCallers_AreNotRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  p.k3 = a;\n  return p.at(1);", TestName = "APartGivenToASecondField_IsNotRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  a[1] = 50;\n  p.k3 = a;\n  return p.at(1);", TestName = "APartWrittenBeforeASecondFieldTakesIt_IsNotRefused")]
  public void KeyPartsNobodyWritesAfter_AreNotRefused(string tail)
    => Assert.That(PartsProblems(tail), Is.Empty);

  /// <summary>
  /// Error paths of the key parts (#3747): a caller, the only one or one of several, that writes the key it gave, and a part two
  /// fields keep that is written after - by the variable, a second variable, on one path or by the first field. Each place has a
  /// vector of its own, which the write would not reach; it is refused by name.
  /// </summary>
  [TestCase("const m = new Mode();\n  const key = part(k);\n  m.key = key;\n  key[0] = 77;\n  return m.Result();", TestName = "TheOnlyCallerWritesTheKeyAfter_IsRefused")]
  [TestCase("const o = new Mode();\n  o.key = [1, k];\n  const m = new Mode();\n  const key = part(k);\n  m.key = key;\n  key[1] = 77;\n  return (m.Result() + o.Result()) | 0;", TestName = "OneOfSeveralCallersWritesTheKeyAfter_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  p.k3 = a;\n  a[1] = 50;\n  return p.at(1);", TestName = "APartTwoFieldsKeepWrittenAfter_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  const b = a;\n  p.k3 = b;\n  b[1] = 50;\n  return p.at(1);", TestName = "APartTwoFieldsKeepWrittenThroughASecondVariable_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  const q = new Parts(part(1), part(3), part(5));\n  q.k2 = a;\n  a[1] = 50;\n  return (p.at(1) + q.at(1)) | 0;", TestName = "APartTheFieldsOfTwoObjectsKeepWrittenAfter_IsRefused")]
  [TestCase("const a = part(k);\n  const b = a;\n  const p = new Parts(a, part(3), part(5));\n  b[1] = 50;\n  return p.at(1);", TestName = "APartWrittenAfterThroughAVariableDeclaredBefore_IsRefused")]
  [TestCase("const a = part(k);\n  const b = a;\n  const p = new Parts(a, part(3), part(5));\n  p.k1[1] = 50;\n  return (p.at(1) + b[1]) | 0;", TestName = "APartTheFieldWritesAndAnotherVariableReads_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  if (k > 0) p.k3 = a;\n  a[1] = 50;\n  return p.at(1);", TestName = "APartASecondFieldKeepsOnOnePathWrittenAfter_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  p.k3 = a;\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "APartTwoFieldsKeepWrittenThroughTheFirst_IsRefused")]
  public void KeyPartsWrittenAfter_AreRefused(string tail)
    => Assert.That(PartsProblems(tail), Does.Contain(Refusal).Or.Contain("'an array two places keep that is written after'"));

  /// <summary>
  /// An array two fields keep (#4716): a field given to another, of the same object or of a second one, or a variable stored in
  /// both, written from then on through either, here or in a function that is called. Each field has a vector of its own.
  /// </summary>
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherWrittenThroughTheFirst_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  p.k2[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherWrittenThroughTheSecond_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  const s = p.k2;\n  s[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherWrittenThroughAVariableOfIt_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  p.k2[1]++;\n  return p.at(1);", TestName = "AFieldGivenToAnotherStepped_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  p.k1.fill(9);\n  return p.at(1);", TestName = "AFieldGivenToAnotherFilled_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  if (k > 0) p.k2 = p.k1;\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherOnOnePath_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  put(p);\n  return p.at(1);", TestName = "AFieldGivenToAnotherWrittenByACallee_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  share(p);\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldACalleeGivesToAnotherWrittenByTheCaller_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  const o = new Parts([7, 8], [3, 4], [5, 6]);\n  o.k2 = p.k1;\n  o.k2[1] = 50;\n  return (p.at(1) + o.at(1)) | 0;", TestName = "AFieldGivenToAFieldOfAnotherObject_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  const o = new Parts([7, 8], [3, 4], [5, 6]);\n  o.k1 = p.k1;\n  o.k1[1] = 50;\n  return (p.at(1) + o.at(1)) | 0;", TestName = "AFieldGivenToTheSameFieldOfAnotherObject_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(a, part(3), part(5));\n  p.k2 = a;\n  p.k2[1] = 50;\n  return p.at(1);", TestName = "AVariableTwoFieldsKeepWrittenThroughTheSecond_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(part(1), part(3), part(5));\n  p.k1 = a;\n  p.k2 = a;\n  p.k2[1] = 50;\n  return p.at(1);", TestName = "AVariableStoredInTwoFieldsWrittenThroughTheSecond_IsRefused")]
  [TestCase("const a = part(k);\n  const p = new Parts(part(1), part(3), part(5));\n  p.k1 = a;\n  p.k2 = a;\n  a[1] = 50;\n  return p.at(1);", TestName = "AVariableStoredInTwoFieldsWrittenAfter_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  for (let i = 0; i < 3; i++) {\n    p.k2 = p.k1;\n    if (i === k) break;\n    p.k1 = [i, 8];\n  }\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherInALoopLeftBeforeItIsReplaced_IsRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  for (let i = 0; i < 3; i++) {\n    p.k1 = [i, 8];\n    p.k2 = p.k1;\n  }\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherLastInALoopWrittenBehindIt_IsRefused")]
  public void AnArrayTwoFieldsKeepWrittenAfter_IsRefused(string tail)
    => Assert.That(PartsProblems(tail), Does.Contain("'an array two places keep that is written after'"));

  /// <summary>Two fields that hold one array nobody writes while both do: the copies stay alike, so nothing is refused (#4716).</summary>
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  return p.at(1);", TestName = "AFieldGivenToAnother_IsNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k1[1] = 50;\n  p.k2 = p.k1;\n  return p.at(1);", TestName = "AFieldWrittenBeforeAnotherTakesIt_IsNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  p.k1 = [7, 8];\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherAndReplacedBeforeTheWrite_IsNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  const t = p.k1;\n  p.k1 = p.k2;\n  p.k2 = t;\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "TwoFieldsExchanged_AreNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1.slice();\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "ACopyOfAFieldGivenToAnother_IsNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  p.k2 = p.k1;\n  p.k3[1] = 50;\n  return p.at(1);", TestName = "AThirdFieldWritten_IsNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  let s = 0;\n  for (let i = 0; i < 3; i++) {\n    p.k2 = p.k1;\n    p.k1 = [i, 8];\n    p.k1[1] = i;\n    s = (s + p.k2[1]) | 0;\n  }\n  return s;", TestName = "AFieldGivenToAnotherAndReplacedInEveryPass_IsNotRefused")]
  [TestCase("const p = new Parts([k, 2], [3, 4], [5, 6]);\n  if (k > 7) {\n    p.k2 = p.k1;\n    return p.at(0);\n  }\n  p.k1[1] = 50;\n  return p.at(1);", TestName = "AFieldGivenToAnotherOnAPathThatReturns_IsNotRefused")]
  public void AnArrayTwoFieldsKeepUnwritten_IsNotRefused(string tail)
    => Assert.That(PartsProblems(tail), Is.Empty);

  private const string Sum = " export function f() { const p = new B(); return p.k1[1] * 100 + p.k2[1]; }";

  private const string Table = "class T { constructor() { this.t = [0, 0]; this.fill(1); } fill(k) { for (let i = 0; i < 2; i++) this.t[i] = i * k; } } class I { constructor(a) { this.u = a.t; } at(i) { return this.u[i]; } } ";

  /// <summary>
  /// What a constructor writes into the object it makes (#4716): it reaches an array the object shares already, also from a derived
  /// constructor or a method it calls, and a table computed before another object takes it parts nothing (block/twofish.js).
  /// </summary>
  [TestCase("class A { constructor() { this.k1 = [1, 2]; this.k2 = this.k1; } } class B extends A { constructor() { super(); this.k1[1] = 50; } }" + Sum, true, TestName = "AnArrayTwoFieldsKeepWrittenByADerivedConstructor_IsRefused")]
  [TestCase("class B { constructor() { this.k1 = [1, 2]; this.k2 = this.k1; this.init(); } init() { this.k2[1] = 50; } }" + Sum, true, TestName = "AnArrayTwoFieldsKeepWrittenByAMethodOfTheConstructor_IsRefused")]
  [TestCase("class B { constructor() { this.k1 = [1, 2]; this.k2 = [3, 4]; } go(x) { this.k2 = this.k1; if (x > 2) return; this.k1 = [7, 8]; } put() { this.k1[1] = 50; } } export function f() { const p = new B(); p.go(3); p.put(); return p.k1[1] * 100 + p.k2[1]; }", true, TestName = "AMethodLeftBeforeTheFieldIsReplaced_IsRefused")]
  [TestCase(Table + "export function f() { const t = new T(); const i = new I(t); t.fill(9); return i.at(1) + t.t[1]; }", true, TestName = "ATableFilledAgainAfterAnotherObjectTakesIt_IsRefused")]
  [TestCase(Table + "export function f() { const t = new T(); const i = new I(t); return i.at(1) + t.t[1]; }", false, TestName = "ATableAConstructorFillsBeforeAnotherObjectTakesIt_IsNotRefused")]
  [TestCase("class T { constructor() { this.t = [0, 0]; this.fill(1); } fill(k) { for (let i = 0; i < 2; i++) this.t[i] = i * k; } } class I { constructor(a) { this.t = a.t; } at(i) { return this.t[i]; } } export function f() { const t = new T(); const i = new I(t); return i.at(1) + t.t[1]; }", false, TestName = "ATableAnotherClassTakesUnderTheSameName_IsNotRefused")]
  [TestCase("class B { constructor() { this.k1 = [1, 2]; this.k2 = [3, 4]; } next(x) { this.k2 = this.k1; this.k1 = [x, x + 1]; this.k1[1] = x * 2; return this.k2[1] + this.k1[1]; } } export function f() { const p = new B(); return p.next(3) * 100 + p.next(4); }", false, TestName = "AFeedbackReplacedBeforeTheWrite_IsNotRefused")]
  [TestCase("class B { constructor() { this.k1 = [1, 2]; this.k2 = [3, 4]; } } function make() { const p = new B(); p.k1[1] = 50; p.k2 = p.k1; return p; } export function f() { const p = make(); return p.k1[1] * 100 + p.k2[1]; }", false, TestName = "AFieldWrittenBeforeAnotherTakesItInAnObjectGivenBack_IsNotRefused")]
  public void AnArrayTwoFieldsKeep_CountsWritesWhileItIsShared(string source, bool refused)
    => Assert.That(TranslateProblems(source), refused ? Does.Contain("'an array two places keep that is written after'") : Is.Empty);

  /// <summary>What <c>polypiler translate</c> reports: the optimizer inlines and forwards before the backend sees the module.</summary>
  private const string Plain = "class Parts { constructor(a, b) { this.k1 = a; this.k2 = b; } }\n/** @param {int32[]} x */\nfunction fifty(x) { x[1] = 50; }\n"
    + "export function f(/** @type {int32} */ n) {\n  let a = [1, 2];\n  const p = new Parts([5, 6], [3, 4]);\n  ";

  /// <summary>
  /// A variable whose array a field of a plain struct takes and which is written, or the field is, while both name the array (#4730):
  /// the variable is the field from there to its last use.
  /// </summary>
  [TestCase("p.k1 = a;\n  a[1] = 50;\n  return p.k1[1] * 100 + p.k2[1];", "p.k1[1] = 50;", TestName = "AVariableWrittenAfterAPlainFieldTookIt_IsTheField")]
  [TestCase("p.k1 = a;\n  p.k1[1] = 50;\n  return a[1] * 100 + p.k2[1];", "p.k1[1] as f64", TestName = "AVariableReadAfterThePlainFieldIsWritten_IsTheField")]
  [TestCase("p.k1 = a;\n  fifty(a);\n  return p.k1[1] * 100 + p.k2[1];", "fifty(&mut p.k1)", TestName = "AVariableAFunctionWritesAfterAPlainFieldTookIt_IsTheField")]
  public void AVariableAPlainFieldTook_IsTheField(string tail, string expected) => Assert.That(Translated(Plain + tail + "\n}"), Does.Contain(expected));

  /// <summary>A variable and the field that took its array, one of them written where the variable cannot be read as the field (#4730).</summary>
  [TestCase("if (n > 0) p.k1 = a;\n  a[1] = 50;\n  return p.k1[1];", TestName = "AFieldThatTakesAVariableOnOnePath_IsRefused")]
  [TestCase("if (n > 0) p.k1 = a;\n  p.k1[1] = 50;\n  return a[1];", TestName = "AFieldThatTakesAVariableOnOnePathAndIsWritten_IsRefused")]
  [TestCase("if (n > 0) p.k1 = a;\n  if (n > 1) { a[1] = 50; return p.k1[1]; }\n  return 0;", TestName = "AFieldThatTakesAVariableReadInTheBranchOfTheWrite_IsRefused")]
  [TestCase("p.k1 = a;\n  a[1] = 50;\n  a = [7, 8];\n  return p.k1[1] + a[1];", TestName = "AVariableGivenAnotherArrayAfterTheWrite_IsRefused")]
  [TestCase("for (let i = 0; i < 3; i++) {\n    p.k1 = a;\n  }\n  a[1] = 50;\n  return p.k1[1];", TestName = "AFieldThatTakesAVariableInALoop_IsRefused")]
  [TestCase("for (let i = 0; i < 3; i++) {\n    a[1] = i;\n    if (i === n) break;\n    p.k1 = a;\n  }\n  return p.k1[1];", TestName = "ALoopLeftBetweenTheWriteAndTheStore_IsRefused")]
  public void AVariableAFieldTookWrittenAfter_IsRefused(string tail)
    => Assert.That(TranslateProblems(Plain + tail + "\n}"), Does.Contain("'an array two places keep that is written after'"));

  /// <summary>Copies that stay alike, or that nobody reads after the write, are kept as they were (#4730).</summary>
  [TestCase("p.k1 = a;\n  return p.k1[1] * 100 + a[1];", TestName = "AVariableAPlainFieldTookUnwritten_IsNotRefused")]
  [TestCase("if (n > 0) p.k1 = a;\n  const s = p.k1[1];\n  a[1] = 50;\n  return s + a[1];", TestName = "AFieldReadOnlyBeforeTheWrite_IsNotRefused")]
  [TestCase("for (let i = 0; i < 3; i++) {\n    a[1] = i;\n    p.k1 = a;\n  }\n  return p.k1[1];", TestName = "AFieldThatTakesTheVariableAgainAfterEachWrite_IsNotRefused")]
  [TestCase("if (n > 0) p.k1 = a;\n  a = [7, 8];\n  a[1] = 50;\n  return p.k1[1] + a[1];", TestName = "AVariableGivenAnotherArrayBeforeTheWrite_IsNotRefused")]
  [TestCase("if (n > 0) p.k1 = a;\n  p.k1 = [7, 8];\n  a[1] = 50;\n  return p.k1[1] + a[1];", TestName = "AFieldGivenAnotherArrayBeforeTheWrite_IsNotRefused")]
  [TestCase("if (n > 0) { p.k1 = a; return p.k1[1]; }\n  a[1] = 50;\n  return p.k1[1] + a[1];", TestName = "AFieldThatTakesAVariableOnAPathThatReturns_IsNotRefused")]
  public void AVariableAFieldTookUnwritten_IsNotRefused(string tail) => Assert.That(TranslateProblems(Plain + tail + "\n}"), Is.Empty);

  private static string PartsProblems(string tail)
    => TranslateProblems(tail.Length == 0 ? (Parts + Mode).Replace("class ", "export class ") : Parts + (tail.Contains("Mode") ? Mode : "") + (tail.Contains("put(") ? Put : "") + (tail.Contains("share(") ? Share : "") + "/** @param {int32} k @returns {int32} */\nexport function f(k) {\n  " + tail + "\n}");

  private static string TranslateProblems(string body) => Translate(body).Problems;

  /// <summary>The Rust of a module that translates.</summary>
  private static string Translated(string body) {
    var (problems, source) = Translate(body);
    Assert.That(problems, Is.Empty);
    return source;
  }

  private static (string Problems, string Source) Translate(string body) {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-rustkeyparts-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "parts.mjs");
      File.WriteAllText(path, body);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      var code = TranslateCommand.Run([path, "--from", "javascript", "--to", "rust", "--output", Path.Combine(folder, "out")], printed, error);
      Assert.That(code == 0, Is.EqualTo(!error.ToString().Contains(": error ")), error.ToString());
      return code == 0 ? ("", File.ReadAllText(Path.Combine(folder, "out", "src", "parts.rs"))) : (error.ToString(), "");
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>An array variable assigned again after the construction is not the field's array any more, so it is not forwarded.</summary>
  [Test]
  public void AnArrayVariableAssignedAgain_IsRefused()
    => Assert.That(Problems("""

      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[]} */
        let data = [k, 2, 3, 4];
        const h = new Holder(data);
        data[1] = k;
        if (k > 9) data = [5, 6, 7, 8];
        return h.at(1) + data[0];
      }
      """), Has.Some.Contain(Refusal));

  /// <summary>An array nobody writes at all, read after the call: the two copies stay alike.</summary>
  [Test]
  public void AnArrayNobodyWrites_IsCopied()
    => Assert.That(Problems("""

      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const data = [k, 2, 3, 4];
        const h = new Holder(data);
        return h.at(1) + data[0];
      }
      """), Has.None.Contain(Refusal));

  /// <summary>A table of the module handed to a constructor (hash/cubehash.js, ecc/bacon-shor-code.js): kept where nobody writes the table or the field.</summary>
  [TestCase("", "", false, TestName = "ATableNobodyWrites_IsCopied")]
  [TestCase("", "TABLE[0] = k;", true, TestName = "ATableTheModuleWrites_IsRefused")]
  [TestCase("/** @param {int32} v */ poke(v) { this.data[0] = v; }", "h.poke(k);", true, TestName = "ATableTheFieldWrites_IsRefused")]
  public void ATableOfTheModuleKeptInAField(string poke, string write, bool refused) {
    var problems = Problems($$"""

      /** @type {int32[]} */
      const TABLE = [1, 2, 3, 4];
      class Keeper {
        /** @param {int32[]} data */
        constructor(data) { /** @type {int32[]} */ this.data = data; }
        /** @param {int32} i @returns {int32} */
        at(i) { return this.data[i & 3]; }
        {{poke}}
      }
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const h = new Keeper(TABLE);
        {{write}}
        return h.at(1) + TABLE[0];
      }
      """);
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>A step, a fill or a copy into the array after the call writes it as a store does (the C# forms of them).</summary>
  [TestCase("data[1]++;", TestName = "TheCallerStepsAnElementAfter_IsRefused")]
  [TestCase("System.Array.Fill(data, k);", TestName = "TheCallerFillsTheArrayWithArrayFillAfter_IsRefused")]
  [TestCase("System.Array.Copy(new int[] { k, k, k, k }, 0, data, 0, 4);", TestName = "TheCallerCopiesIntoTheArrayAfter_IsRefused")]
  public void ACallerThatWritesTheArrayOtherwiseAfter_IsRefused(string write) {
    var source = "public sealed class Holder { private readonly int[] data; public Holder(int[] data) { this.data = data; } public int At(int i) => this.data[i & 3]; } "
      + PrototypeFixture.Wrap("public static int F(int k, int[] data) { var h = new Holder(data); " + write + " return h.At(1) + data[0]; }");
    Assert.That(RustCrates.Check(PrototypeFixture.Import("Kept.cs", source)).Select(problem => problem.Message), Has.Some.Contain(Refusal));
  }

  /// <summary>The C# forms of the writes after the construction of an array of the caller's own go through the field.</summary>
  [TestCase("data[1]++;", TestName = "TheCallerStepsAnElementOfItsOwnArrayAfter_IsForwarded")]
  [TestCase("System.Array.Fill(data, k);", TestName = "TheCallerFillsItsOwnArrayAfter_IsForwarded")]
  public void ACallerThatWritesItsOwnArrayOtherwiseAfter_IsForwarded(string write) {
    var source = "public sealed class Holder { private readonly int[] data; public Holder(int[] data) { this.data = data; } public int At(int i) => this.data[i & 3]; } "
      + PrototypeFixture.Wrap("public static int F(int k) { var data = new int[4]; var h = new Holder(data); " + write + " return h.At(1) + data[0]; }");
    Assert.That(RustCrates.Check(PrototypeFixture.Import("Kept.cs", source)).Select(problem => problem.Message), Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A base class's setter keeps the array it is handed; a class that replaces the setter clears its own copy in place
  /// (modes/xts.js over block/rijndael.js). The clear writes an array the base setter never stored on those objects, so the
  /// copy stays; where the class keeps the base setter and clears the field, the arrays it clears may be the caller's.
  /// </summary>
  [TestCase("""
    /** @param {uint8[]} k */
    set key(k) {
      if (this._key) this._key.fill(0);
      /** @type {uint8[]} */
      const c = new Uint8Array(k.length);
      for (let i = 0; i < k.length; i++) c[i] = k[i];
      this._key = c;
    }
    """, false, TestName = "AFieldAClassThatReplacesTheSetterClears_IsCopied")]
  [TestCase("""
    wipe() { if (this._key) this._key.fill(0); }
    """, true, TestName = "AFieldAClassThatKeepsTheSetterClears_IsRefused")]
  public void AFieldASetterKeeps_WrittenByAClassOfItsOwn(string members, bool refused) {
    var source = """
      class Base {
        constructor() { /** @type {uint8[]} */ this._key = null; }
        /** @param {uint8[]} k */
        set key(k) { this._key = k; }
      }
      class R extends Base {
        MEMBERS
        /** @returns {number} */
        first() { return this._key[0]; }
      }
      class M {
        constructor() { /** @type {uint8[]} */ this.k2 = null; }
        /** @param {Base} c @returns {number} */
        use(c) { c.key = this.k2; return this.k2[0]; }
      }
      /** @param {int32} k @returns {number} */
      export function run(k) {
        const m = new M();
        m.k2 = new Uint8Array([k & 255, 2]);
        const r = new R();
        m.use(r);
        CALL
        return m.use(r) + r.first();
      }
      """.Replace("MEMBERS", members, System.StringComparison.Ordinal).Replace("CALL", refused ? "if (k > 5) r.wipe();" : "", System.StringComparison.Ordinal);
    var problems = RustCrates.Check(JavaScriptFrontend.Import("setter.mjs", source).Module!).Select(problem => problem.Message);
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A base class's setter keeps the array it is given, and the one class whose objects the module makes and the call can have
  /// replaces it with a copy (hash/chc.js over block/rijndael.js, #2856): a write after the call through the base type reaches no
  /// kept array, and an object of another class that keeps it, which the call cannot have, does not count. Where the module also
  /// makes objects of the base class, its setter may run and the write is refused.
  /// </summary>
  [TestCase(false, TestName = "ABaseSetterNoMadeClassRuns_IsNotRefused")]
  [TestCase(true, TestName = "ABaseSetterAMadeClassRuns_IsRefused")]
  public void ASetterTheMadeClassesReplace(bool makesBase) {
    var source = """
      class Top {
        constructor() { /** @type {uint8[]} */ this._key = null; }
        /** @param {uint8[]} k */
        set key(k) { this._key = k; }
        /** @returns {number} */
        first() { return this._key[0]; }
      }
      class Base extends Top {
        /** @param {uint8[]} k */
        set key(k) { this._key = k; }
      }
      class R extends Base {
        /** @param {uint8[]} k */
        set key(k) { /** @type {uint8[]} */ const c = new Uint8Array(k.length); for (let i = 0; i < k.length; i++) c[i] = k[i]; this._key = c; }
      }
      class Other extends Top { }
      /** @param {boolean} plain @returns {Base} */
      function make(plain) { MAKE }
      /** @param {int32} k @returns {number} */
      export function run(k) {
        const o = new Other();
        o.key = new Uint8Array([1]);
        const c = make(k > 5);
        const data = new Uint8Array([k & 255, 2]);
        c.key = data;
        const r = c.first() + o.first();
        data.fill(0);
        return r + data[0];
      }
      """.Replace("MAKE", makesBase ? "if (plain) return new Base(); return new R();" : "return new R();", System.StringComparison.Ordinal);
    var problems = RustCrates.Check(JavaScriptFrontend.Import("made.mjs", source).Module!).Select(problem => problem.Message);
    Assert.That(problems, makesBase ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// The objects a call can have are those its receiver may hold: a variable a factory gives, whose every result makes R
  /// (this.blockCipher.CreateInstance(false) of hash/chc.js, #2856), never runs the setter of another class made elsewhere; a
  /// factory that may make that class too runs it.
  /// </summary>
  [TestCase("return new R();", false, TestName = "AReceiverAFactoryGivesOnlyACopyingClass_IsNotRefused")]
  [TestCase("if (k > 5) return null; return new R();", false, TestName = "AReceiverAFactoryGivesACopyingClassOrNull_IsNotRefused")]
  [TestCase("if (k > 5) return new Other(); return new R();", true, TestName = "AReceiverAFactoryMayGiveAKeepingClass_IsRefused")]
  public void TheClassesAReceiverHolds(string factory, bool refused) {
    var source = """
      class Top {
        constructor() { /** @type {uint8[]} */ this._key = null; }
        /** @param {uint8[]} k */
        set key(k) { this._key = k; }
        /** @returns {number} */
        first() { return this._key === null ? 0 : this._key[0]; }
      }
      class R extends Top {
        /** @param {uint8[]} k */
        set key(k) { /** @type {uint8[]} */ const c = new Uint8Array(k.length); for (let i = 0; i < k.length; i++) c[i] = k[i]; this._key = c; }
      }
      class Other extends Top { }
      /** @param {int32} k @returns {Top} */
      function factory(k) { FACTORY }
      /** @param {int32} k @returns {number} */
      export function run(k) {
        const o = new Other();
        const c = factory(k);
        const data = new Uint8Array([k & 255, 2]);
        c.key = data;
        const r = c.first() + o.first();
        data.fill(0);
        return r + data[0];
      }
      """.Replace("FACTORY", factory, System.StringComparison.Ordinal);
    var problems = RustCrates.Check(JavaScriptFrontend.Import("held.mjs", source).Module!).Select(problem => problem.Message);
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A factory method: the call can only reach the factories of classes derived from its receiver's class, so a factory of an
  /// unrelated class that makes a keeping object does not count (an IBlockCipher's CreateInstance, never a hash's, #2856).
  /// </summary>
  [TestCase("CipherMaker", false, TestName = "AFactoryMethodOfTheReceiversClass_IsNotRefused")]
  [TestCase("HashMaker", true, TestName = "AFactoryMethodThatMayBeTheOther_IsRefused")]
  public void AFactoryMethodTheReceiverSelects(string alternative, bool refused) {
    var source = """
      class Top {
        constructor() { /** @type {uint8[]} */ this._key = null; }
        /** @param {uint8[]} k */
        set key(k) { this._key = k; }
        /** @returns {number} */
        first() { return this._key === null ? 0 : this._key[0]; }
      }
      class R extends Top {
        /** @param {uint8[]} k */
        set key(k) { /** @type {uint8[]} */ const c = new Uint8Array(k.length); for (let i = 0; i < k.length; i++) c[i] = k[i]; this._key = c; }
      }
      class Other extends Top { }
      class Maker { /** @returns {Top} */ make() { return null; } }
      class CipherMaker extends Maker { /** @returns {Top} */ make() { return new R(); } }
      class HashMaker extends Maker { /** @returns {Top} */ make() { return new Other(); } }
      /** @param {int32} k @returns {Maker} */
      function pick(k) {
        if (k > 5)
          return new CipherMaker();
        return new ALTERNATIVE();
      }
      /** @param {int32} k @returns {number} */
      export function run(k) {
        const h = new HashMaker();
        const c = pick(k).make();
        const data = new Uint8Array([k & 255, 2]);
        c.key = data;
        const r = c.first() + h.make().first();
        data.fill(0);
        return r + data[0];
      }
      """.Replace("ALTERNATIVE", alternative, System.StringComparison.Ordinal);
    var problems = RustCrates.Check(JavaScriptFrontend.Import("maker.mjs", source).Module!).Select(problem => problem.Message);
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A field nobody reads shows neither side's writes: the base class's setter keeps the array, but where no function that may run
  /// loads the field the caller may clear it after (hash/chc.js, whose hash instance takes a key it never reads, #2856).
  /// </summary>
  [TestCase("", false, TestName = "AKeptFieldNobodyReads_IsNotRefused")]
  [TestCase("const r = o.first();", true, TestName = "AKeptFieldAMethodThatRunsReads_IsRefused")]
  public void AKeptFieldTheReadersSay(string read, bool refused) {
    var source = """
      class Top {
        constructor() { /** @type {uint8[]} */ this._key = null; }
        /** @param {uint8[]} k */
        set key(k) { this._key = k; }
        /** @returns {number} */
        first() { return this._key === null ? 0 : this._key[0]; }
      }
      /** @param {int32} k @returns {number} */
      export function run(k) {
        const o = new Top();
        const data = new Uint8Array([k & 255, 2]);
        o.key = data;
        READ
        data.fill(0);
        return data[0];
      }
      """.Replace("READ", read, System.StringComparison.Ordinal);
    var problems = RustCrates.Check(JavaScriptFrontend.Import("unread.mjs", source).Module!).Select(problem => problem.Message);
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  private const string Twins = """

    class Twin {
      /** @param {int32} n @param {int32[]} data */
      constructor(n, data) { /** @type {int32} */ this.n = n; /** @type {int32[]} */ this.data = data; }
      /** @param {int32} i @returns {int32} */
      at(i) { return (this.data[i & 3] + this.n) | 0; }
    }
    class Late {
      /** @param {int32[]} data @param {int32} n */
      constructor(data, n) { /** @type {int32[]} */ this.data = data; /** @type {int32} */ this.n = n; }
      /** @param {int32} i @returns {int32} */
      at(i) { return (this.data[i & 3] + this.n) | 0; }
    }
    /** @param {int32[]} a @returns {int32} */
    function total(a) { return (a[0] + a[1]) | 0; }
    """;

  /// <summary>
  /// An array the call that keeps it also reads in an argument before it, <c>new Twin(total(d), d)</c> (#3170,
  /// asymmetric/hawk.js): given away where nothing names it after, also in a loop that makes it anew each pass; still
  /// refused where it is written after, in a loop around it that does not make it, or read in an argument after the kept one.
  /// </summary>
  [TestCase("for (let r = 0; r < 3; r++) {\n    const d = [k, r, 3, 4];\n    d[0] = (k + r) | 0;\n    if (r < 1) continue;\n    return new Twin(total(d), d).at(1);\n  }\n  return 0;", false, TestName = "AnArrayMadeInTheLoopAndReadBeforeTheKeptArgument_IsCopied")]
  [TestCase("const h = new Twin(total(data), data);\n  return h.at(1);", false, TestName = "AnArrayReadBeforeTheKeptArgumentAtItsLastUse_IsCopied")]
  [TestCase("return new Twin(total(data), data).at(2);", false, TestName = "AnArrayReadBeforeTheKeptArgumentInAReturn_IsCopied")]
  [TestCase("let s = 0;\n  for (let r = 0; r < 2; r++) { data[r] = k; const h = new Twin(total(data), data); s += h.at(r); }\n  return s;", true, TestName = "AnArrayReadBeforeTheKeptArgumentAndWrittenInTheLoopAround_IsRefused")]
  [TestCase("let s = 0;\n  for (let r = 0; r < 2; r++) { data[r] = k; const h = new Late(data, total(data)); s += h.at(r); }\n  return s;", true, TestName = "AnArrayReadAfterTheKeptArgument_IsRefused")]
  public void AnArrayTheCallReadsBeforeKeepingIt(string tail, bool refused) {
    var problems = Problems(Twins + Body(tail));
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal), string.Join("\n", problems));
  }

  private static string Body(string tail) => """

    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const data = new Array(4);
      for (let i = 0; i < 4; i++) data[i] = (i + k) | 0;

    """ + "  " + tail + "\n}\n";

  /// <summary>
  /// An array the call reads before in an argument that keeps it or hands it back lies in two places after the call (#3170):
  /// the copy a field takes would miss the write of the other, so the array stays refused.
  /// </summary>
  [TestCase("pub", TestName = "AnArrayGivenTwice_IsRefused")]
  [TestCase("id(pub)", TestName = "AnArrayAFunctionHandsBack_IsRefused")]
  [TestCase("again(pub)", TestName = "AnArrayAFunctionHandsBackThroughAVariable_IsRefused")]
  [TestCase("new Inner(pub).p", TestName = "AnArrayAnotherObjectKeeps_IsRefused")]
  [TestCase("pick(n, pub)", TestName = "AnArrayAFunctionMayHandBack_IsRefused")]
  public void AnArrayAnEarlierArgumentKeeps(string earlier) => Assert.That(Twice(earlier), Has.Some.Contain("an array a field keeps that its caller writes after"));

  [TestCase("copied(pub)", TestName = "AnArrayAFunctionCopies_IsGivenAway")]
  [TestCase("new Uint8Array([pub[0], pub.length])", TestName = "AnArrayReadByElement_IsGivenAway")]
  public void AnArrayAnEarlierArgumentOnlyReads(string earlier) => Assert.That(Twice(earlier), Is.Empty);

  /// <summary>
  /// An array the call reads before in a function that makes a list of it, <c>new HawkKeyPair(EncodePrivate(.., pub), pub)</c>
  /// where <c>EncodePrivate</c> hashes <c>Shake([pub], n)</c> (#3170, asymmetric/hawk.js): given away where the function the list goes
  /// to only reads its rows, also as a list copy of it where other calls pass lists; refused where it hands a row back or keeps one.
  /// </summary>
  [TestCase("function summedOf(p) { return summed([p]); }", false, TestName = "AnArrayInAListAFunctionReadsTheRowsOf_IsGivenAway")]
  [TestCase("function summedOf(p) { return summed([new Uint8Array([7]), p]); }", false, TestName = "AnArrayAfterANewOneInAListAFunctionReadsTheRowsOf_IsGivenAway")]
  [TestCase("function summedOf(p) { return summed([p]); }\n      /** @param {int32} n @returns {int32} */\n      export function g(n) { const m = []; m.push(n & 255); return summed([m])[0]; }", false, TestName = "AnArrayCopiedIntoAListOfListsAFunctionReadsTheRowsOf_IsGivenAway")]
  [TestCase("function summedOf(p) { return first([p]); }", true, TestName = "AnArrayInAListAFunctionHandsARowOfBack_IsRefused")]
  [TestCase("function summedOf(p) { return new Pair(rows([p])[0], new Uint8Array(1)).a; }", true, TestName = "AnArrayInAListAnotherObjectKeeps_IsRefused")]
  public void AnArrayAnEarlierArgumentReadsThroughAList(string helper, bool refused) {
    var problems = RustCrates.Check(JavaScriptFrontend.Import("listed.mjs", """
      class Pair {
        /** @param {uint8[]} a @param {uint8[]} b */
        constructor(a, b) { /** @type {uint8[]} */ this.a = a; /** @type {uint8[]} */ this.b = b; }
      }
      /** @param {uint8[][]} ps @returns {uint8[]} */
      function summed(ps) { const r = new Uint8Array(1); for (const p of ps) r[0] = (r[0] + p[0]) & 255; return r; }
      /** @param {uint8[][]} ps @returns {uint8[]} */
      function first(ps) { return ps[0]; }
      /** @param {uint8[][]} ps @returns {uint8[][]} */
      function rows(ps) { return ps; }
      /** @param {uint8[]} p @returns {uint8[]} */
      HELPER
      /** @param {int32} n @returns {Pair} */
      function make(n) {
        for (let r = 0; r < 3; ++r) {
          const pub = new Uint8Array([n, r]);
          pub[1] = (n + r) & 255;
          if (r < 1) continue;
          return new Pair(summedOf(pub), pub);
        }
        return new Pair(new Uint8Array(1), new Uint8Array(2));
      }
      /** @param {int32} n @returns {int32} */
      export function f(n) { const k = make(n); return k.a[0] * 1000 + k.b[1]; }
      """.Replace("HELPER", helper, System.StringComparison.Ordinal)).Module!).Select(problem => problem.Message).ToArray();
    Assert.That(problems, refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal), string.Join("\n", problems));
  }

  private static string[] Twice(string earlier) => [.. RustCrates.Check(JavaScriptFrontend.Import("twice.mjs", """
    class Inner { /** @param {uint8[]} p */ constructor(p) { /** @type {uint8[]} */ this.p = p; } }
    class Pair {
      /** @param {uint8[]} a @param {uint8[]} b */
      constructor(a, b) { /** @type {uint8[]} */ this.a = a; /** @type {uint8[]} */ this.b = b; }
    }
    /** @param {uint8[]} p @returns {uint8[]} */
    function id(p) { return p; }
    /** @param {uint8[]} p @returns {uint8[]} */
    function again(p) { const q = p; return q; }
    /** @param {int32} n @param {uint8[]} p @returns {uint8[]} */
    function pick(n, p) { return n > 1 ? p : new Uint8Array(1); }
    /** @param {uint8[]} p @returns {uint8[]} */
    function copied(p) { const r = new Uint8Array(p.length); for (let i = 0; i < p.length; ++i) r[i] = p[i]; return r; }
    /** @param {int32} n @returns {Pair} */
    function make(n) { const pub = new Uint8Array([n, 2]); return new Pair(EARLIER, pub); }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const k = make(n); k.b[0] += 1; return k.a[0] * 100 + k.b[0]; }
    """.Replace("EARLIER", earlier, System.StringComparison.Ordinal)).Module!).Select(problem => problem.Message)];

}
