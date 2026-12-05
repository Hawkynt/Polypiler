using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A <c>Variant</c> that holds an array beyond its procedure (#1822): in a variable of the module, as
/// an argument and as a result. Microsoft's cscript is the reference; a row Wine's cscript answers
/// otherwise carries its value and runs under cscript on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptVariantArraysOutsideTests {

  /// <summary>The script, the lines cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    // A variable of the module.
    new object?[] { "Dim arr\narr = Array(\"a\", \"b\")\nWScript.Echo UBound(arr) - LBound(arr) + 1\n", "2", null },
    new object?[] { "Dim arr\nSub Fill()\n  arr = Array(\"a\", \"b\", \"c\")\nEnd Sub\nFill\nWScript.Echo UBound(arr) & arr(2)\n", "2c", null },
    new object?[] { "Dim t\nt = Split(\"a,b,c\", \",\")\nWScript.Echo UBound(t) & t(1)\n", "2b", null },
    new object?[] { "arr = Array(1, 2)\narr(1) = 7\nWScript.Echo arr(0) + arr(1)\n", "8", null },
    // A parameter.
    new object?[] { "Function Mean(a)\n  Dim i, s\n  For i = LBound(a) To UBound(a) : s = s + a(i) : Next\n  Mean = s / (UBound(a) - LBound(a) + 1)\nEnd Function\nWScript.Echo Mean(Array(3, 1, 5))\n", "3", null },
    new object?[] { "Function Count(a)\n  Count = UBound(a) + 1\nEnd Function\nDim x\nx = Split(\"p q\", \" \")\nWScript.Echo Count(x) & Count(Array())\n", "20", null },
    new object?[] { "Function Total(a)\n  Dim v\n  For Each v In a : Total = Total + v : Next\nEnd Function\nWScript.Echo Total(Array(1, 2, 3))\n", "6", null },
    new object?[] { "Function Joined(a)\n  Joined = Join(a, \"-\")\nEnd Function\nWScript.Echo Joined(Array(\"x\", \"y\"))\n", "x-y", null },
    // A result.
    new object?[] { "Function Pair(x)\n  Pair = Array(x, -x)\nEnd Function\nDim p\np = Pair(3)\nWScript.Echo p(0) & \",\" & p(1)\n", "3,-3", null },
    new object?[] { "Function Pair(x)\n  Pair = Array(x, -x)\nEnd Function\nWScript.Echo UBound(Pair(3))\n", "1", null },
    // A ByRef argument shares the array; an assignment copies it.
    new object?[] { "Sub SetFirst(a)\n  a(0) = 9\nEnd Sub\nDim x\nx = Array(1, 2)\nSetFirst x\nWScript.Echo x(0)\n", "9", null },
    new object?[] { "Dim x, y\nx = Array(1, 2)\ny = x\ny(0) = 9\nWScript.Echo x(0) & y(0)\n", "19", null },
    // A value that holds no array.
    new object?[] { "Function U(a)\n  U = UBound(a)\nEnd Function\nOn Error Resume Next\nDim r\nr = U(5)\nWScript.Echo Err.Number\n", "13", null },
    new object?[] { "Function E(a)\n  E = a(0)\nEnd Function\nOn Error Resume Next\nDim r\nr = E(5)\nWScript.Echo Err.Number\n", "13", null },
    new object?[] { "Function U(a)\n  U = UBound(a)\nEnd Function\nWScript.Echo U(Array(1)) & U(Split(\"\"))\n", "0-1", null },
    new object?[] { "Function E(a)\n  E = a(5)\nEnd Function\nOn Error Resume Next\nDim r\nr = E(Array(1))\nWScript.Echo Err.Number\n", "9", null },
    new object?[] { "Function J(a)\n  J = Join(a)\nEnd Function\nOn Error Resume Next\nDim r\nr = J(5)\nWScript.Echo Err.Number & \"|\" & J(Array(1, 2))\n", "13|1 2", null },
    // For Each over a value that holds no array: 451, and 438 over an object.
    new object?[] { "Function T(a)\n  Dim v\n  For Each v In a : T = T + v : Next\nEnd Function\nOn Error Resume Next\nDim r\nr = T(5)\nWScript.Echo Err.Number & \"|\" & T(Array(1, 2))\n", "451|3", null },
    new object?[] { "Class C\nEnd Class\nFunction T(a)\n  Dim v\n  For Each v In a : T = T + v : Next\nEnd Function\nOn Error Resume Next\nDim r, o\nSet o = New C\nr = T(o)\nWScript.Echo Err.Number & \"|\" & T(Array(4))\n", "438|4", null },
    // A module variable only literals and operators give stays narrow.
    new object?[] { "Dim g, t\ng = (5)\nt = Array(g, g + 1)\nWScript.Echo g + t(1)\n", "11", null },
    // An operator on a value that holds an array.
    new object?[] { "Function Ops(a)\n  On Error Resume Next\n  Dim r, s\n  r = a + Empty : s = s & Err.Number : Err.Clear\n  r = Empty + a : s = s & Err.Number : Err.Clear\n  r = a + 1 : s = s & Err.Number : Err.Clear\n  r = a & \"\" : s = s & Err.Number : Err.Clear\n  r = (a = 1) : s = s & Err.Number : Err.Clear\n  r = Not a : s = s & Err.Number : Err.Clear\n  r = a And 1 : s = s & Err.Number : Err.Clear\n  r = -a : s = s & Err.Number : Err.Clear\n  Ops = s\nEnd Function\nWScript.Echo Ops(Array(1))\n", "1313131313131313", "458458458458131345813" },
    // A procedure that assigns an array to its ByRef parameter.
    new object?[] { "Sub Fill(a)\n  a = Array(4, 5)\nEnd Sub\nFunction F()\n  Dim x\n  Fill x\n  F = UBound(x) & x(1)\nEnd Function\nWScript.Echo F()\n", "15", null },
    new object?[] { "Dim g\nSub Fill(a)\n  a = Split(\"p,q,r\", \",\")\nEnd Sub\nFill g\nWScript.Echo UBound(g) & g(2)\n", "2r", null },
    // A function whose result is a module variable that holds an array.
    new object?[] { "Dim g\ng = Array(7, 8)\nFunction Fetch()\n  Fetch = g\nEnd Function\nDim y\ny = Fetch()\ny(0) = 1\nWScript.Echo UBound(Fetch()) & g(0) & y(0)\n", "171", null },
    // A bound of For from outside, which may hold an array: 13 where it does.
    new object?[] { "Dim a\na = Array(1)\nFunction L(n)\n  Dim i\n  For i = 1 To n : L = L + i : Next\nEnd Function\nWScript.Echo L(3)\n", "6", null },
    new object?[] { "Function LP(n)\n  Dim i\n  For i = 1 To n : LP = LP & i & \" \" : Next\nEnd Function\nDim a\na = Split(LP(3))\nWScript.Echo UBound(a)\n", "3", null },
    new object?[] { "Dim a\na = Array(1)\nFunction L(n)\n  Dim i\n  For i = n To 2 : L = L + i : Next\nEnd Function\nOn Error Resume Next\nDim r\nr = L(a)\nWScript.Echo Err.Number & \"|\" & L(\"1\")\n", "13|3", "458|3" },
    // Nested arrays and For Each over a module variable.
    new object?[] { "Dim m\nm = Array(Array(1, 2), Array(3))\nDim s, row\nFor Each row In m : s = s & UBound(row) : Next\nWScript.Echo s\n", "10", null },
    new object?[] { "Dim t, v, s\nt = Array(\"a\", \"b\")\nFor Each v In t : s = s & v : Next\nWScript.Echo s & TypeName(t) & VarType(t) & IsArray(t)\n", "abVariant()8204True", null },
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript, string? wine)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(CScript(script), Is.EqualTo((0, cscript)));
  }

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    var instance = IrInterpreter.Instantiate(result.Module!, lines.Add);
    instance.Call("Main");
    return string.Join("\n", lines);
  }

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-arrays-outside", keepEmpty: true);

}
