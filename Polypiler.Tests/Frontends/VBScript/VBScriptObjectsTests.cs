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
/// The classes and objects of VBScript on the shared typing path (#1592): <c>Class … End Class</c>,
/// <c>New</c>, <c>Set</c>, <c>Nothing</c>, <c>Is</c>, <c>Me</c>, properties, members bound statically
/// where the class is known and late otherwise, the runtime errors cscript raises for each misuse,
/// <c>For Each</c> over any array and <c>For</c> over bounds of any kind. Each program's <c>F</c>
/// returns what cscript prints of it; the end-to-end tier runs cscript as the oracle.
/// </summary>
[TestFixture]
public sealed class VBScriptObjectsTests {

  private const string Probe = """
    Class C
      Public F
      Private P
      Public A(1)
      Private Sub Class_Initialize() : F = 1 : P = 5 : End Sub
      Public Property Get RO() : RO = 7 : End Property
      Public Sub S() : End Sub
      Public Function G(a) : G = a : End Function
      Public Property Get PG() : PG = "pg" : End Property
      Public Property Let PG(v) : P = "let " & v : End Property
      Public Property Set PS(v) : Set F = v : End Property
      Public Property Get PS() : Set PS = Me : End Property
      Public Function ViaMe() : ViaMe = Me.P : End Function
      Public Function Bare() : Bare = P + PF() : End Function
      Private Function PF() : PF = 6 : End Function
      Public Function LastLet() : LastLet = P : End Function
      Public Sub Bump() : Keep 8 : Keep (9) : End Sub
      Private Sub Keep(n) : P = n : End Sub
      Public Function Own() : A(0) = 4 : Set A(1) = Me : Own = A(0) & TypeName(A(1)) : End Function
    End Class
    Function MakeC() : Set MakeC = New C : End Function

    """;

  /// <summary>A probe of one misuse or one use: the statements of <c>F</c>'s body, what Microsoft's cscript makes <c>F</c> of, and Wine's value where it differs.</summary>
  private static readonly object[] _uses = [
    new object?[] { "Dim q : q = New C", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim q : Set q = 5", "424|Object required", null },
    new object?[] { "Dim q, e : Set q = e", "424|Object required", null },
    new object?[] { "Dim o, q : Set o = New C : q = o + 1", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : If o Then F = \"yes\"", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o, q : Set o = New C : q = o & \"a\"", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o, q : Set o = New C : q = -o", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim q : q = (5 Is Nothing)", "424|Object required", null },
    new object?[] { "Dim q, e : q = (e Is Nothing)", "424|Object required", null },
    new object?[] { "Dim q : q = Nothing", "91|Object variable not set", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.Foo", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : o.Foo 1", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o, q : Set o = Nothing : q = o.F", "424|Object required", null },
    new object?[] { "Dim o, q : q = o.F", "424|Object required", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.P", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : F = o.ViaMe()", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : o.RO = 1", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.G(1, 2)", "450|Wrong number of arguments or invalid property assignment", null },
    new object?[] { "Dim o : Set o = New C : Set o.PG = o", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : o.PS = 1", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : Set o.PS = o : F = TypeName(o.F) & (o.F Is o)", "0|CTrue", null },
    new object?[] { "Dim o : Set o = New C : Set o.F = o : F = TypeName(o.F)", "0|C", null },
    new object?[] { "Dim o : Set o = New C : o.PG = 3 : F = o.LastLet() & o.PG", "0|let 3pg", null },
    new object?[] { "Dim o : Set o = New C : F = o.Bare() & o.RO & o.G(\"g\") & TypeName(o.S())", "0|117gEmpty", null },
    new object?[] { "Dim o : Set o = New C : F = CStr(o)", "438|Object doesn't support this property or method", "13|Type mismatch" },
    new object?[] { "Dim o : Set o = New C : F = IsNumeric(o) & IsArray(o) & IsObject(o) & IsEmpty(o)", "0|FalseFalseTrueFalse", null },
    new object?[] { "Dim n : Set n = Nothing : F = TypeName(n) & VarType(n) & IsObject(n) & IsEmpty(n) & (n Is Nothing) & (Nothing Is n)", "0|Nothing9TrueFalseTrueTrue", null },
    new object?[] { "Dim o, o2 : Set o = New C : Set o2 = o : F = (o Is o2) & (o Is New C) & TypeName(o) & VarType(o)", "0|TrueFalseC9", null },
    new object?[] { "Dim o : Set o = New C : o.F = Nothing", "91|Object variable not set", null },
    new object?[] { "Dim e : F = IsObject(e) & IsObject(5)", "0|FalseFalse", null },
    new object?[] { "Dim a, o, s, x : Set o = New C : a = Array(o, Nothing, 3) : For Each x In a : s = s & TypeName(x) : Next : F = s", "0|CNothingInteger", null },
    new object?[] { "Dim o, x : Set o = New C : For Each x In o : Next", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim e, x : For Each x In e : Next", "451|Object not a collection", null },
    new object?[] { "Dim x : For Each x In 5 : Next", "451|Object not a collection", null },
    new object?[] { "Dim q, s : For q = 1 To \"3\" : s = s & TypeName(q) : Next : F = s & q", "0|DoubleDoubleDouble4", "0|IntegerIntegerInteger4" },
    new object?[] { "Dim q, s : For q = \"1\" To 2 : s = s & TypeName(q) : Next : F = s", "0|DoubleDouble", null },
    new object?[] { "Dim q, e, s : For q = e To 1 : s = s & TypeName(q) : Next : F = s", "0|IntegerInteger", null },
    new object?[] { "Dim q, e, k : k = 0 : For q = 1 To e : k = k + 1 : Next : F = k & TypeName(q) & q", "0|0Integer1", null },
    new object?[] { "Dim q, k : k = 0 : For q = 1 To Null : k = k + 1 : Next : F = k & TypeName(q) & q", "94|Invalid use of Null", "0|0Integer1" },
    new object?[] { "Dim q, k : k = 0 : For q = Null To 3 : k = k + 1 : Next : F = k & TypeName(q)", "94|Invalid use of Null", "0|0Null" },
    new object?[] { "Dim q : For q = 1 To 3 Step \"1\" : Next : F = TypeName(q) & q", "0|Double4", null },
    new object?[] { "Dim q : For q = 1 To \"abc\" : Next", "13|Type mismatch", null },
    new object?[] { "Dim o : Set o = New C : o.A(0) = 3 : F = o.A(0)", "0|3", null },
    new object?[] { "Dim o : Set o = New C : Set o.A(1) = o : F = TypeName(o.A(1))", "0|C", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.A(0, 1)", "9|Subscript out of range", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.F(0)", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : o.F(0) = 1", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.RO(1)", "450|Wrong number of arguments or invalid property assignment", null },
    new object?[] { "Dim o : Set o = New C : o.PG(1) = 2", "450|Wrong number of arguments or invalid property assignment", null },
    new object?[] { "Dim o : Set o = New C : Set o.PS(1) = o", "450|Wrong number of arguments or invalid property assignment", null },
    new object?[] { "Dim o : Set o = New C : o.Bump : F = o.LastLet()", "0|9", null },
    new object?[] { "Dim o : Set o = New C : o.G (5) : F = \"ok\"", "0|ok", null },
    new object?[] { "Dim a(1) : Set a(0) = New C : F = TypeName(a(0))", "0|C", null },
    new object?[] { "Dim x : For Each x In New C : Next", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : F = o.A(1)", "0|", null },
    new object?[] { "Dim o : Set o = New C : F = CLng(o)", "438|Object doesn't support this property or method", "13|Type mismatch" },
    new object?[] { "Dim o : Set o = New C : F = CBool(o)", "438|Object doesn't support this property or method", "13|Type mismatch" },
    new object?[] { "Dim o : Set o = New C : F = Len(o)", "438|Object doesn't support this property or method", "13|Type mismatch" },
    new object?[] { "Dim n : Set n = Nothing : F = CStr(n)", "91|Object variable not set", null },
    new object?[] { "Dim q, s : For q = 1.5 To 3 : s = s & TypeName(q) : Next : F = s", "0|DoubleDouble", null },
    new object?[] { "Dim q, s : For q = CSng(1) To 2 : s = s & TypeName(q) : Next : F = s", "0|SingleSingle", null },
    new object?[] { "Dim q, s : For q = 40000 To 40001 : s = s & TypeName(q) : Next : F = s", "0|LongLong", null },
    new object?[] { "F = TypeName(New C) & TypeName(Nothing) & IsNumeric(MakeC())", "0|CNothingFalse", null },
    new object?[] { "Dim o, p : Set o = New C : Set p = o : F = p.RO", "0|7", null },
    new object?[] { "Dim o : Set o = MakeC() : F = o.RO & TypeName(o)", "0|7C", null },
    new object?[] { "Dim o : Set o = New C : F = o.Own()", "0|4C", null },
    new object?[] { "Dim o : Set o = New C : o.S 1", "450|Wrong number of arguments or invalid property assignment", null },
    new object?[] { "Dim o, q : Set o = New C : q = o.S()", "0|", null },
    new object?[] { "Dim o : Set o = New C : Set o.RO = o", "438|Object doesn't support this property or method", null },
    new object?[] { "Dim o : Set o = New C : o.A(0) = Nothing", "91|Object variable not set", null }
  ];

  /// <summary>
  /// The probe's body as the function <c>H</c>, whose result its statements give <c>F</c> in the table,
  /// and <c>F</c>, which calls it under <c>On Error Resume Next</c>: an error leaves <c>H</c> where it
  /// is raised and <c>F</c> returns its number and description, else <c>0|</c> and what <c>H</c> returned.
  /// </summary>
  private static string Program(string body)
    => Probe + "Function H()\n  " + Regex.Replace(body, @"(?<![.\w])F = ", "H = ") + "\nEnd Function\n"
      + "Function F()\n  On Error Resume Next\n  Dim r\n  r = H()\n  If Err.Number <> 0 Then F = Err.Number & \"|\" & Err.Description Else F = \"0|\" & r\nEnd Function\n";

  [TestCaseSource(nameof(_uses))]
  public void AUseOfAnObject_IsWhatCScriptMakesOfIt(string body, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(Program(body)), "F")), Is.EqualTo(cscript));

  /// <summary>
  /// The translation's value is Microsoft's cscript's, the reference; where Wine's VBScript gives
  /// another, the third column, the comparison runs on Windows only.
  /// </summary>
  [TestCaseSource(nameof(_uses))]
  [Category("EndToEnd")]
  public void AUseOfAnObject_IsWhatCScriptPrints(string body, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(Program(body) + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>A local of one class is that class's reference and its members are bound statically; one of several classes is a <c>Variant</c> its members reach late.</summary>
  [Test]
  public void ALocalOfOneClass_IsBoundStatically_AndOneOfSeveral_Late() {
    var module = Imported("""
      Class A
        Public Function Name() : Name = "a" : End Function
      End Class
      Class B
        Public Function Name() : Name = "b" : End Function
      End Class
      Function F(n)
        Dim one, any
        Set one = New A
        If n Then Set any = New A Else Set any = New B
        F = one.Name() & any.Name()
      End Function

      """);
    var f = module.Functions.Single(function => function.Name == "F");
    Assert.That(f.Locals.Single(local => local.Name == "one").Type, Is.EqualTo(IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == "A"))));
    Assert.That(f.Locals.Single(local => local.Name == "any").Type, Is.EqualTo(IrType.Variant));
    Assert.That(module.Functions.Select(function => function.Name), Has.Some.StartsWith("PlyLateGet0_name"));
    Assert.That((Text(Call(module, "F", true)), Text(Call(module, "F", false))), Is.EqualTo(("aa", "ab")));
  }

  /// <summary>An object of a class that is not the one a late member names: the member it lacks raises 438.</summary>
  [Test]
  public void ALateMemberOfAnotherClass_Raises438() {
    var module = Imported("""
      Class A
        Public X
      End Class
      Class B
        Public Y
      End Class
      Function F(n)
        Dim o
        On Error Resume Next
        If n Then Set o = New A Else Set o = New B
        o.Y = 1
        F = Err.Number
      End Function

      """);
    Assert.That((Text(Call(module, "F", true)), Text(Call(module, "F", false))), Is.EqualTo(("438", "0")));
  }

  /// <summary>
  /// A property is public where one of its accessors is, and a <c>Class_Terminate</c> without statements
  /// has nothing to run: the class imports without it.
  /// </summary>
  [Test]
  public void APropertyIsPublicWhereAnAccessorIs_AndAnEmptyTerminateIsNone() {
    var module = Imported("""
      Class C
        Private Property Get Q() : Q = 1 : End Property
        Public Property Let Q(v) : End Property
        Public Property Get R() : R = 2 : End Property
        Private Property Let R(v) : End Property
        Private Property Get Z() : Z = 3 : End Property
        Public Property Set W(v) : End Property
        Sub Class_Terminate() : End Sub
      End Class

      """);
    var type = module.Types.OfType<IrClassType>().Single();
    Assert.That(type.Properties.Select(property => (property.Name, property.Visibility)),
      Is.EquivalentTo(new[] { ("Q", IrVisibility.Public), ("R", IrVisibility.Public), ("Z", IrVisibility.Private) }));
    Assert.That(type.Methods.Select(method => method.Name), Does.Contain("setref_W").And.Not.Contain("Class_Terminate"));
  }

  /// <summary>An uncaught error of an object ends the call with cscript's description.</summary>
  [Test]
  public void AnUncaughtErrorOfAnObject_Throws() {
    var module = Imported(Probe + "Function F()\n  Dim o\n  F = o.F\nEnd Function\n");
    Assert.That(() => Call(module, "F"), Throws.InstanceOf<IrException>().With.Message.Contains("Object required"));
  }

  /// <summary>What the lowering refuses of a class is a diagnostic where it stands.</summary>
  [TestCase("Class C\n  Sub Class_Terminate()\n    Dim x : x = 1\n  End Sub\nEnd Class\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Class C\n  Property Get P(a)\n  End Property\nEnd Class\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Class C\n  Property Let P(a, b)\n  End Property\nEnd Class\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Class C\n  Function Class_Initialize()\n  End Function\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\n  Public X\n  Sub X()\n  End Sub\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\n  Public X\n  Public X\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\n  Sub M()\n  End Sub\n  Function M()\n  End Function\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\n  Property Get M()\n  End Property\n  Property Get M()\n  End Property\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\nEnd Class\nClass C\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\nEnd Class\nSub C()\nEnd Sub\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\n  Public X(1, 2)\nEnd Class\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Function F()\n  Set F = New Missing\nEnd Function\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Function F()\n  F = Me\nEnd Function\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Property Get P()\nEnd Property\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Sub S()\n  Set Err.Number = Nothing\nEnd Sub\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Sub S()\n  Dim x : Set x(0) = Nothing\nEnd Sub\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Function F()\n  On Error Resume Next\n  Dim x\n  For Each x In Array(1)\n  Next\nEnd Function\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Class C\nEnd Class\nDim g\nSub S()\n  g = 5\nEnd Sub\n", VBScriptFrontend.UnresolvedSymbolCode, "g: C")]
  [TestCase("Class C\n  Public A(1)\nEnd Class\nSub S()\n  Dim o : Set o = New C : o.A = 1\nEnd Sub\n", VBScriptFrontend.UnsupportedConstructCode)]
  [TestCase("Class C\n  Sub M()\n  End Sub\n  Property Get M()\n  End Property\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  [TestCase("Class C\n  Property Let M(v)\n  End Property\n  Sub M()\n  End Sub\nEnd Class\n", VBScriptFrontend.UnresolvedSymbolCode)]
  public void ARefusedFormOfAClass_IsADiagnostic(string source, string code, string? contracts = null) {
    var result = Import(source, contracts);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), () => string.Join("\n", result.Diagnostics));
  }

  /// <summary>
  /// A variable a contract gives a class is a reference of it: a <c>Variant</c> stored there is its object,
  /// and an object of another class fails the cast where it is stored.
  /// </summary>
  [Test]
  public void AContractOfAClass_IsAReferenceOfIt() {
    var module = Imported(Probe + "Class D\nEnd Class\nDim g\nFunction F(n)\n  If n Then Set g = MakeC() Else Set g = New D\n  F = g.RO\nEnd Function\n", "g: C");
    Assert.That(module.Globals.Single(global => global.Name == "gg").Type.ClassType?.Name, Is.EqualTo("C"));
    Assert.That(Text(Call(module, "F", true)), Is.EqualTo("7"));
    Assert.That(() => Call(module, "F", false), Throws.InstanceOf<IrException>());
  }

  private static VBScriptImportResult Import(string source, string? contracts)
    => VBScriptFrontend.Import("t.vbs", source, new VBScriptImportOptions { Contracts = contracts });

  private static IrModule Imported(string source, string? contracts = null) {
    var result = Import(source, contracts);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static object? Call(IrModule module, string function, params object[] arguments) {
    var parameters = module.Functions.Single(candidate => candidate.Name == function).Parameters;
    var passed = arguments.Select((argument, index) => parameters[index].Type.IsVariant && argument is bool truth ? new IrVariant(IrVariantTag.Bool, truth) : argument).ToArray();
    var result = IrInterpreter.Call(module, function, passed);
    return result is IrVariant variant ? variant.Value : result;
  }

  private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
  private static (int Exit, string Output) CScript(string source) {
    var windows = OperatingSystem.IsWindows();
    var path = Path.Combine(Path.GetTempPath(), $"vbs-objects-{Guid.NewGuid():N}.vbs");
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
