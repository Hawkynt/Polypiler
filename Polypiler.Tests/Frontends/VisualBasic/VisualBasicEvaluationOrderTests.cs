using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VisualBasic;

/// <summary>
/// The operands of an expression run left to right in a standard module as in a script (#1925): VBA
/// shares the lowering, so a call to the left of a <c>Variant</c> argument the lowering keeps in a
/// temporary still runs first. No oracle runs VBA here; each row expects the order Microsoft's cscript
/// gives the same expression in VBScript. cscript's late read of a variable operand is left to scripts,
/// where Wine's cscript shows it.
/// </summary>
[TestFixture]
public sealed class VisualBasicEvaluationOrderTests {

  /// <summary>Functions that print their argument, of a Variant and of a String, and a procedure of two parameters.</summary>
  private const string Head = """
    Public Function F(n As Variant) As Variant
        F = n
        Debug.Print "c" & n
    End Function

    Public Function T(n As String) As String
        T = n
        Debug.Print "t" & n
    End Function

    Public Sub P(a As Variant, b As Variant)
        Debug.Print a & "/" & b
    End Sub

    """;

  [TestCase("Debug.Print F(1) & \"|\" & Len(F(22))", "c1\nc22\n1|2\n")]
  [TestCase("Debug.Print T(\"a\") & Len(F(22))", "ta\nc22\na2\n")]
  [TestCase("Debug.Print F(3) + Abs(F(4))", "c3\nc4\n 7 \n")]
  [TestCase("Debug.Print F(1) = Len(F(22))", "c1\nc22\nFalse\n")]
  [TestCase("Debug.Print Mid(F(\"abc\"), Len(F(22)))", "cabc\nc22\nbc\n")]
  [TestCase("P F(1), Len(F(22))", "c1\nc22\n1/2\n")]
  [TestCase("Dim x As Variant\n    x = Array(F(7), UCase(F(8)))", "c7\nc8\n")]
  public void TheOperands_RunLeftToRight(string body, string expected) {
    var result = VisualBasicFrontend.Import("Test.bas", Head + $"Public Sub S()\n    {body}\nEnd Sub\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("S");
    Assert.That(host.Output, Is.EqualTo(expected));
  }

}
