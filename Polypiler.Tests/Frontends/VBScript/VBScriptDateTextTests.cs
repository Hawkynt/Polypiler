using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A text read as a date (#1970): <c>CDate</c>, the parts of a date, <c>DateAdd</c> and
/// <c>DateDiff</c> read a text as oleaut32's <c>VarDateFromStr</c> does in en-US, where a script
/// always runs, and <c>CDate</c> reads a text that is no date as a number. Each script runs in the
/// interpreter and under cscript, Microsoft's on Windows and Wine's elsewhere; the rows of
/// <c>_scripts</c> both give alike, those of <c>_windows</c> Microsoft's alone.
/// </summary>
[TestFixture]
public sealed class VBScriptDateTextTests {

  /// <summary>A loop that writes each text with the days of its date.</summary>
  private static string Days(params string[] texts)
    => "Dim c\nFor Each c In Array(\"" + string.Join("\", \"", texts) + "\")\n  WScript.Echo c & \" \" & CDbl(CDate(c))\nNext\n";

  /// <summary>A loop that writes each text with the error that reading it raises.</summary>
  private static string Errors(params string[] texts)
    => "Dim c, x\nOn Error Resume Next\nFor Each c In Array(\"" + string.Join("\", \"", texts) + "\")\n  Err.Clear\n  x = CDate(c)\n  WScript.Echo c & \" \" & Err.Number\nNext\n";

  /// <summary>The script and the lines cscript writes.</summary>
  private static readonly object[] _scripts = [
    // Happy path: the issue's lines, a date, a date with a time, a time of the 12-hour clock.
    new object[] { "WScript.Echo CDbl(CDate(\"1/1/2026\")) & \" \" & Year(\"12/31/2025 23:59:59\") & \" \" & CDbl(CDate(\"1/2/2026 1:05 PM\"))\nWScript.Echo Year(\"1/1/2026\") & \" \" & CDbl(CDate(\"1/1/2026 0:01\") + 1)\n", "46023 2025 46024.5451388889\n2026 46024.0006944444" },
    // Errors: no date, a day or a month too large, the 29th of February outside a leap year, an hour of 24, a year past 9999,
    // a trailing comma, the points of a German date, three separators, seven numbers, a time separator first and last, AM after a date.
    new object[] { Errors("abc", "13/45/2026", "2/29/2025", "24:00", "1/1/10000", "1/1/2026,", "1.2.2026", "1/2/3/4", "1 2 3 4 5 6 7", ":1", "1:", "10:20 1/2/2026 PM"),
      "abc 13\n13/45/2026 13\n2/29/2025 13\n24:00 13\n1/1/10000 13\n1/1/2026, 13\n1.2.2026 13\n1/2/3/4 13\n1 2 3 4 5 6 7 13\n:1 13\n1: 13\n10:20 1/2/2026 PM 13" },
    // Boundaries: the first and the last day a Date holds, the 29th of February of a leap year, a date before 1899-12-30 with a time, the two-digit years either side of 49/50.
    new object[] { Days("1/1/100", "12/31/9999", "2/29/2024", "1/1/1899 6:00", "1/2/30", "1/2/49", "1/2/50", "1/2/99"),
      "1/1/100 -657434\n12/31/9999 2958465\n2/29/2024 45351\n1/1/1899 6:00 -363.25\n1/2/30 47485\n1/2/49 54425\n1/2/50 18265\n1/2/99 36162" },
    // Equivalence: the orders a date is found in when month first gives none, and month names.
    new object[] { Days("13/1/2026", "31/12/2025", "2026-03-04", "2026/3/4", "Jan 5, 2026", "5 January 2026", "March 2026", "3/2026", "  1/1/2026  "),
      "13/1/2026 46035\n31/12/2025 46022\n2026-03-04 46085\n2026/3/4 46085\nJan 5, 2026 46027\n5 January 2026 46027\nMarch 2026 46082\n3/2026 46082\n  1/1/2026   46023" },
    // Equivalence: where the time stands, with and without separators, and the hours of AM and PM.
    new object[] { Days("1:05 PM 1/2/2026", "12 AM", "12:00:00 PM", "1/2/2026 10:20:30", "1 2 2026 10:20", "1 2 2026 10:20:30", "2026 1 2 3 PM", "3 PM 1 2 2026", "10:20:30 1/2/2026", "1/2/2026 3 PM", "3 PM 1/2/2026"),
      "1:05 PM 1/2/2026 46024.5451388889\n12 AM 0\n12:00:00 PM 0.5\n1/2/2026 10:20:30 46024.4309027778\n1 2 2026 10:20 46024.4305555556\n1 2 2026 10:20:30 46024.4309027778\n2026 1 2 3 PM 46024.625\n3 PM 1 2 2026 46024.625\n10:20:30 1/2/2026 46024.4309027778\n1/2/2026 3 PM 46024.625\n3 PM 1/2/2026 46024.625" },
    // Equivalence: a time alone, a number with a point read as a time, a number alone read as a number.
    new object[] { "WScript.Echo Hour(\"0:01\") & \" \" & Minute(\"0:01\") & \" \" & Hour(\"12:30 am\") & \" \" & Minute(\"12:30 am\") & \" \" & Hour(\"10:20:30\") & Minute(\"10:20:30\") & Second(\"10:20:30\") & \" \" & Hour(\"1.5\") & \" \" & Minute(\"1.5\") & \" \" & CDbl(CDate(\"45000\"))\n",
      "0 1 0 30 102030 1 5 45000" },
    // Equivalence: a text in a Variant, date arithmetic, DateDiff, Weekday and Day; a date of two numbers in the current year.
    new object[] { "Dim v\nv = \"1/31/2026\"\nWScript.Echo CDbl(CDate(v) + 1) & \" \" & Month(\"3/4\") & \" \" & Weekday(\"1/5/2026\") & \" \" & DateDiff(\"d\", \"1/1/2026\", v) & \" \" & Day(v)\n",
      "46054 3 2 30 31" },
  ];

  /// <summary>
  /// A loop that writes each text with the days of its date and the error reading it raised, the
  /// days 0 where it raised one.
  /// </summary>
  private static string Read(params string[] texts)
    => "Dim c, x\nOn Error Resume Next\nFor Each c In Array(\"" + string.Join("\", \"", texts) + "\")\n  Err.Clear\n  x = 0\n  x = CDbl(CDate(c))\n  WScript.Echo c & \" \" & x & \" \" & Err.Number\nNext\n";

  /// <summary>
  /// The script and the lines Microsoft's cscript writes, where Wine's reads otherwise: Wine knows the
  /// names of the days and only whole or three-letter month names, tries year, month, day before day,
  /// month, year around a month name and year, day, month among three numbers, and steps over the
  /// character after an <c>A</c> or a <c>P</c>.
  /// </summary>
  private static readonly object[] _windows = [
    // A month name between two numbers: day, month, year first, then year, month, day.
    new object[] { Read("1-Jan-26", "26-Jan-1", "1 Jan 26", "26 Jan 1", "Jan-1-26", "Jan 26 1", "2026 Jan 5", "5 2026 Jan"),
      "1-Jan-26 46023 0\n26-Jan-1 36917 0\n1 Jan 26 46023 0\n26 Jan 1 36917 0\nJan-1-26 46023 0\nJan 26 1 36917 0\n2026 Jan 5 46027 0\n5 2026 Jan 46027 0" },
    // A month name is any start of three letters or more of one; a day name, a word of two letters and one of no month are none.
    new object[] { Read("Sept 1 2026", "Janu 5 2026", "Septx 1 2026", "Monday, January 5, 2026", "Mon 1/2/2026", "Mo 1/2/2026"),
      "Sept 1 2026 46266 0\nJanu 5 2026 46027 0\nSeptx 1 2026 0 13\nMonday, January 5, 2026 0 13\nMon 1/2/2026 0 13\nMo 1/2/2026 0 13" },
    // A and P alone, at the end of the text too; three numbers are no year, day, month.
    new object[] { Read("1 p", "1:05 p", "1 px", "1/2/2026 1 p", "1/2/2026 13 pm", "1/2/2026 1 am 2", "2026 13 1", "2026 1 13", "13 1 2026", "1 2 3"),
      "1 p 0.541666666666667 0\n1:05 p 0.545138888888889 0\n1 px 0 13\n1/2/2026 1 p 46024.5416666667 0\n1/2/2026 13 pm 46024.5416666667 0\n1/2/2026 1 am 2 0 13\n2026 13 1 0 13\n2026 1 13 46035 0\n13 1 2026 46035 0\n1 2 3 37623 0" },
    // The orders tried: day, year, month after a month name; year, month, day before day, month, year; a word of two letters or a lone A is no date.
    new object[] { Read("5 6 Jan", "6 5 Jan", "13 1 12", "13 12 1", "1 13 12", "Jan 13 12", "13 Jan 12", "12 Jan 13", "Mar", "Ma 1 2026", "a 1"),
      "5 6 Jan 38722 0\n6 5 Jan 38358 0\n13 1 12 41286 0\n13 12 1 41609 0\n1 13 12 40921 0\nJan 13 12 40921 0\n13 Jan 12 40921 0\n12 Jan 13 41286 0\nMar 0 13\nMa 1 2026 0 13\na 1 0 13" },
  ];

  [TestCaseSource(nameof(_scripts))]
  [TestCaseSource(nameof(_windows))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_windows))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints_OnWindows(string script, string cscript) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript reads these otherwise; Microsoft's cscript on Windows is the reference.");
    Assert.That(CScriptHost.Lines(script, "vbs-datetext").Output, Is.EqualTo(cscript));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-datetext").Output, Is.EqualTo(cscript));

  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    return host.Output.TrimEnd('\n');
  }

}
