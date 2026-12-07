using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The built-in functions of a <c>Variant</c> whose kind nothing proved (#1806): the typing first sends
/// every call it can to a typed clone; what stays dynamic is converted as cscript converts it, and
/// <c>Null</c> gives <c>Null</c> or error 94 as Microsoft's reference states. Every probe runs in the
/// interpreter and under cscript, Microsoft's on Windows, the reference, and Wine's elsewhere, where a
/// third column gives Wine's value if it differs.
/// </summary>
[TestFixture]
public sealed class VBScriptVariantBuiltinsTests {

  /// <summary>What the probes call: <c>Show</c> writes a value with its kind. The elements of an <c>Array(…)</c> they loop over are of no kind the typing proves.</summary>
  private const string Prelude = """
    Function Show(x)
      If IsNull(x) Then
        Show = "Null"
      ElseIf IsEmpty(x) Then
        Show = "Empty"
      Else
        Show = TypeName(x) & ":" & x
      End If
    End Function

    """;

  /// <summary>The statements of <c>F</c>, which returns what it sets <c>F</c> to, and what cscript returns.</summary>
  private static readonly object?[] _converted = [
    new object?[] { "For Each x In Array(16, \"16\", Empty, CByte(4), 2.25) : F = F & Show(Sqr(x)) & \" \" : Next", "Double:4 Double:4 Double:0 Double:2 Double:1.5 ", null },
    new object?[] { "For Each x In Array(1, \"0\") : F = F & Show(Exp(x)) & Show(Log(x + 1)) & Show(Sin(x - x)) & Show(Cos(x - x)) & Show(Tan(x - x)) & Show(Atn(x - x)) & \" \" : Next", "Double:2.71828182845905Double:0.693147180559945Double:0Double:1Double:0Double:0 Double:1Double:0Double:0Double:1Double:0Double:0 ", null },
    new object?[] { "For Each x In Array(-3, \"2.5\", Empty, True) : F = F & Show(Sgn(x)) & \" \" : Next", "Integer:-1 Integer:1 Integer:0 Integer:-1 ", null },
    new object?[] { "For Each x In Array(123, True, \"abc\", Empty, 1.5) : F = F & Show(Len(x)) & \" \" : Next", "Long:3 Long:4 Long:3 Long:0 Long:3 ", null },
    // A built-in of a Variant that may hold an array (#1822): error 13 where it holds one.
    new object?[] { "Dim v\n v = Array(1)\n If Len(\"a\") = 1 Then v = \"ab\"\n F = Show(Len(v))", "Long:2", null },
    new object?[] { "Dim v, n\n v = Array(1)\n If Len(\"a\") = 2 Then v = \"ab\"\n On Error Resume Next\n n = Len(v) : F = Err.Number", "13", null },
    new object?[] { "For Each x In Array(12345, \"abcde\") : F = F & Left(x, 2) & Right(x, 2) & Mid(x, 2, 2) & InStr(x, 3) & InStr(2, x, \"c\") & \" \" : Next", "12452330 abdebc03 ", null },
    new object?[] { "For Each x In Array(\" aB \", 12) : F = F & \"[\" & UCase(x) & LCase(x) & Trim(x) & LTrim(x) & RTrim(x) & \"]\" : Next", "[ AB  ab aBaB  aB][1212121212]", null },
    new object?[] { "For Each x In Array(123, \"a-b\") : F = F & Replace(x, 2, 9) & UBound(Split(x, \"-\")) & StrComp(x, \"a-b\") & Asc(x) & \" \" : Next", "1930-149 a-b1097 ", null },
    new object?[] { "For Each x In Array(65, \"3\") : F = F & Chr(x) & ChrW(x) & \"[\" & Space(x) & \"] \" : Next", "AA[" + new string(' ', 65) + "] \u0003\u0003[   ] ", null },
    new object?[] { "For Each x In Array(CSng(-2.5), True, Empty, \"3.5\", CByte(3), -0.5) : F = F & Show(Int(x)) & \" \" : Next", "Single:-3 Integer:-1 Integer:0 Double:3 Byte:3 Double:-1 ", null },
    new object?[] { "For Each x In Array(CSng(-2.5), True, Empty, \"-3.5\", CByte(3), -1.5) : F = F & Show(Fix(x)) & \" \" : Next", "Single:-2 Integer:-1 Integer:0 Double:-3 Byte:3 Double:-1 ", null },
    new object?[] { "For Each x In Array(CSng(-1.5), True, Empty, \"-2\", CByte(3), -0.5, -7, CLng(-70000)) : F = F & Show(Abs(x)) & \" \" : Next", "Single:1.5 Integer:1 Integer:0 Double:2 Byte:3 Double:0.5 Integer:7 Long:70000 ", null },
    new object?[] { "For Each x In Array(255, CByte(255), -1, Empty, \"255\", 1.5, 2.5, CLng(-1)) : F = F & Hex(x) & \" \" : Next", "FF FF FFFF 0 FF 2 2 FFFFFFFF ", null },
    new object?[] { "For Each x In Array(True, False) : F = F & Hex(x) & \" \" : Next", "FFFF 0 ", "Wine's Hex of True is FFFFFFFF" },
    new object?[] { "For Each x In Array(Null) : F = Show(Len(x)) & Show(Left(x, 1)) & Show(Right(x, 1)) & Show(Mid(x, 1)) & Show(UCase(x)) & Show(LCase(x)) & Show(InStr(x, \"a\")) & Show(InStr(\"a\", x)) & Show(InStr(2, x, \"a\")) : Next", "NullNullNullNullNullNullNullNullNull", null },
    new object?[] { "For Each x In Array(Null) : F = Show(Int(x)) & Show(Fix(x)) & Show(Abs(x)) & Show(Hex(x)) : Next", "NullNullNullNull", null },
    new object?[] { "For Each x In Array(Null) : F = Show(Trim(x)) & Show(LTrim(x)) & Show(RTrim(x)) : Next", "NullNullNull", "Wine's Trim of Null is error 13" },
    new object?[] { "For Each x In Array(Null) : F = Show(StrComp(x, \"a\")) & Show(StrComp(\"a\", x)) : Next", "NullNull", "Wine's StrComp of Null is error 13" },
    new object?[] { "On Error Resume Next : x = Array(Null)(0)\n n = Space(x) : F = F & Err.Number : Err.Clear\n n = Replace(x, \"a\", \"b\") : F = F & Err.Number : Err.Clear\n n = Split(x) : F = F & Err.Number : Err.Clear\n n = Asc(x) : F = F & Err.Number : Err.Clear\n n = Sgn(x) : F = F & Err.Number : Err.Clear\n n = Mid(\"abc\", x) : F = F & Err.Number : Err.Clear\n n = InStr(x, \"a\", \"b\") : F = F & Err.Number", "94949494949494", null },
    new object?[] { "On Error Resume Next : x = Array(Null)(0)\n n = Sqr(x) : F = F & Err.Number : Err.Clear\n n = Log(x) : F = F & Err.Number", "9494", "Wine's Sqr and Log of Null are error 13" },
    new object?[] { "On Error Resume Next : x = Array(\"x\")(0)\n n = Sqr(x) : F = F & Err.Number : Err.Clear\n n = Int(x) : F = F & Err.Number : Err.Clear\n n = Abs(\"\") : F = F & Err.Number : Err.Clear\n n = Hex(x) : F = F & Err.Number", "13131313", null },
    new object?[] { "On Error Resume Next : x = Array(4294967296)(0)\n n = Hex(x) : F = F & Err.Number : Err.Clear\n n = Hex(-2147483649) : F = F & Err.Number", "66", null },
    new object?[] { "On Error Resume Next\n n = Abs(CInt(-32768)) : F = F & Err.Number & TypeName(n) & n & \"|\" : Err.Clear\n n = Abs(Array(CLng(-2147483647) - 1)(0)) : F = F & Err.Number & TypeName(n) & n", "0Long32768|0Double2147483648", "Wine's Abs of the least Integer and Long is error 6" },
    // Round and String of a Variant (#1967): Round keeps the kind of every number, rounded to even; Empty is the Integer 0, a numeric string a Double.
    new object?[] { "For Each x In Array(2.5, 3.5, CInt(7), CLng(8), True, \"2.5\", Empty, CSng(1.25), CByte(9), CCur(2.5)) : F = F & Show(Round(x)) & \" \" : Next", "Double:2 Double:4 Integer:7 Long:8 Boolean:True Double:2 Integer:0 Single:1 Byte:9 Currency:2 ", "Wine's Round gives a Double of Empty, a Single, a Byte and a Currency" },
    new object?[] { "For Each x In Array(CCur(2.55), CCur(1.2345), CSng(1.35), Empty) : F = F & Show(Round(x, 1)) & Show(Round(x, 3)) & \" \" : Next", "Currency:2.6Currency:2.55 Currency:1.2Currency:1.234 Single:1.4Single:1.35 Integer:0Integer:0 ", "Wine's Round gives a Double of a Currency, a Single and Empty" },
    new object?[] { "For Each x In Array(2.25, \"0.125\", CInt(7), 1) : F = F & Show(Round(x, 1)) & Show(Round(x, 2)) & Show(Round(x, 0)) & \" \" : Next", "Double:2.2Double:2.25Double:2 Double:0.1Double:0.12Double:0 Integer:7Integer:7Integer:7 Integer:1Integer:1Integer:1 ", null },
    new object?[] { "On Error Resume Next : x = Array(Null, \"x\", 2.5)\n n = Round(x(0)) : F = F & Err.Number : Err.Clear\n n = Round(x(1)) : F = F & Err.Number : Err.Clear\n n = Round(x(2), -1) : F = F & Err.Number : Err.Clear\n n = Round(x(2), 15) : F = F & Err.Number & n", "9413502.5", "Wine's Round of Null is error 13" },
    // String repeats the first character of a string Variant; its count is converted as CLng.
    new object?[] { "For Each x In Array(\"ab\", \"-\", \"x\") : For Each n In Array(2, \"3\", 0, 2.5) : F = F & \"[\" & String(n, x) & \"]\" : Next : Next", "[aa][aaa][][aa][--][---][][--][xx][xxx][][xx]", null },
    new object?[] { "On Error Resume Next : x = Array(\"\", -1, \"a\")\n n = String(2, x(0)) : F = F & Err.Number : Err.Clear\n n = String(x(1), x(2)) : F = F & Err.Number : Err.Clear\n n = String(x(1), \"a\") : F = F & Err.Number", "555", null },
    // A number is the code of the character as an Integer, of which the low byte counts, and Null is error 94, as Microsoft's cscript gives it; Wine's String takes strings alone.
    // A character past ASCII is shown by its code: cscript writes it in the console's code page, which the test cannot read back as the character.
    new object?[] { "For Each x In Array(65, 321, CByte(66), 67.5) : F = F & String(2, x) : Next\n F = F & String(2, 321) & AscW(String(1, 255))", "AAAABBDDAA255", "Wine's String of a number is error 445" },
    new object?[] { "On Error Resume Next : x = Array(Null, -191, 3, 65601)\n n = String(x(2), x(0)) : F = F & Err.Number : Err.Clear\n n = String(x(0), \"a\") : F = F & Err.Number : Err.Clear\n F = F & String(2, x(1)) & AscW(String(1, -1)) & AscW(String(1, -256))\n n = String(2, x(3)) : F = F & Err.Number", "9494AA25506", "Wine's String of Null is error 445, of a Null count error 13" }
  ];

  [TestCaseSource(nameof(_converted))]
  public void ABuiltinOfAVariant_IsWhatCScriptMakesOfIt(string body, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(Program(body)), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_converted))]
  [Category("EndToEnd")]
  public void ABuiltinOfAVariant_IsWhatCScriptPrints(string body, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"{wine}, where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(Program(body) + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>A parameter its calls prove of one kind: the call goes to a clone of that kind, whose built-ins are the typed ones.</summary>
  [TestCase("Function Twice(x)\n  Twice = Sqr(x) * 2\nEnd Function\nFunction F()\n  F = Twice(16)\nEnd Function\n", "Twice_Integer", IrTypeKind.I16, "8")]
  [TestCase("Function L(s)\n  L = Len(s) & Left(s, 1)\nEnd Function\nFunction F()\n  F = L(\"abc\")\nEnd Function\n", "L_String", IrTypeKind.String, "3a")]
  [TestCase("Function L(s)\n  L = Len(s) & Left(s, 1)\nEnd Function\nFunction F()\n  F = L(12)\nEnd Function\n", "L_Integer", IrTypeKind.I16, "21")]
  [TestCase("Function W(v)\n  W = TypeName(Int(v)) & Int(v) & Abs(v) & Hex(v) & Sgn(v)\nEnd Function\nFunction F()\n  F = W(\"-2.5\")\nEnd Function\n", "W_String", IrTypeKind.String, "Double-32.5FFFFFFFE-1")]
  [TestCase("Function W(v)\n  W = TypeName(Int(v)) & Int(v) & Abs(v) & Hex(v)\nEnd Function\nFunction F()\n  F = W(True)\nEnd Function\n", "W_Boolean", IrTypeKind.Bool, "Integer-11FFFF")]
  [TestCase("Function W(v)\n  W = TypeName(Int(v)) & Int(v) & \"|\" & TypeName(Abs(v)) & Abs(v) & Hex(v)\nEnd Function\nFunction F()\n  F = W(CCur(-2.5))\nEnd Function\n", "W_Currency", IrTypeKind.I64, "Currency-3|Currency2.5FFFFFFFE")]
  public void AParameterItsCallsProve_IsTypedBeforeItIsConverted(string source, string clone, IrTypeKind kind, string expected) {
    var module = Imported(source);
    var typed = module.Functions.Single(function => function.Name == clone);
    Assert.Multiple(() => {
      Assert.That(typed.Parameters.Single().Type.Kind, Is.EqualTo(kind));
      Assert.That(Text(Call(module, "F")), Is.EqualTo(expected));
    });
  }

  private static string Program(string body) => Prelude + "Function F()\n" + body + "\nEnd Function\n";

  private static IrModule Imported(string source) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static object? Call(IrModule module, string function) {
    var result = IrInterpreter.Call(module, function, []);
    return result is IrVariant variant ? variant.Value : result;
  }

  private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-builtins");

}
