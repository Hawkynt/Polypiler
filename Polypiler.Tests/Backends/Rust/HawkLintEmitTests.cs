using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The constructs of asymmetric/hawk.js clippy warned about, written its way (#4092): a mask with every bit of the operand's
/// width set (<c>identity_op</c>), an element or a variable that is the right operand of an operator that commutes
/// (<c>assign_op_pattern</c>), and a whole copy of an array lent to a callee that only reads it (<c>unnecessary_to_owned</c>).
/// Each beside the nearest construct that has to stay as it is.
/// </summary>
[TestFixture]
public sealed class HawkLintEmitTests {

  private const string Masks = """
    /** @param {BigInt} value @returns {uint64} */
    export function toQWord(value) { return BigInt(value) & 0xFFFFFFFFFFFFFFFFn; }
    /** @param {BigInt} value @returns {uint64} */
    export function low63(value) { return BigInt.asUintN(64, BigInt(value)) & 0x7FFFFFFFFFFFFFFFn; }
    /** @param {BigInt} value @returns {uint64} */
    export function low8(value) { return BigInt.asUintN(64, BigInt(value)) & 0xFFn; }
    """;

  private const string Widths = """
    public static class Masks {
      public static ulong Long(ulong x) => x & 0xFFFFFFFFFFFFFFFFUL;
      public static uint Word(uint x) => x & 0xFFFFFFFFu;
      public static int Signed(int x) => -1 & x;
      public static uint Narrow(uint x) => x & 0x7FFFFFFFu;
      public static long Wide(long x) => x & 0xFFFFFFFFL;
    }
    """;

  private const string Sums = """
    public static class Sums {
      static double Next(double[] lo) { lo[0] = 1.0; return 2.0; }
      public static double Element(double[] lo, double a, double b) { lo[0] = a + b + lo[0]; lo[1] = a * lo[1]; return lo[0] + lo[1]; }
      public static double Local(double x, double a) { x = a + x; return x; }
      public static double Difference(double[] lo, double x, double a) { lo[0] = a - lo[0]; x = a - x; return lo[0] + x; }
      public static double Effect(double[] lo) { lo[0] = Next(lo) + lo[0]; return lo[0]; }
    }
    """;

  private const string Copies = """
    class Box {
      constructor() { /** @type {int32} */ this.n = 0; }
      /** @param {uint8[]} data */
      feed(data) { for (let i = 0; i < data.length; ++i) this.n = (this.n + data[i]) | 0; }
      /** @param {uint8[]} data */
      scrub(data) { data[0] = 0; this.n = (this.n + data.length) | 0; }
      /** @param {uint8[]} data @param {uint8[]} into */
      both(data, into) { into[0] = 7; this.n = (this.n + data[0]) | 0; }
    }
    /** @param {uint8[]} key @returns {int32} */
    function lentKey(key) {
      const b = new Box();
      b.feed(Array.from(key));
      /** @type {uint8[]} */
      const own = [1, 2, 3];
      own[0] = key.length;
      b.feed(Array.from(own));
      return b.n;
    }
    /** @param {uint8[]} key @returns {int32} */
    function writtenKey(key) {
      const b = new Box();
      b.scrub(Array.from(key));
      return b.n + key[0];
    }
    /** @param {uint8[]} key @returns {int32} */
    function namedKey(key) {
      const b = new Box();
      const out = [1, 2];
      b.both(Array.from(out), out);
      return b.n + out[0] + key.length;
    }
    /** @param {int32} n @returns {int32} */
    export function lent(n) { /** @type {uint8[]} */ const key = [5, 6]; key[0] = n; return lentKey(key); }
    /** @param {int32} n @returns {int32} */
    export function written(n) { /** @type {uint8[]} */ const key = [5, 6]; key[0] = n; return writtenKey(key); }
    /** @param {int32} n @returns {int32} */
    export function named(n) { /** @type {uint8[]} */ const key = [5, 6]; key[0] = n; return namedKey(key); }
    """;

  private static string Body(string text, string function) {
    var start = text.IndexOf("fn " + function + "(", System.StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0), text);
    var end = text.IndexOf("\n}\n", start, System.StringComparison.Ordinal);
    return text[start..end];
  }

  private static string JavaScript(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("hawk.mjs", source).Module!));

  private static string CSharp(string source) => RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("hawk.cs", source)));

  [Test]
  public void TheMaskOfOpCodesToQWord_IsTheValue() {
    var body = Body(JavaScript(Masks), "to_q_word");
    Assert.That(body, Does.Not.Contain(" & "), body);
    Assert.That(body, Does.Contain("ply_big_low(&value)"), body);
  }

  [TestCase("low63", "9223372036854775807", TestName = "AMaskOf63Bits_StaysOnAU64")]
  [TestCase("low8", "255", TestName = "AMaskOf8Bits_StaysOnAU64")]
  public void AMaskThatIsNoIdentity_Stays(string function, string mask) => Assert.That(Body(JavaScript(Masks), function), Does.Contain("& " + mask));

  [TestCase("long", TestName = "EveryBitOfAU64_IsTheValue")]
  [TestCase("word", TestName = "EveryBitOfAU32_IsTheValue")]
  [TestCase("signed", TestName = "MinusOneOnTheLeftOfAnI32_IsTheValue")]
  public void AMaskWithEveryBitOfItsWidth_IsTheValue(string function) {
    var body = Body(CSharp(Widths), function);
    Assert.That(body, Does.Not.Contain(" & "), body);
  }

  [TestCase("narrow", "2147483647", TestName = "ThirtyOneBitsOfAU32_Stay")]
  [TestCase("wide", "4294967295", TestName = "ThirtyTwoBitsOfAnI64_Stay")]
  public void AMaskShortOfItsWidth_Stays(string function, string mask) => Assert.That(Body(CSharp(Widths), function), Does.Contain("& " + mask));

  [Test]
  public void AnElementOnTheRightOfAnAdditionOrAProduct_IsACompoundAssignment() {
    var body = Body(CSharp(Sums), "element");
    Assert.That(body, Does.Contain("lo[0] += a + b;"), body);
    Assert.That(body, Does.Contain("lo[1] *= a;"), body);
  }

  [Test]
  public void AVariableOnTheRightOfAnAddition_IsACompoundAssignment() {
    var body = Body(CSharp(Sums), "local");
    Assert.That(body, Does.Contain("x += a;"), body);
  }

  [Test]
  public void ADifference_StaysAnAssignment() {
    var body = Body(CSharp(Sums), "difference");
    Assert.That(body, Does.Contain("lo[0] = a - lo[0];"), body);
    Assert.That(body, Does.Contain("x = a - x;"), body);
  }

  [Test]
  public void AnOperandWithAnEffect_StaysAnAssignment() {
    var body = Body(CSharp(Sums), "effect");
    Assert.That(body, Does.Not.Contain("+="), body);
  }

  [Test]
  public void AWholeCopyACalleeOnlyReads_IsTheArray() {
    var body = Body(JavaScript(Copies), "lent_key");
    Assert.That(body, Does.Not.Contain("to_vec"), body);
    Assert.That(body, Does.Not.Contain("clone"), body);
  }

  [TestCase("written_key", TestName = "ACopyTheCalleeWrites_StaysACopy")]
  [TestCase("named_key", TestName = "ACopyOfAnArrayAnotherArgumentNames_StaysACopy")]
  public void AWholeCopyThatMayBeTold_Stays(string function) {
    var body = Body(JavaScript(Copies), function);
    Assert.That(body, Does.Contain("to_vec()").Or.Contain(".clone()"), body);
  }

}
