using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Memory by segment and offset (#2358) on the IR interpreter: <c>DEF SEG</c>, the <c>PEEK</c> and
/// <c>POKE</c> family and arrays laid over memory with <c>DIM ... AT</c>.
/// <c>tests/fixtures/powerbasic/lowlevel/PEEKPOKE.BAS</c> checks them against PB-Compiler's x64 build.
/// </summary>
[TestFixture]
public sealed class PowerBasicMemoryTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  private static void Refused(string program, string code, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", program))!;
    Assert.That(exception.Message, Does.Contain(code).And.Contain(message));
  }

  [Test]
  public void Memory_StartsAtZero()
    => Assert.That(Run("PRINT PEEK(0); PEEK(&HFFFF)\n"), Is.EqualTo(" 0  0"));

  [TestCase("0", " 0")]
  [TestCase("255", " 255")]
  [TestCase("256", " 0")]
  [TestCase("300", " 44")]
  [TestCase("-1", " 255")]
  public void Poke_KeepsTheLowByte(string value, string expected)
    => Assert.That(Run($"POKE 7, {value}\nPRINT PEEK(7)\n"), Is.EqualTo(expected));

  [Test]
  public void Segments_ReachTheSameByteBySixteenBytesAParagraph()
    => Assert.That(Run("DEF SEG = &H40\nPOKE &H100, 9\nDEF SEG = &H50\nPRINT PEEK(0)\n"), Is.EqualTo(" 9"));

  [Test]
  public void DefSeg_Alone_IsSegmentZero()
    => Assert.That(Run("DEF SEG = &H10\nPOKE 0, 5\nDEF SEG\nPRINT PEEK(&H100)\n"), Is.EqualTo(" 5"));

  [Test]
  public void Address_PastTheFirstMegabyte_Wraps()
    => Assert.That(Run("DEF SEG = &HFFFF\nPOKE &H10, 7\nDEF SEG\nPRINT PEEK(0)\n"), Is.EqualTo(" 7"));

  [TestCase("-1", "&HFFFF")]
  [TestCase("&H10003", "3")]
  public void Offset_WrapsWithinItsSegment(string written, string read)
    => Assert.That(Run($"DEF SEG = &H2000\nPOKE {written}, 9\nPRINT PEEK({read})\n"), Is.EqualTo(" 9"));

  [Test]
  public void PeekI_AndPeekL_ReadLittleEndianWithASign()
    => Assert.That(Run("POKE 0, 44 : POKE 1, 255 : POKE 2, 255 : POKE 3, 255\nPRINT PEEKI(0); PEEKL(0); PEEKI(2)\n"), Is.EqualTo("-212 -212 -1"));

  [Test]
  public void PokeString_AndPeekString_MoveBytes()
    => Assert.That(Run("DEF SEG = 1\nPOKE$ 3, \"hello\"\nPRINT PEEK$(4, 3); LEN(PEEK$(0, 0)); PEEK(3)\n"), Is.EqualTo("ell 0  104"));

  [Test]
  public void ArrayLaidOverMemory_SharesItsBytes()
    => Assert.That(Run("DIM v%(0 TO 3) AT &HB800\nv%(1) = 16706\nDEF SEG = &HB800\nPRINT PEEK(2); PEEK(3); PEEK$(2, 2)\n"), Is.EqualTo(" 66  65 BA"));

  [Test]
  public void ArrayLaidOverMemory_OfTwoDimensions_HasTheFirstSubscriptFastest() {
    const string program = "DIM m%(1 TO 2, 1 TO 3) AT 1\nDEF SEG = 1\nFOR i% = 0 TO 11 : POKE i%, i% : NEXT\nPRINT m%(2, 1); m%(1, 2); m%(2, 3); LBOUND(m%, 2); UBOUND(m%, 2)\n";
    Assert.That(Run(program), Is.EqualTo(" 770  1284  2826  1  3"));
  }

  [TestCase("!", "1.5", " 0  0  192  63  1.5")]
  [TestCase("#", "-.25", " 0  0  0  0 -.25")]
  [TestCase("&&", "-2", " 254  255  255  255 -2")]
  [TestCase("?", "200", " 200  0  0  0  200")]
  [TestCase("??", "65535", " 255  255  0  0  65535")]
  [TestCase("???", "4294967295", " 255  255  255  255  4294967295")]
  [TestCase("&", "-3", " 253  255  255  255 -3")]
  public void ArrayLaidOverMemory_HoldsEachNumericType(string suffix, string value, string expected)
    => Assert.That(Run($"DIM a{suffix}(0 TO 1) AT 2\na{suffix}(0) = {value}\nDEF SEG = 2\nPRINT PEEK(0); PEEK(1); PEEK(2); PEEK(3); a{suffix}(0)\n"), Is.EqualTo(expected));

  [Test]
  public void ArrayLaidOverMemory_WithAType_IsNamedWithoutItsSuffix()
    => Assert.That(Run("DIM v(0 TO 1) AS WORD AT 3\nv(1) = 513\nDEF SEG = 3\nPRINT PEEK(2); PEEK(3); v(1)\n"), Is.EqualTo(" 1  2  513"));

  [Test]
  public void ArrayLaidOverMemory_TwoViews_AgreeAboutMemory()
    => Assert.That(Run("DIM a%(0 TO 7) AT &HB800\nDIM b%(4 TO 7) AT &HB800\nb%(4) = 999\nPRINT a%(0); LBOUND(b%)\n"), Is.EqualTo(" 999  4"));

  [Test]
  public void ArrayLaidOverMemory_Erased_IsUnmappedToSegmentZero()
    => Assert.That(Run("DIM a?(0 TO 3) AT 5\nERASE a?\na?(2) = 6\nPRINT PEEK(2)\n"), Is.EqualTo(" 6"));

  [Test]
  public void ArrayLaidOverMemory_InAProcedure_TakesIncrAndSwap() {
    const string program = "Laid\nDEF SEG = 9\nPRINT PEEK(2); PEEK(3)\n"
      + "SUB Laid\nDIM b?(0 TO 3) AT 9\nb?(2) = 77\nINCR b?(2)\nb?(3) = 1\nSWAP b?(2), b?(3)\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 1  78"));
  }

  [Test]
  public void ArrayLaidOverMemory_AtAnExpression_TakesItsValueAtTheDim()
    => Assert.That(Run("s& = 3\nDIM a?(0 TO 1) AT s& + 1\ns& = 0\na?(1) = 4\nDEF SEG = 4\nPRINT PEEK(1)\n"), Is.EqualTo(" 4"));

  [Test]
  public void ArrayLaidOverMemory_Shared_IsReachedByAProcedure() {
    const string program = "DIM SHARED a?(0 TO 1) AT 6\nSetIt\nDEF SEG = 6\nPRINT PEEK(1)\nSUB SetIt\na?(1) = 8\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo(" 8"));
  }

  [Test]
  public void ElementOfAnArrayLaidOverMemory_PassedByReference_IsWrittenBackAfterTheCall()
    => Assert.That(Run("DIM a%(3) AT &HB800\na%(1) = 4\nS a%(1)\nDEF SEG = &HB800\nPRINT a%(1); PEEK(2)\nSUB S (b%)\nb% = b% + 1\nEND SUB\n"), Is.EqualTo(" 5  5"));

  [TestCase("PRINT FRE(-11)\n", " 33554432")]
  [TestCase("e& = FRE(-11)\nDIM VIRTUAL v(1 TO 50000) AS LONG\nPRINT e& - FRE(-11)\n", " 212992")]
  [TestCase("e& = FRE(-11)\nDIM VIRTUAL v(1 TO 4096) AS LONG\nPRINT e& - FRE(-11)\n", " 16384")]
  [TestCase("e& = FRE(-11)\nDIM VIRTUAL v(1 TO 4097) AS LONG\nPRINT e& - FRE(-11)\n", " 32768")]
  [TestCase("e& = FRE(-11)\nDIM VIRTUAL v(1 TO 50000) AS LONG\nERASE v\nPRINT e& - FRE(-11)\n", " 0")]
  [TestCase("e& = FRE(-11)\nDIM VIRTUAL v(1 TO 50000) AS LONG\nREDIM v(1 TO 10)\nPRINT e& - FRE(-11)\n", " 16384")]
  [TestCase("e& = FRE(-11)\nDIM VIRTUAL v$(1 TO 10000)\nPRINT e& - FRE(-11)\n", " 32768")]
  [TestCase("TYPE T\na AS LONG\nb AS STRING * 12\nEND TYPE\ne& = FRE(-11)\nDIM VIRTUAL v(1 TO 1024) AS T\nPRINT e& - FRE(-11)\n", " 16384")]
  [TestCase("DIM VIRTUAL a(1 TO 8192) AS STRING * 4096\nPRINT FRE(-11)\n", " 0")]
  [TestCase("e& = FRE(-11)\nDIM HUGE v(1 TO 50000) AS LONG\nPRINT e& - FRE(-11)\n", " 0")]
  [TestCase("DIM VIRTUAL v(1 TO 3) AS INTEGER\nv(3) = 7\nPRINT v(3); UBOUND(v)\n", " 7  3")]
  [TestCase("PRINT FRE(0); FRE(-1); FRE(\"\"); FRE(-(11))\n", " 32767  32767  32767  32767")]
  [TestCase("PRINT FRE(F%)\nFUNCTION F%\nPRINT \"f\";\nEND FUNCTION\n", "f 32767")]
  public void Fre_AndVirtualArrays_CountExpandedMemory(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void VirtualArrays_PastExpandedMemory_AreError7() {
    var module = PowerBasicRun.Module("T.BAS", "ON ERROR GOTO H\nDIM VIRTUAL a(1 TO 8193) AS STRING * 4096\nPRINT \"no\"\nEND\nH:\nPRINT ERR; FRE(-11)\n");
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    Assert.That(PowerBasicRun.Normalized(host.Output), Is.EqualTo(" 7  33554432"));
  }

  [TestCase("DIM a$(3) AT &HB800\n", "PLY1201", "an array of STRING laid over memory with DIM AT")]
  [TestCase("DIM a##(3) AT &HB800\n", "PLY1201", "an array of EXT laid over memory with DIM AT")]
  [TestCase("DIM a%(3) AT &HB800\nREDIM a%(5)\n", "PLY1201", "REDIM of an array laid over memory with DIM AT")]
  [TestCase("DIM a%(3) AT &HB800\nS a%()\nSUB S (b%())\nEND SUB\n", "PLY1201", "an array laid over memory with DIM AT, passed to a procedure")]
  [TestCase("DIM a() AT 1\n", "PLY1202", "DIM AT lays the array 'a' over memory without its bounds")]
  [TestCase("PRINT PEEK(1, 2)\n", "PLY1202", "PEEK takes 1 argument(s), not 2")]
  [TestCase("PRINT PEEK$(1)\n", "PLY1202", "PEEK$ takes 2 argument(s), not 1")]
  [TestCase("POKE 1\n", "PLY1202", "POKE takes 2 argument(s), not 1")]
  [TestCase("POKE$ 1, 2\n", "PLY1202", "type mismatch: POKE$ takes a string, not a INTEGER")]
  [TestCase("POKEI 1, 2\n", "PLY1201", "POKEI")]
  [TestCase("PRINT FRE()\n", "PLY1202", "FRE takes 1 argument(s), not 0")]
  public void Unsupported_OrWrong_IsRefused(string program, string code, string message)
    => Refused(program, code, message);

}
