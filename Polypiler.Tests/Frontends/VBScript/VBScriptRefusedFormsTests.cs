using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The forms #1735 still refused (#1745), each run as cscript runs it: the blocks under
/// <c>On Error Resume Next</c>, the <c>ByRef</c> parameters a procedure assigns. Every probe is checked in the interpreter and against cscript, Microsoft's
/// on Windows, the reference, and Wine's elsewhere, where a third column gives Wine's value if it differs.
/// </summary>
[TestFixture]
public sealed class VBScriptRefusedFormsTests {

  /// <summary>A block under <c>On Error Resume Next</c>: the statements of <c>F</c>, which returns <c>s</c> and <c>Err.Number</c>.</summary>
  private static readonly object?[] _resumed = [
    new object?[] { "For i = 1 To 1/z : s = s & \"b\" & i : Next : s = s & \"a\"", "a|11", "ba|92" },
    new object?[] { "For i = 1/z To 3 : s = s & \"b\" & i : Next : s = s & \"a\"", "a|11", "ba|92" },
    new object?[] { "For i = 1 To \"abc\" : s = s & \"b\" & i : Next : s = s & \"a\"", "a|13", "ba|92" },
    new object?[] { "For Each i In 5 : s = s & \"b\" : Next : s = s & \"a\"", "a|451", "ba|451" },
    new object?[] { "For i = 1 To 3 : s = s & i : If i = 2 Then : x = 1/z : s = s & \"e\" : End If : Next : s = s & \"a\"", "12e3a|11", null },
    new object?[] { "For Each i In Array(1, 2) : s = s & i & (1/z) & \"x\" : Next : s = s & \"a\"", "a|11", null },
    new object?[] { "For Each i In Array(1, 2) : s = s & i : Next", "12|0", null },
    new object?[] { "For i = 1 To 2 : For Each x In Array(1/z, 3) : s = s & x : Next : s = s & i : Next", "12|11", "12|451" },
    new object?[] { "For i = 1 To 3 : s = s & i : If i = 2 Then Exit For\n Next : s = s & \"a\"", "12a|0", null },
    new object?[] { "Do While 1/z : s = s & \"b\" : Exit Do : Loop : s = s & \"a\"", "ba|11", null },
    new object?[] { "Do : s = s & \"b\" : Loop Until 1/z : s = s & \"a\"", "ba|11", null },
    new object?[] { "i = 0 : Do Until i = 3 : i = i + 1 : s = s & i : x = 1/z : Loop", "123|11", null },
    new object?[] { "Do : i = i + 1 : s = s & i : If i = 2 Then Exit Do\n Loop", "12|0", null },
    new object?[] { "Select Case 1/z : Case 1 : s = s & \"c1\" : Case Else : s = s & \"ce\" : End Select : s = s & \"a\"", "a|11", null },
    new object?[] { "Select Case 2 : Case 1 : s = \"1\" : Case 2 : s = s & \"2\" : x = 1/z : s = s & \"!\" : End Select", "2!|11", null },
    new object?[] { "If z = 1 Then : s = \"t\" : ElseIf 1/z Then : s = s & \"ei\" : Else : s = s & \"e\" : End If : s = s & \"a\"", "eia|11", null },
    new object?[] { "If z = 1 Then : s = \"t\" : ElseIf z = 2 Then : s = \"u\" : Else : s = s & \"e\" : x = 1/z : End If", "e|11", null }
  ];

  /// <summary>The procedures the calls of <see cref="_byReference"/> pass their arguments to.</summary>
  private const string Procedures = """
    Class C
      Public P
      Public Sub Touch() : g = 5 : End Sub
    End Class
    Dim g, ga(1)
    Sub Inc(v) : v = v + 1 : End Sub
    Sub IncV(ByVal v) : v = v + 1 : End Sub
    Function G2(v) : v = v * 2 : G2 = v + 1 : End Function
    Sub Twice(w) : Inc w : Inc w : End Sub
    Sub Bad(v) : v = 5 : x = 1 / 0 : End Sub
    Sub Clear(o) : Set o = Nothing : End Sub
    Sub Two(a, b) : a = a + 1 : b = b + 10 : End Sub
    Sub SetG(v) : v = 1 : g = 2 : End Sub
    Sub Loop3(v) : For v = 1 To 3 : Next : End Sub
    Sub ReadsG() : x = g : End Sub
    Sub ViaCall(v) : v = 1 : ReadsG : End Sub
    Sub ViaMember(v)
      v = 1
      Dim o : Set o = New C
      o.Touch
    End Sub
    Sub Down(v, n)
      If n > 0 Then
        v = v + n
        Down v, n - 1
      End If
    End Sub

    """;

  /// <summary>A call that passes arguments to a <c>ByRef</c> parameter the procedure assigns: the statements of <c>F</c>, which returns what it sets <c>F</c> to.</summary>
  private static readonly object?[] _byReference = [
    new object?[] { "k = 1 : Inc k : F = k", "2", null },
    new object?[] { "k = 1 : Inc (k) : F = k", "1", null },
    new object?[] { "k = 1 : Inc(k) : F = k", "1", null },
    new object?[] { "k = 1 : Inc k + 0 : F = k", "1", null },
    new object?[] { "k = 0 : Down k, 3 : F = k", "6", null },
    new object?[] { "g = 0 : Down g, 2 : F = g", "3", null },
    new object?[] { "Inc 5 : F = \"ok\"", "ok", null },
    new object?[] { "k = 1 : Call Inc(k) : F = k", "2", null },
    new object?[] { "k = 1 : Call Inc((k)) : F = k", "1", null },
    new object?[] { "k = 3 : x = G2(k) : F = x & \",\" & k", "7,6", null },
    new object?[] { "k = 3 : x = G2((k)) : F = x & \",\" & k", "7,3", null },
    new object?[] { "k = 1 : Twice k : F = k", "3", null },
    new object?[] { "g = 1 : Inc g : F = g", "2", null },
    new object?[] { "Dim a(1) : a(0) = 1 : Inc a(0) : F = a(0)", "2", null },
    new object?[] { "Set o = New C : o.P = 1 : Inc o.P : F = o.P", "1", null },
    new object?[] { "On Error Resume Next : k = 1 : Bad k : F = k & \"|\" & Err.Number", "5|11", null },
    new object?[] { "On Error Resume Next : k = \"a\" : Inc k : F = k & \"|\" & Err.Number", "a|13", null },
    new object?[] { "k = 1 : IncV k : F = k", "1", null },
    new object?[] { "Set d = New C : Clear d : F = CStr(d Is Nothing)", "True", null },
    new object?[] { "k = 0 : Loop3 k : F = k", "4", "an error, 'Variable uses an Automation type not supported'" }
  ];

  private static string Passed(string body)
    => Procedures + "Function F()\n  Dim k, x, o, d\n  " + body.Replace(" : ", "\n  ", StringComparison.Ordinal) + "\nEnd Function\n";

  [TestCaseSource(nameof(_byReference))]
  public void AnArgumentOfAByRefParameter_IsWhatCScriptMakesOfIt(string body, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(Passed(body)), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_byReference))]
  [Category("EndToEnd")]
  public void AnArgumentOfAByRefParameter_IsWhatCScriptPrints(string body, string cscript, string? wine) => Compared(Passed(body), cscript, wine);

  /// <summary>The host calls a procedure with a parameter passed by reference with values, as the procedure declares it.</summary>
  [Test]
  public void AProcedureWithAByRefParameter_TakesAValueFromTheHost()
    => Assert.That(Text(Call(Imported(Procedures), "G2", new IrVariant(IrVariantTag.I16, (short)3))), Is.EqualTo("7"));

  /// <summary>What a copy cannot tell from a reference is refused where the call stands.</summary>
  [TestCase("k = 1 : Two k, k : F = k", "'k' passed by reference twice to 'Two'")]
  [TestCase("g = 0 : SetG g : F = g", "the module-level variable 'g' passed by reference to 'SetG'")]
  [TestCase("g = 0 : ViaCall g : F = g", "the module-level variable 'g' passed by reference to 'ViaCall'")]
  [TestCase("g = 0 : ViaMember g : F = g", "the module-level variable 'g' passed by reference to 'ViaMember'")]
  [TestCase("Inc ga : F = 1", "the module-level array 'ga' passed by reference")]
  public void AnAliasOfAByRefParameter_IsRefused(string body, string construct) {
    var result = VBScriptFrontend.Import("t.vbs", Passed(body));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains(construct));
  }

  /// <summary>A procedure of a class passed to a <c>ByRef</c> parameter is called, and its value passed.</summary>
  private const string Method = "Sub Inc(v) : v = v + 1 : End Sub\nClass K\n  Function Seven() : Seven = 7 : End Function\n  Function M() : Inc Seven : M = Seven : End Function\nEnd Class\nFunction F()\n  Dim o : Set o = New K : F = o.M()\nEnd Function\n";

  [Test]
  public void AMethodPassedByReference_IsAValue() => Assert.That(Text(Call(Imported(Method), "F")), Is.EqualTo("7"));

  [Test]
  [Category("EndToEnd")]
  public void AMethodPassedByReference_IsWhatCScriptPrints() => Compared(Method, "7", null);

  /// <summary>A field of a class passed by reference, which the copy of a parameter does not reach, is refused.</summary>
  [Test]
  public void AFieldPassedByReference_IsRefused() {
    var result = VBScriptFrontend.Import("t.vbs", "Sub Inc(v) : v = v + 1 : End Sub\nClass C\n  Private n\n  Sub M() : Inc n : End Sub\nEnd Class\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("the field 'n' passed by reference"));
  }

  private static string Resumed(string body)
    => "Function F()\n  On Error Resume Next\n  Dim i, s, z, x\n  z = 0\n  " + body.Replace(" : ", "\n  ", StringComparison.Ordinal) + "\n  F = s & \"|\" & Err.Number\nEnd Function\n";

  [TestCaseSource(nameof(_resumed))]
  public void ABlockUnderResumeNext_IsWhatCScriptMakesOfIt(string body, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(Resumed(body)), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_resumed))]
  [Category("EndToEnd")]
  public void ABlockUnderResumeNext_IsWhatCScriptPrints(string body, string cscript, string? wine) => Compared(Resumed(body), cscript, wine);

  /// <summary>Compares the translation's value, already checked, with what cscript prints; a value only Wine differs on is compared on Windows.</summary>
  private static void Compared(string program, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(program + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  private static IrModule Imported(string source) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static object? Call(IrModule module, string function, params object[] arguments) {
    var result = IrInterpreter.Call(module, function, arguments);
    return result is IrVariant variant ? variant.Value : result;
  }

  private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
  private static (int Exit, string Output) CScript(string source) {
    var windows = OperatingSystem.IsWindows();
    var path = Path.Combine(Path.GetTempPath(), $"vbs-forms-{Guid.NewGuid():N}.vbs");
    File.WriteAllText(path, source.Replace("\n", "\r\n", StringComparison.Ordinal));
    try {
      var start = new ProcessStartInfo(windows ? "cscript.exe" : "wine", windows ? $"//Nologo \"{path}\"" : $"cscript //Nologo \"{path}\"") {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
      };
      if (!windows) {
        start.Environment["WINEDEBUG"] = "-all";
        start.Environment["LC_ALL"] = "en_US.UTF-8";
      }

      Process? process;
      try {
        process = Process.Start(start);
      } catch (System.ComponentModel.Win32Exception) {
        process = null;
      }

      if (process is null)
        Assert.Ignore("No cscript runs on this host.");
      using (process) {
        var output = process!.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
          .Where(text => text.Length > 0 && !Regex.IsMatch(text, "pci id|MESA"));
        return (process.ExitCode, string.Join("\n", lines));
      }
    } finally {
      File.Delete(path);
    }
  }

}
