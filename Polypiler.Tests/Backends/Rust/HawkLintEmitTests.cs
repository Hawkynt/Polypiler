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

}
