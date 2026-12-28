using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;
using static Polypiler.Tests.Backends.Jvm.JvmWordsTests;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The loops of a few passes that may end at every test (#3592), as over the bytes of a seed. The oracles are the
/// interpreter on the module before the pass, <c>BitConverter</c> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordLoopsTests {

  /// <summary>A function that reads a seed, and an exported one that gives it a number of bytes.</summary>
  private static IrModule Reader(string body) => Script($$"""
    /** @param {uint8[]} b @returns {bigint} */
    function read(b) { let value = 0n; {{body}} return value; }
    export function f(n) { /** @type {uint8[]} */ const b = []; for (let i = 0; i < n % 40; i++) b.push((i * 37 + 129) & 255); return (read(b) * 3n).toString(); }
    """);

  private static void ReadsAWord(IrModule module, bool isWord)
    => Assert.That(Same(module).Functions.Single(function => function.Name == "read").ReturnType, Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>Test design 1: java against .NET, which reads the same bytes behind zeros.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void ASeed_IsReadAsAWord(string profile) {
    static string Expected(int length) {
      var bytes = Enumerable.Range(0, 8).Select(index => index < length ? (byte)((index * 37) + 129) : (byte)0).ToArray();
      return ((UInt128)System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes) * 3).ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Reader("for (let i = 0; i < Math.min(b.length, 8); ++i) value = value | (BigInt(b[i]) << BigInt(i * 8));");
    ReadsAWord(module, true);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target), """
      public class Harness { public static void main(String[] args) { for (int n = 0; n <= 12; n++) System.out.println(Words.f(n)); } }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 13).Select(Expected)));
  }

  /// <summary>Test design 2 to 5: which loops are followed to their end.</summary>
  [TestCase("for (let i = 0; i < Math.min(b.length, 8); ++i) value = value | (BigInt(b[i]) << BigInt(i * 8));", true, TestName = "ALoop_OfEightBytes")]
  [TestCase("for (let i = 0; i < Math.min(b.length, 9); ++i) value = value | (BigInt(b[i]) << BigInt(i * 8));", false, TestName = "ALoop_OfNineBytes")]
  [TestCase("for (let i = 0; i < b.length && i < 16; ++i) value = (value << 4n) | BigInt(b[i] & 15);", true, TestName = "ALoop_OfSixteenPasses")]
  [TestCase("for (let i = 0; i < b.length && i < 17; ++i) value = (value << 3n) | BigInt(b[i] & 7);", false, TestName = "ALoop_OfSeventeenPasses")]
  [TestCase("for (let i = 0; i < b.length && i < 8; ++i) value = (value << 8n) | BigInt(b[i]);", true, TestName = "ALoop_WithTwoTests")]
  [TestCase("for (let i = 0; i < Math.min(8, b.length); ++i) value = value * 256n + BigInt(b[i]);", true, TestName = "ALoop_WithAProduct")]
  [TestCase("for (let i = 0; i < 8; ++i) { if (i >= b.length) break; value = (value << 8n) | BigInt(b[i]); }", true, TestName = "ALoop_ThatIsLeft")]
  [TestCase("let i = 0; do { value = (value << 8n) | BigInt(b.length & 255); ++i; } while (i < b.length && i < 8);", true, TestName = "ALoop_ThatRunsOnce")]
  [TestCase("let i = 8; while (i > 0 && b.length > i) { --i; value = (value << 8n) | BigInt(b[i]); }", true, TestName = "ALoop_ThatCountsDown")]
  [TestCase("for (let i = 0; i < b.length; ++i) value = (value << 8n) | BigInt(b[i]);", false, TestName = "ALoop_WithoutABound")]
  [TestCase("for (let i = 0; i < b.length && i < 8; i += b[i] & 1) { value = (value << 8n) | BigInt(b[i]); if (value > 1n << 100n) break; }", false, TestName = "ALoop_WithAnUnknownStep")]
  [TestCase("for (let j = 0; j < b.length && j < 2; ++j) for (let i = 0; i < b.length && i < 4; ++i) value = (value << 8n) | BigInt(b[i]);", true, TestName = "ALoop_InAnother")]
  [TestCase("for (let i = 0; i < b.length && i < 8; ++i) { if (b.length > 5) throw new Error('long'); value = (value << 8n) | BigInt(b[i]); }", true, TestName = "ALoop_ThatThrows")]
  public void ALoop_IsFollowedWhileItIsShort(string body, bool isWord) => ReadsAWord(Reader(body), isWord);

  /// <summary>Test design 6: the numbers between which the smaller and the larger of two are.</summary>
  [TestCase(IrIntrinsicOp.Min, 3, 200, true)]
  [TestCase(IrIntrinsicOp.Min, 65, 200, false)]
  [TestCase(IrIntrinsicOp.Max, 3, 56, true)]
  [TestCase(IrIntrinsicOp.Max, 3, 57, false)]
  public void TheSmallerAndTheLarger_AreBounded(IrIntrinsicOp op, int bound, int mask, bool isWord) {
    // One byte shifted by a count that is at most the bound, or at most the larger of the bound and the mask.
    var (n, z) = (L("n", IrType.I32), L("z", IrType.BigInt));
    var count = new IrIntrinsic(op, IrType.I32, [Bin(IrBinaryOp.And, R(n), I(mask)), I(bound)]);
    var words = Same(new("Words", [Function("f", IrType.BigInt, [n],
      new IrDeclare(z, Bin(IrBinaryOp.ShiftLeft, new IrBigConst(255), count)),
      new IrReturn(Bin(IrBinaryOp.Multiply, R(z), new IrBigConst(3))))]));
    Assert.That(Of(words, IrType.U64), isWord ? Is.EqualTo(new[] { "f.z" }) : Is.Empty);
  }

  /// <summary>Test design 6: a number that may be none has no bound.</summary>
  [Test]
  public void TheSmallerOfNoNumber_IsUnknown() {
    var module = Script("export function f(n) { let z = 255n; const count = Math.min(n / 3, 8); if (count == Math.floor(count)) z = z << BigInt(count); return (z * 3n).toString(); }");
    Assert.That(Of(Same(module), IrType.BigInt), Does.Contain("f.z"));
  }

}
