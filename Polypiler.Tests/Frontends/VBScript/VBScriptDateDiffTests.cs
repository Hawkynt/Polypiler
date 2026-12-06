using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>DateDiff</c> (#1968): the interval boundaries between two dates, as Microsoft's reference
/// describes them. Each script runs in the interpreter and under cscript, Microsoft's on Windows and
/// Wine's elsewhere, which implements <c>DateDiff</c> alike.
/// </summary>
[TestFixture]
public sealed class VBScriptDateDiffTests {

  /// <summary>Every interval between two dates, each followed by a space.</summary>
  private const string Rows = """
    Function Row(a, b)
      Dim k, r
      For Each k In Array("yyyy", "q", "m", "y", "d", "w", "ww", "h", "n", "s")
        r = r & DateDiff(k, a, b) & " "
      Next
      Row = r
    End Function

    Function D(y, m, dd, h, n, s)
      D = DateSerial(y, m, dd) + TimeSerial(h, n, s)
    End Function

    """;

  /// <summary>The script and the lines cscript writes.</summary>
  private static readonly object[] _scripts = [
    // Happy path: dates years apart, in every interval.
    new object[] { Rows + "WScript.Echo Row(D(2020, 3, 15, 8, 0, 0), D(2026, 11, 2, 17, 45, 30))\n", "6 27 80 2423 2423 346 346 58161 3489705 209382330 " },
    // Boundaries: one second across New Year, and swapped; a date before 1899-12-30, whose time runs forward from its midnight.
    new object[] { Rows + "WScript.Echo Row(D(2025, 12, 31, 23, 59, 59), D(2026, 1, 1, 0, 0, 0))\nWScript.Echo Row(D(2026, 1, 1, 0, 0, 0), D(2025, 12, 31, 23, 59, 59))\n", "1 1 1 1 1 0 0 1 1 1 \n-1 -1 -1 -1 -1 0 0 -1 -1 -1 " },
    new object[] { Rows + "WScript.Echo Row(-1.25, 5 / 24)\n", "0 0 0 1 1 0 0 23 1380 82800 " },
    // A Saturday to a Sunday: a week begun where Sunday is the first day (1, the default, and 0, the system's), none where Monday is.
    new object[] { Rows + "WScript.Echo Row(D(2026, 1, 3, 0, 0, 0), D(2026, 1, 4, 0, 0, 0)) & DateDiff(\"ww\", D(2026, 1, 3, 0, 0, 0), D(2026, 1, 4, 0, 0, 0), 2) & DateDiff(\"ww\", D(2026, 1, 4, 0, 0, 0), D(2026, 1, 5, 0, 0, 0), 2) & DateDiff(\"ww\", D(2026, 1, 4, 0, 0, 0), D(2026, 1, 5, 0, 0, 0), 1) & DateDiff(\"ww\", D(2026, 1, 3, 0, 0, 0), D(2026, 1, 4, 0, 0, 0), 0)\n", "0 0 0 1 1 0 1 24 1440 86400 0101" },
    // Equivalence: dates as numbers, an interval in upper case, a fifth argument, the result a Long.
    new object[] { "WScript.Echo DateDiff(\"S\", 46023, 46023 + 1 / 1440) & \" \" & DateDiff(\"d\", 1, 3.9) & \" \" & DateDiff(\"D\", -1.25, 0.5) & \" \" & DateDiff(\"d\", 1, 9, 1, 1) & \" \" & TypeName(DateDiff(\"s\", 0, 1))\n", "60 2 1 8 Long" },
    // The corpus's form: the seconds a run took.
    new object[] { "Dim t1, t2\nt1 = DateSerial(2026, 1, 1) + TimeSerial(10, 0, 0)\nt2 = DateSerial(2026, 1, 1) + TimeSerial(10, 2, 5)\nWScript.Echo \"Elapse Time: \" & DateDiff(\"s\", t1, t2) & \" seconds\"\n", "Elapse Time: 125 seconds" },
    // Errors: an interval it has not (5), a string that is no date (13); a Null date gives Null.
    new object[] { "Dim x, n\nOn Error Resume Next\nx = DateDiff(\"x\", 1, 2) : WScript.Echo Err.Number : Err.Clear\nx = DateDiff(\"s\", \"abc\", 2) : WScript.Echo Err.Number : Err.Clear\nn = Null\nx = DateDiff(\"s\", n, 2) : WScript.Echo Err.Number & TypeName(x) : Err.Clear\nx = DateDiff(\"s\", 2, n) : WScript.Echo Err.Number & TypeName(x)\n", "5\n13\n0Null\n0Null" },
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-datediff"), Is.EqualTo((0, cscript)));

  /// <summary>Fewer than three arguments or more than five are no call of <c>DateDiff</c>.</summary>
  [TestCase("x = DateDiff(\"s\", 1)\n")]
  [TestCase("x = DateDiff(\"s\", 1, 2, 1, 1, 1)\n")]
  public void AWrongCount_IsRefused(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("DateDiff takes 3 or 4 or 5 arguments"));
  }

  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    return host.Output.TrimEnd('\n');
  }

}
