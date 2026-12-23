using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The operands of an expression run left to right (#1925): a call to the left of one that the
/// translation keeps in a temporary - the argument of a built-in function, a method's receiver, an
/// argument passed to a procedure - still runs first. Each row mixes calls that echo with one construct;
/// Wine's cscript prints what each row expects.
/// </summary>
[TestFixture]
public sealed class VBScriptEvaluationOrderTests {

  /// <summary>A function that echoes its argument.</summary>
  private const string Functions = """
    Function F(n)
      F = n
      WScript.Echo "c" & n
    End Function

    """;

  /// <summary><see cref="Functions"/> with a class whose method echoes its argument, a function that changes a variable, a procedure and a function of two parameters.</summary>
  private const string Head = Functions + """
    Class K
      Public Function M(n)
        M = n
        WScript.Echo "m" & n
      End Function
      Public Function Two(p, q)
        Two = p & "/" & q
      End Function
    End Class
    Dim v
    Function Bump()
      v = 2
      Bump = "x"
    End Function
    Sub S(p, q)
      WScript.Echo p & "/" & q
    End Sub
    Function G(p, q)
      G = p & "/" & q
    End Function
    Set o = New K

    """;

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The issue's row: concatenation with a built-in's Variant argument.
    new object[] { Head + "WScript.Echo F(1) & \"|\" & Len(F(22))\n", "c1\nc22\n1|2" },
    // Arithmetic, a comparison of each kind, and a logical operator.
    new object[] { Head + "WScript.Echo F(3) + Abs(F(4))\n", "c3\nc4\n7" },
    new object[] { Head + "WScript.Echo F(5) < Len(F(66))\n", "c5\nc66\n0" },
    new object[] { Head + "WScript.Echo F(1) = Len(F(22))\n", "c1\nc22\n0" },
    new object[] { Head + "WScript.Echo F(1) And Len(F(22))\n", "c1\nc22\n0" },
    // The Array function and a chain of built-ins.
    new object[] { Head + "x = Array(F(7), UCase(F(8)))\n", "c7\nc8" },
    new object[] { Head + "WScript.Echo F(\"a\") & UCase(F(\"b\")) & LCase(F(\"c\"))\n", "ca\ncb\ncc\naBc" },
    // Methods: the receiver of the right one is a temporary.
    new object[] { Head + "WScript.Echo o.M(9) & Len(o.M(10))\n", "m9\nm10\n92" },
    // The arguments of a built-in.
    new object[] { Head + "WScript.Echo Mid(F(\"abc\"), Len(F(22)))\n", "cabc\nc22\nbc" },
    // Array indexes, in a script without a class (#1912 gives the elements of one).
    new object[] { Functions + "a = Array(1, 2, 3)\nWScript.Echo a(F(1)) + a(Len(F(2)))\n", "c1\nc2\n4" },
    // The arguments of a procedure, ByRef by default, and of a function.
    new object[] { Head + "S F(1), Len(F(22))\n", "c1\nc22\n1/2" },
    new object[] { Head + "WScript.Echo G(F(1), Len(F(22)))\n", "c1\nc22\n1/2" },
    // The arguments of a method, bound and late.
    new object[] { Head + "WScript.Echo o.Two(F(1), Len(F(22)))\n", "c1\nc22\n1/2" },
    new object[] { Head + "Class J\n  Public Function Two(p, q)\n    Two = q & \"\\\" & p\n  End Function\nEnd Class\nSub L(r)\n  WScript.Echo r.Two(F(1), Len(F(22)))\nEnd Sub\nL o\nL New J\n", "c1\nc22\n1/2\nc1\nc22\n2\\1" },
    // The receiver Nothing raises 424 when the method is called, after its arguments ran.
    new object[] { Head + "Dim n\nSet n = Nothing\nOn Error Resume Next\nWScript.Echo n.Two(F(1), Len(F(22)))\nWScript.Echo Err.Number\n", "c1\nc22\n424" },
    // The arguments of WScript.Echo.
    new object[] { Head + "WScript.Echo F(1), Len(F(22))\n", "c1\nc22\n1 2" },
    // A variable is read when the operator takes it, after the call to its right.
    new object[] { Head + "v = 1\nWScript.Echo v & Len(Bump())\n", "21" },
    new object[] { Head + "v = 1\nWScript.Echo v & Bump()\n", "2x" },
    new object[] { Head + "v = 1\nWScript.Echo v = Len(Bump())\n", "0" },
    new object[] { Head + "v = 1\nWScript.Echo Mid(\"abc\", v, Len(Bump()))\n", "b" },
    new object[] { "Dim v\nFunction Bump()\n  v = 2\n  Bump = \"x\"\nEnd Function\nv = 1\nx = Array(v, Bump())\nWScript.Echo x(0)\n", "2" },
    new object[] { Head + "v = 1\nWScript.Echo v, Bump()\n", "2 x" },
    new object[] { Head + "v = 1\nWScript.Echo G(v, Bump())\n", "2/x" },
    // In parentheses the variable is a value, read where it stands.
    new object[] { Head + "v = 1\nWScript.Echo G((v), Bump()) & (v) & Bump()\n", "1/x2x" },
    // No call to the left: nothing changes.
    new object[] { Head + "WScript.Echo \"x\" & Len(F(22))\n", "c22\nx2" },
    // An error the left call raises under On Error Resume Next ends the statement before the right call runs.
    new object[] { Head + "Function E()\n  Err.Raise 5\nEnd Function\nOn Error Resume Next\nWScript.Echo E() & Len(F(22))\nWScript.Echo Err.Number\n", "5" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheOperands_RunLeftToRight_InTheInterpreter(string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(string.Join("\n", lines), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheOperands_RunLeftToRight(string script, string expected)
    => Assert.That(CScriptHost.Lines(script, "vbs-evaluation-order"), Is.EqualTo((0, expected)));

}
