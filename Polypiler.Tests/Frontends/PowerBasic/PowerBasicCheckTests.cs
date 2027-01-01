using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The run-time checks of <c>$ERROR</c> (#2465) on the IR interpreter. Every expected output is what
/// PB-Compiler's x64 build prints for the same program, except the depth <c>$STACK</c> allows, which is the
/// frontend's model of a DOS stack.
/// </summary>
[TestFixture]
public sealed class PowerBasicCheckTests {

  private static string Run(string program) => Ended(program).Output;

  /// <summary>Runs a program: its output, and the status it exits with, <see langword="null"/> where it ends without <c>Exit</c>.</summary>
  private static (string Output, int? Status) Ended(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    int? status = null;
    try {
      IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return (PowerBasicRun.Normalized(host.Output), status);
  }

  [Test]
  public void Overflow_OfASignedSumOrAnIntegerProduct_IsError6_AndOfALongProductAtItsStore()
    => Assert.That(Run("$ERROR OVERFLOW ON\nON ERROR GOTO T\na% = 32767 : b% = a% + 1 : PRINT \"i\"; b%\nl& = 2147483647 : m& = l& + 1 : PRINT \"l\"; m&\na& = 100000 : PRINT a& * a& : c& = a& * a& : PRINT \"c\"; c&\nd??? = 100000 : e??? = d??? * d??? : PRINT e???\nx% = 100 : y% = x% * 300 : PRINT \"y\"; y%\nw?? = 65535 : z& = w?? + w?? : PRINT z&\nx% = 200 : y% = x% * 100 : PRINT y%\nEND\nT:\nPRINT \"err\"; ERR; ERL\nRESUME NEXT\n"), Is.EqualTo("err 6  0\ni 0\nerr 6  0\nl 0\n 10000000000\nerr 6  0\nc 0\n 1410065408\ny 30000\n 131070\n 20000"));

  [Test]
  public void Overflow_SwitchedOff_Wraps()
    => Assert.That(Run("$ERROR OVERFLOW ON\n$ERROR OVERFLOW OFF\na% = 32767 : b% = a% + 1 : PRINT b%\n"), Is.EqualTo("-32768"));

  [Test]
  public void Numeric_ACounterPastItsType_IsError6()
    => Assert.That(Run("$ERROR NUMERIC ON\nON ERROR GOTO T\nFOR b? = 253 TO 255 : c% = c% + 1 : NEXT\nA:\nPRINT c%\nEND\nT:\nPRINT \"err\"; ERR; c%\nRESUME A\n"), Is.EqualTo("err 6  3\n 3"));

  [Test]
  public void Numeric_Off_ACounterWraps()
    => Assert.That(Run("FOR b? = 254 TO 255 : c% = c% + 1 : IF c% > 3 THEN EXIT FOR\nNEXT\nPRINT c%; b?\n"), Is.EqualTo(" 4  1"));

  [Test]
  public void Stack_RunawayRecursion_IsError201()
    => Assert.That(Run("$STACK 1024\n$ERROR STACK ON\nDECLARE SUB R(d%)\nON ERROR GOTO T\nR 1\nPRINT \"back\"\nEND\nT:\nPRINT \"err\"; ERR\nRESUME NEXT\nSUB R(d%)\n  SHARED n%\n  n% = d%\n  R d% + 1\nEND SUB\n"), Is.EqualTo("err 201\nback"));

  [Test]
  public void Stack_UnhandledError201_EndsTheProgram()
    => Assert.That(Ended("$STACK 1024\n$ERROR STACK ON\nDECLARE FUNCTION F%(d%)\nPRINT \"start\"\nPRINT F%(1)\nFUNCTION F%(d%)\n  F% = F%(d% + 1)\nEND FUNCTION\n"), Is.EqualTo(("start\nError 201", (int?)3)));

  [Test]
  public void Bounds_AnIndexOutOfTheArray_IsError9()
    => Assert.That(Run("$ERROR BOUNDS ON\nON ERROR GOTO T\nDIM a%(1 TO 3)\ni% = 4 : a%(i%) = 1 : PRINT \"after\"\ni% = 0 : PRINT a%(i%)\nEND\nT:\nPRINT \"err\"; ERR\nRESUME NEXT\n"), Is.EqualTo("err 9\nafter\nerr 9"));

  [Test]
  public void Stack_OfAStackMetastatement_IsItsBytes()
    => Assert.That(Run("$STACK 1024\n$ERROR STACK ON\nDECLARE SUB R(d%)\nON ERROR GOTO T\nR 1\nEND\nT:\nPRINT n%\nEND\nSUB R(d%)\n  SHARED n%\n  n% = d%\n  R d% + 1\nEND SUB\n"), Is.EqualTo(" 102"));

  [Test]
  public void Stack_OfAValueParameter_IsItsSize()
    => Assert.That(Run("$STACK 1024\n$ERROR STACK ON\nDECLARE SUB R(BYVAL d%)\nON ERROR GOTO T\nR 1\nEND\nT:\nPRINT n%\nEND\nSUB R(BYVAL d%)\n  SHARED n%\n  n% = d%\n  R d% + 1\nEND SUB\n"), Is.EqualTo(" 128"));

  [Test]
  public void ErrorAllOn_SwitchesEveryCheckOn()
    => Assert.That(Ended("$ERROR ALL ON\na% = 32767 : b% = a% + 1 : PRINT b%\n"), Is.EqualTo(("Error 6", (int?)3)));

  [Test]
  public void ErrorAllOff_SwitchesEveryCheckOff()
    => Assert.That(Run("$ERROR ALL ON\n$ERROR ALL OFF\na% = 32767 : b% = a% + 1 : PRINT b%\n"), Is.EqualTo("-32768"));

  [TestCase("$ERROR SPEED ON", "$ERROR has no check 'SPEED'")]
  [TestCase("$ERROR ON", "$ERROR takes the checks and ON or OFF")]
  [TestCase("$ERROR BOUNDS", "$ERROR takes the checks and ON or OFF")]
  [TestCase("$ERROR", "$ERROR takes the checks and ON or OFF")]
  public void Error_Malformed_IsRefused(string meta, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", meta + "\nPRINT 1\n"))!;
    Assert.That(exception.Message, Does.Contain("PLY1202").And.Contain(message));
  }

}
