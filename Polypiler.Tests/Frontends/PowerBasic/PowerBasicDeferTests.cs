using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>DEFER statement</c> (#4194), as PB-Compiler's docs/PB36-LANGUAGE.md ("DEFER") specifies it: the
/// statement runs when the enclosing block exits, normally or while a fault unwinds, several last-in-first-out.
/// Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program, except where a
/// case says otherwise.
/// </summary>
[TestFixture]
public sealed class PowerBasicDeferTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source) {
    var result = Import(source, "pb36");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    } catch (IrExitException) {
      // END ends the program.
    }

    return PowerBasicRun.Normalized(host.Output);
  }

  private static void AssertRefused(string program, string dialect, string message) {
    var result = Import(program, dialect);
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("SUB Work()\n  DEFER PRINT \"closed\"\n  PRINT \"working\"\nEND SUB\nWork\nPRINT \"main\"\n", "working\nclosed\nmain")]
  [TestCase("SUB Work()\n  DEFER PRINT \"a\"\n  PRINT \"one\"\n  DEFER PRINT \"b\"\n  PRINT \"two\"\nEND SUB\nWork\n", "one\ntwo\nb\na")]
  [TestCase("DEFER PRINT \"last\"\nPRINT \"first\"\n", "first\nlast")]
  [TestCase("SUB Work(BYVAL n AS INTEGER)\n  IF n THEN\n    DEFER PRINT \"if-exit\"\n    PRINT \"in if\"\n  END IF\n  PRINT \"after\"\nEND SUB\nWork 1\nWork 0\n", "in if\nif-exit\nafter\nafter")]
  [TestCase("SUB Work()\n  DEFER PRINT \"cleanup\"\n  PRINT \"before\"\n  ERROR 5\n  PRINT \"never\"\nEND SUB\nON ERROR GOTO h\nWork\nPRINT \"back\"\nEND\nh:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "before\ncleanup\nerr 5\nback")]
  [TestCase("FUNCTION F() AS INTEGER\n  DEFER PRINT \"d\"\n  F = 3\nEND FUNCTION\nPRINT F\n", "d\n 3")]
  [TestCase("SUB Work()\n  FOR i% = 1 TO 2\n    DEFER PRINT \"i\"; i%\n    PRINT \"body\"; i%\n  NEXT\nEND SUB\nWork\n", "body 1\ni 1\nbody 2\ni 2")]
  public void ADeferredStatement_RunsWhenItsBlockExits(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>pbc skips the deferred statement on EXIT SUB (PB-Compiler#1024); the specification runs it, as here.</summary>
  [Test]
  public void ADeferredStatement_RunsOnExitSub()
    => Assert.That(Run("SUB Work()\n  DEFER PRINT \"closed\"\n  PRINT \"working\"\n  EXIT SUB\nEND SUB\nWork\nPRINT \"main\"\n"), Is.EqualTo("working\nclosed\nmain"));

  [TestCase("SUB Work()\n  DEFER\nEND SUB\n", "pb36", "")]
  [TestCase("SUB Work()\n  DEFER PRINT \"closed\"\n  PRINT \"working\"\nEND SUB\nWork\nPRINT \"main\"\n", "pb35", "DEFER needs the pb36 dialect")]
  [TestCase("SUB Work()\n  DEFER PRINT \"x\"\n  GOTO e\ne:\nEND SUB\nWork\n", "pb36", "DEFER in a body that jumps")]
  public void AWrongDefer_IsRefused(string program, string dialect, string message)
    => AssertRefused(program, dialect, message);
}
