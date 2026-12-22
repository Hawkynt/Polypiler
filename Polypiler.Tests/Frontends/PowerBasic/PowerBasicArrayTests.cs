using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Arrays passed to procedures and the array fields of a <c>TYPE</c> (#2356) on the IR interpreter. The programs
/// that PB-Compiler's runtime runs alike are fixtures under <c>tests/fixtures/powerbasic/arrays</c>; these are the
/// cases it does not: a resize that a callee forwards on reaches the caller, an element of an array field passed
/// by reference is written by the callee, as every other variable is, and a subscript out of the bounds of an
/// array field is error 9, as one of an array is (PB-Compiler's x64 runtime reads past the field there).
/// </summary>
[TestFixture]
public sealed class PowerBasicArrayTests {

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

  private static readonly object?[][] _cases = [
    // A procedure that forwards the array to itself and resizes it: every resize reaches the caller.
    ["REDIM d&(1 TO 2)\nDeep d&(), 3\nPRINT LBOUND(d&); UBOUND(d&); d&(5)\nSUB Deep(a&(), n%)\n  IF n% = 0 THEN EXIT SUB\n  REDIM PRESERVE a&(1 TO UBOUND(a&) + 1)\n  a&(UBOUND(a&)) = n% * 100\n  Deep a&(), n% - 1\nEND SUB\n", " 1  5  100 \n", null],
    // A recursion that never resizes takes the array by value, which shares its elements.
    ["DIM a%(3)\nCount a%(), 3\nPRINT a%(1); a%(3)\nSUB Count(t%(), n%)\n  IF n% = 0 THEN EXIT SUB\n  t%(n%) = n% * 2\n  Count t%(), n% - 1\nEND SUB\n", " 2  6 \n", null],
    // Two procedures that pass the array to each other, one of which resizes it, also without the parentheses;
    // the caller's array, declared with constant bounds, is a dynamic one for it.
    ["DIM a%(1)\nPing a%(), 2\nPRINT UBOUND(a%)\nSUB Ping(p%(), n%)\n  IF n% > 0 THEN Pong p%, n%\nEND SUB\nSUB Pong(q%(), n%)\n  REDIM q%(UBOUND(q%, 1) + 1)\n  Ping q%(), n% - 1\nEND SUB\n", " 3 \n", null],
    // The rank of a parameter that only LBOUND and UBOUND name, of the array with and without parentheses.
    ["DIM m%(1 TO 2, 3 TO 5)\nPRINT Span%(m%())\nFUNCTION Span%(g%())\n  DIM h%(1)\n  Span% = UBOUND(g%(), 2) - LBOUND(g%, 2) + UBOUND(h%, 1)\nEND FUNCTION\n", " 3 \n", null],
    // A FUNCTION of an array in an expression, with a string array and two dimensions.
    ["DIM m$(1 TO 2, 0 TO 1)\nm$(2, 1) = \"ab\"\nPRINT Width%(m$()) + 1\nFUNCTION Width%(g$())\n  Width% = LEN(g$(UBOUND(g$, 1), UBOUND(g$, 2))) * UBOUND(g$, 1)\nEND FUNCTION\n", " 5 \n", null],
    // An element of an array field passed by reference with a constant subscript.
    ["TYPE R\n  id AS INTEGER\n  v(3) AS INTEGER\nEND TYPE\nDIM b AS R\nb.v(2) = 3\nTwice b.v(2)\nPRINT b.v(2)\nSUB Twice(x%)\n  x% = x% * 2\nEND SUB\n", " 6 \n", null],
    // A variable subscript out of the bounds of an array field is error 9.
    ["TYPE R\n  v(1 TO 3) AS INTEGER\nEND TYPE\nDIM b AS R\nON ERROR GOTO H\nk% = 4\nPRINT b.v(k%)\nk% = 0\nb.v(k%) = 1\nPRINT \"after\"\nEND\nH:\nPRINT \"error\"; ERR\nRESUME NEXT\n", "error 9 \nerror 9 \nafter\n", null],
    // A subscript of an array field held in a LONG variable, read and written.
    ["TYPE R\n  v(1 TO 3) AS LONG\nEND TYPE\nDIM b AS R\nk& = 2\nb.v(k&) = 70000\nPRINT b.v(k&) + b.v(1)\n", " 70000 \n", null],
    // Each dimension of an array field is checked on its own, not only the element it reaches.
    ["TYPE R\n  g(1 TO 2, 1 TO 2) AS BYTE\nEND TYPE\nDIM b AS R\nON ERROR GOTO H\ni% = 1: j% = 3\nb.g(i%, j%) = 5\nPRINT b.g(2, 1)\nEND\nH:\nPRINT \"error\"; ERR\nRESUME NEXT\n", "error 9 \n 0 \n", null],
    // Array fields of the elements of an array of records, written and read by variable subscripts; LEN of the record.
    ["TYPE P\n  x(2) AS SINGLE\n  n AS STRING * 2\nEND TYPE\nDIM ps(1 TO 2) AS P\nFOR i% = 1 TO 2\n  FOR j% = 0 TO 2\n    ps(i%).x(j%) = i% * 10 + j%\n  NEXT\nNEXT\nSWAP ps(1).x(0), ps(2).x(2)\nINCR ps(2).x(1)\nPRINT ps(1).x(0); ps(2).x(1); ps(2).x(2); LEN(ps(1))\n", " 22  22  10  14 \n", null],
    // A record whose array field holds records, passed whole to a SUB by reference.
    ["TYPE C\n  k AS INTEGER\nEND TYPE\nTYPE R\n  c(1) AS C\nEND TYPE\nDIM r AS R\nSet r\nPRINT r.c(0).k; r.c(1).k\nSUB Set(q AS R)\n  FOR i% = 0 TO 1\n    q.c(i%).k = i% + 7\n  NEXT\nEND SUB\n", " 7  8 \n", null],
  ];

  [TestCaseSource(nameof(_cases))]
  public void Program_PassesAndIndexesArrays(string program, string expected, int? status)
    => Assert.That(Run(program), Is.EqualTo((expected, status)));

}
