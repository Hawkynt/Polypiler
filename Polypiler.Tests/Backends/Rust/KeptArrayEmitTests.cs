using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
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

  private static string Body(string tail) => """

    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const data = new Array(4);
      for (let i = 0; i < 4; i++) data[i] = (i + k) | 0;

    """ + "  " + tail + "\n}\n";

}
