using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The errors of a PowerBASIC program (#2355): <c>ON ERROR</c>, <c>RESUME</c>, <c>ERROR</c>, <c>ERRCLEAR</c>,
/// <c>ERR</c> and <c>ERL</c> on the IR interpreter. The outputs are those of PB-Compiler's portable runtime,
/// captured from <c>pbc --platform x64</c> at Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e.
/// </summary>
[TestFixture]
public sealed class PowerBasicErrorTests {

  /// <summary>Runs a program; the status is <see langword="null"/> where it ends without <c>Exit</c>.</summary>
  private static (string Output, int? Status) Run(string source) {
    var module = PowerBasicRun.Module("T.BAS", source);
    var host = new FixedHost([], new Dictionary<string, string>());
    int? status = null;
    try {
      IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return (host.Output, status);
  }

  private static readonly object?[][] _programs = [
    ["ON ERROR GOTO H\n10 PRINT \"a\"\n20 ERROR 7\n30 PRINT \"b\"; ERR; ERL\nEND\nH:\nPRINT \"h\"; ERR; ERL\nRESUME NEXT\n", "a\nh 7  20 \nb 0  30 \n", null],
    ["ON ERROR GOTO H\nd% = 0\nx% = 10 \\ d%\nPRINT \"x\"; x%; ERR\nEND\nH:\nPRINT \"h\"; ERR\nd% = 2\nRESUME\n", "h 11 \nx 5  0 \n", null],
    ["ON ERROR GOTO H\nERROR 9\nPRINT \"skipped\"\nBack:\nPRINT \"back\"; ERR\nEND\nH:\nPRINT \"h\"; ERR\nRESUME Back\n", "h 9 \nback 0 \n", null],
    ["ON ERROR RESUME NEXT\nERROR 5\nPRINT \"a\"; ERR\nPRINT \"b\"; ERR\nERROR 6\nPRINT \"c\"; ERRCLEAR; ERR\nERROR 7\nERRCLEAR\nPRINT \"d\"; ERR\nON ERROR GOTO 0\nPRINT \"e\"; ERR\nERROR 8\nPRINT \"never\"\n", "a 5 \nb 5 \nc 6  0 \nd 0 \ne 0 \nError 8 \n", 3],
    ["DECLARE SUB Fail(n%)\nON ERROR GOTO H\nPRINT \"start\"\nFail 3\nPRINT \"after\"; ERR\nEND\nH:\nPRINT \"h\"; ERR\nRESUME NEXT\nSUB Fail(n%)\n  PRINT \"in\"; n%\n  ERROR 50 + n%\n  PRINT \"not here\"\nEND SUB\n", "start\nin 3 \nh 53 \nafter 0 \n", null],
    ["DECLARE FUNCTION Safe%(a%, b%)\nPRINT Safe%(10, 2); Safe%(1, 0); Safe%(9, 3)\nEND\nFUNCTION Safe%(a%, b%)\n  ON ERROR GOTO Bad\n  Safe% = a% \\ b%\n  EXIT FUNCTION\nBad:\n  Safe% = -1\n  RESUME Done\nDone:\nEND FUNCTION\n", " 5 -1  3 \n", null],
    ["DIM a%(5)\nON ERROR GOTO H\nFOR i% = 3 TO 5\n  a%(i%) = i%\n  PRINT i%;\nNEXT\nPRINT\nFOR i% = 1 TO 3\n  IF i% = 2 THEN ERROR 12 ELSE PRINT \"i\"; i%\n  SELECT CASE i%\n    CASE 3: ERROR 13\n    CASE ELSE: PRINT \"s\"; i%\n  END SELECT\nNEXT\nGOSUB Sub1\nPRINT \"end\"; ERR\nEND\nSub1:\n  PRINT \"gosub\"\n  ERROR 14\n  PRINT \"in gosub\"\n  RETURN\nH:\nPRINT \"h\"; ERR\nRESUME NEXT\n", " 3  4  5 \ni 1 \ns 1 \nh 12 \ns 2 \ni 3 \nh 13 \ngosub\nh 14 \nin gosub\nend 0 \n", null],
    ["ON ERROR GOTO H\nOPEN \"NONE.DAT\" FOR INPUT AS #1\nPRINT \"x\"\nEND\nH:\nPRINT \"h\"; ERR\nON ERROR GOTO 0\nERROR 61\n", "h 53 \nError 61 \n", 3],
    ["DECLARE SUB Inner()\nON ERROR GOTO Outer\nInner\nPRINT \"main\"; ERR\nEND\nOuter:\nPRINT \"outer\"; ERR\nRESUME NEXT\nSUB Inner\n  ON ERROR GOTO LocalH\n  ERROR 21\n  PRINT \"inner\"; ERR\n  EXIT SUB\nLocalH:\n  PRINT \"local\"; ERR\n  RESUME NEXT\nEND SUB\n", "local 21 \ninner 0 \nmain 0 \n", null],
    ["ON ERROR GOTO H\nn% = 0\n100 n% = n% + 1\n110 IF n% < 3 THEN ERROR 30 + n%\nPRINT \"done\"; n%; ERL\nEND\nH:\nPRINT \"h\"; ERR; ERL\nRESUME 100\n", "h 31  110 \nh 32  110 \ndone 3  110 \n", null],
    // EXIT FAR (#2358): out of every procedure called since EXIT FAR AT, past their handlers
    ["EXIT FAR AT U\nNoisy 2\nPRINT \"no\"\nU:\nPRINT \"unwound\"\nEND\nSUB Noisy(n%)\nIF n% = 0 THEN EXIT FAR\nNoisy n% - 1\nPRINT \"after\"; n%\nEND SUB\n", "unwound\n", null],
    ["S\nPRINT \"back\"\nSUB S\nEXIT FAR AT L\nT\nPRINT \"not\"\nL:\nPRINT \"landed\"; ERR\nEND SUB\nSUB T\nON ERROR GOTO H\nEXIT FAR\nPRINT \"no\"\nEXIT SUB\nH:\nPRINT \"handler\"\nRESUME NEXT\nEND SUB\n", "landed 0 \nback\n", null],
    ["ON ERROR GOTO H\nEXIT FAR AT L\nERROR 5\nPRINT \"x\"\nEND\nL:\nPRINT \"l\"\nEND\nH:\nPRINT \"h\"; ERR\nRESUME NEXT\n", "h 5 \nx\n", null],
    ["EXIT FAR AT A\nEXIT FAR AT B\nS\nA:\nPRINT \"a\"\nEND\nB:\nPRINT \"b\"\nEND\nSUB S\nEXIT FAR\nEND SUB\n", "b\n", null],
    // PB-Compiler's build crashes on an EXIT FAR with nowhere to go; here it ends the program as an error does
    ["PRINT \"a\"\nEXIT FAR\n", "a\nError-32768 \n", 3],
    ["ON ERROR GOTO H\nx# = 1\nDO\n  x# = x# + 1\n  IF x# > 3 THEN ERROR 40\nLOOP UNTIL x# > 5\nPRINT \"x\"; x#\nEND\nH:\nPRINT \"h\"; ERR; x#\nRESUME NEXT\n", "h 40  4 \nh 40  5 \nh 40  6 \nx 6 \n", null],
  ];

  [TestCaseSource(nameof(_programs))]
  public void Program_PrintsWhatPbcsRuntimePrints(string program, string expected, int? status)
    => Assert.That(Run(program), Is.EqualTo((expected, status)));

  private static readonly object?[][] _cases = [
    // RESUME where no error happened is error 20 (PB-Compiler's runtime jumps to nowhere there).
    ["PRINT \"a\"\nRESUME\nPRINT \"b\"\n", "a\nError 20 \n", 3],
    ["ON ERROR GOTO H\nPRINT \"a\"\nEND\nH:\nRESUME NEXT\n", "a\n", null],
    // ERROR in a program without ON ERROR ends it with the number; ERR and ERL read 0 there.
    ["PRINT ERR; ERL; ERRCLEAR\n10 ERROR 5\nPRINT \"never\"\n", " 0  0  0 \nError 5 \n", 3],
    ["ERRCLEAR\nPRINT ERR\n", " 0 \n", null],
    // A handler that is not armed any more leaves the error to the program's end.
    ["ON ERROR GOTO H\nON ERROR GOTO 0\nERROR 7\nH:\nPRINT \"h\"\n", "Error 7 \n", 3],
    // An error of the IR in a procedure without a handler reaches the handler of its caller.
    ["DECLARE SUB S()\nDIM a%(2)\nON ERROR GOTO H\nS\nPRINT \"back\"; ERR\nEND\nH:\nPRINT \"h\"; ERR\nRESUME NEXT\nSUB S\nSHARED a%()\nn% = 3\na%(n%) = 1\nEND SUB\n", "h 9 \nback 0 \n", null],
    // Not handled: the number of an error of the IR; an index outside the array is error 9, as with $ERROR BOUNDS ON.
    ["DIM a%(2)\nON ERROR GOTO 0\nn% = 3\nPRINT a%(n%)\n", "Error 9 \n", 3],
    ["ON ERROR GOTO 0\nn% = 0\nPRINT 1 \\ n%\n", "Error 11 \n", 3],
    // A handler raising another error goes to itself again, armed as it is; RESUME NEXT then goes on after
    // the statement of the handler that failed, and the next RESUME has no error to resume from: error 20, handled too.
    ["ON ERROR GOTO H\nERROR 1\nPRINT \"end\"\nEND\nH:\nPRINT ERR;\nIF ERR < 3 THEN ERROR ERR + 1\nRESUME NEXT\n", " 1  2  3  20 ", null],
    // READ past the last DATA item is error 4, and the target keeps its value.
    ["DATA 1\nREAD a, b\n", "Error 4 \n", 3],
    ["DATA 1\nb = 7\nON ERROR RESUME NEXT\nREAD a, b\nPRINT a; b; ERR\n", " 1  7  4 \n", null],
    // REDIM PRESERVE changes the last dimension only: another is error 9, unless the array has no elements.
    ["REDIM a%(1 TO 2, 1 TO 2)\nb% = 3\nREDIM PRESERVE a%(1 TO b%, 1 TO 2)\n", "Error 9 \n", 3],
    ["REDIM a%(1 TO 2, 1 TO 2)\nREDIM PRESERVE a%(0 TO 2, 1 TO 2)\n", "Error 9 \n", 3],
    ["REDIM a%(1 TO 2, 1 TO 2)\nREDIM PRESERVE a%(1 TO 2, 1 TO 5)\nPRINT UBOUND(a%, 2)\n", " 5 \n", null],
    ["REDIM a%(1 TO 2, 1 TO 2)\nERASE a%\nREDIM PRESERVE a%(1 TO 3, 1 TO 2)\nPRINT UBOUND(a%, 1)\n", " 3 \n", null],
    // ON ERROR RESUME NEXT around a statement that fails inside a loop and a single-line IF, whose next statement runs (pbc x64)
    ["ON ERROR RESUME NEXT\nFOR i% = 1 TO 3\nIF i% = 2 THEN ERROR 9: PRINT \"next\"\nPRINT i%; ERR\nNEXT\n", " 1  0 \nnext\n 2  9 \n 3  9 \n", null]
  ];

  [TestCaseSource(nameof(_cases))]
  public void Program_HandlesItsErrors(string program, string expected, int? status)
    => Assert.That(Run(program), Is.EqualTo((expected, status)));

}
