using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The members of a VBScript class no object of which reaches the host (#1746): they are private
/// procedures, which the framework specialises by their calls - a member whose calls all pass one
/// kind is that clone, a result of one kind on every exit is of that type. An object escapes through
/// a <c>Set</c> or a <c>For Each</c> into a variable of the module, the result of a public procedure
/// or a parameter of one passed by reference; then, and for a member a late-bound function reaches,
/// the members keep their <c>Variant</c> signature. Each program's <c>F</c> returns what cscript
/// prints of it; the end-to-end tier runs cscript as the oracle.
/// </summary>
[TestFixture]
public sealed class VBScriptClassMembersTests {

  private const string Counter = """
    Class C
      Private n
      Public S
      Private Sub Class_Initialize() : n = 0 : S = "" : End Sub
      Public Sub Add(d) : n = n + d : S = S & d : End Sub
      Public Sub Put(d) : S = S & d : End Sub
      Public Function Total() : Total = "t" & n : End Function
      Public Property Get V() : V = n : End Property
      Public Property Let V(x) : n = x * 2 : End Property
      Public Function Twice() : Twice = Total() & "-" & Me.Total() : End Function
      Public Sub Take(o) : S = S & TypeName(o) : End Sub
      Public Property Let W(x) : n = x : End Property
      Private m
      Public Sub Keep() : Set m = New C : End Sub
    End Class

    """;

  /// <summary>
  /// A program: what follows the class <c>C</c>, the signature it gives the member named, what
  /// Microsoft's cscript makes <c>F</c> of, and Wine's value where it differs.
  /// </summary>
  private static readonly object?[] _programs = [
    // Calls of one kind: the clone, and a result of one type.
    new object?[] { "Function F()\n  Dim o : Set o = New C : o.Add 5 : o.Add 7\n  F = o.Total()\nEnd Function\n", "C.Add", "(i16)void", "t12", null },
    new object?[] { "Function F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Total", "()str", "t5", null },
    new object?[] { "Function F()\n  Dim o : Set o = New C : o.V = 3\n  F = o.V\nEnd Function\n", "C.set_V", "(i16)void", "6", null },
    new object?[] { "Function F()\n  Dim o : Set o = New C : o.Add 1\n  F = o.Twice()\nEnd Function\n", "C.Twice", "()str", "t1-t1", null },
    // Calls of two kinds: a clone of each.
    new object?[] { "Function F()\n  Dim o : Set o = New C : o.Put 5 : o.Put \"x\" : o.Put 6\n  F = o.S\nEnd Function\n", "C.Put_Integer", "(i16)void", "5x6", null },
    // Objects passed to a member: a clone of any object, Nothing among them.
    new object?[] { "Function F()\n  Dim o, p : Set o = New C : Set p = New C : o.Take p : o.Take Nothing\n  F = o.S\nEnd Function\n", "C.Take", "(Object)void", "CNothing", null },
    // An object that reaches the host: the result of a public procedure, a variable of the module or an element of one, a parameter passed by reference.
    new object?[] { "Function MakeC()\n  Set MakeC = New C\nEnd Function\nFunction F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    new object?[] { "Dim g\nSub Keep()\n  Set g = New C\nEnd Sub\nFunction F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    new object?[] { "Dim g\nSub Walk()\n  For Each g In Array(1)\n  Next\nEnd Sub\nFunction F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    new object?[] { "Dim g(1)\nSub Keep()\n  Set g(0) = New C\nEnd Sub\nFunction F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    new object?[] { "Sub Give(o)\n  Set o = New C\nEnd Sub\nFunction F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    // An object in a local, a private result, a parameter passed by value: none reaches the host.
    new object?[] { "Private Function MakeC()\n  Set MakeC = New C\nEnd Function\nSub Keep(ByVal o)\n  Set o = New C\nEnd Sub\nFunction F()\n  Dim o : Set o = New C : o.Add 5\n  F = o.Total()\nEnd Function\n", "C.Add", "(i16)void", "t5", null },
    // An object a member keeps in a field of its own reaches the host only with the object; a property left without an accessor is none.
    new object?[] { "Function F()\n  Dim o : Set o = New C : o.Keep : o.W = 4\n  F = o.Total()\nEnd Function\n", "C.set_W", "(i16)void", "t4", null },
    // A receiver the framework does not see the class of: a parameter, the variable of a For Each.
    new object?[] { "Private Function G(o)\n  o.Add 5\n  G = o.Total()\nEnd Function\nFunction F()\n  Dim o : Set o = New C\n  F = G(o)\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    new object?[] { "Function F()\n  Dim o, x : Set x = Nothing : Set o = New C\n  For Each x In Array(o)\n    x.Add 5\n  Next\n  F = o.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5", null },
    // A member a late-bound function reaches: a receiver of two classes.
    new object?[] { "Class D\n  Public Sub Add(d) : End Sub\nEnd Class\nFunction F()\n  Dim o, q : Set o = New C : o.Add 5\n  If o.Total() = \"t5\" Then Set q = New C Else Set q = New D\n  q.Add 2\n  F = o.Total() & q.Total()\nEnd Function\n", "C.Add", "(variant)void", "t5t2", null }
  ];

  [TestCaseSource(nameof(_programs))]
  public void AMember_IsTypedByItsCalls_WhereNoObjectEscapes(string program, string member, string signature, string cscript, string? wine) {
    var module = Imported(Counter + program);
    Assert.That(Signature(module, member), Is.EqualTo(signature));
    Assert.That(Text(Call(module, "F")), Is.EqualTo(cscript));
  }

  /// <summary>
  /// The translation's value is Microsoft's cscript's, the reference; where Wine's VBScript gives
  /// another, the last column, the comparison runs on Windows only.
  /// </summary>
  [TestCaseSource(nameof(_programs))]
  [Category("EndToEnd")]
  public void AMember_IsWhatCScriptPrints(string program, string member, string signature, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(Counter + program + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>The fixture of classes: the parameters and the result its calls give one kind are typed, and it returns what cscript prints.</summary>
  [Test]
  public void TheFixtureOfClasses_TypesItsMembersByTheirCalls() {
    var module = Imported(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "vbscript", "Classes.vbs")));
    Assert.That(new[] { "Counter.Add", "Counter.set_Value", "Counter.Describe", "Counter.get_Value" }.Select(member => Signature(module, member)),
      Is.EqualTo(new[] { "(i16)void", "(i16)void", "()str", "()variant" }));
    var counter = module.Types.OfType<IrClassType>().Single();
    Assert.That(counter.Properties.Select(property => (property.Name, property.Getter?.Name, property.Setter?.Name)), Is.EqualTo(new[] { ("Value", (string?)"Value", (string?)null) }));
    Assert.That(counter.Methods.Select(method => (method.Name, method.Kind)), Does.Contain(("set_Value", IrMethodKind.Method)));
    Assert.That(Text(Call(module, "RunCounter")), Is.EqualTo("ok:23=20"));
  }

  /// <summary>A property whose only accessor is typed is none: its setter is a plain method; one whose accessors keep their signature stays.</summary>
  [Test]
  public void APropertyOfATypedSetterAlone_IsAPlainMethod() {
    var module = Imported(Counter + "Function F()\n  Dim o : Set o = New C : o.W = 4\n  F = o.Total()\nEnd Function\n");
    var type = module.Types.OfType<IrClassType>().Single();
    Assert.That(type.Properties.Select(property => property.Name), Is.EqualTo(new[] { "V" }));
    Assert.That(type.Methods.Single(method => method.Function == "C.set_W").Kind, Is.EqualTo(IrMethodKind.Method));
  }

  /// <summary>An error a specialised member raises: under <c>On Error Resume Next</c> the caller goes on after the call, uncaught it ends the call.</summary>
  [Test]
  public void AnErrorInASpecialisedMember_IsCaughtOrEndsTheCall() {
    var module = Imported(Raising);
    Assert.That(Signature(module, "E.Add"), Is.EqualTo("(i16)void"));
    Assert.That(Text(Call(module, "F")), Is.EqualTo("6|1"));
    Assert.That(() => Call(module, "U"), Throws.InstanceOf<IrException>().With.Message.Contains("overflow"));
  }

  /// <summary>The caught error of a specialised member is what cscript prints.</summary>
  [Test]
  [Category("EndToEnd")]
  public void AnErrorInASpecialisedMember_IsWhatCScriptPrints()
    => Assert.That(CScript(Raising + "WScript.Echo F()\n"), Is.EqualTo((0, "6|1")));

  /// <summary>A member that raises error 6 for an argument above 1: <c>F</c> calls it under <c>On Error Resume Next</c>, <c>U</c> without.</summary>
  private const string Raising = """
    Class E
      Public N
      Public Sub Add(d)
        If d > 1 Then Err.Raise 6
        N = N + d
      End Sub
    End Class
    Function F()
      Dim o : Set o = New E
      On Error Resume Next
      o.Add 1
      o.Add 2
      F = Err.Number & "|" & o.N
    End Function
    Function U()
      Dim o : Set o = New E
      o.Add 2
      U = o.N
    End Function

    """;

  /// <summary>The parameters of a member's function besides its receiver, and its result, as the IR names their types.</summary>
  private static string Signature(IrModule module, string function) {
    var lowered = module.Functions.Single(candidate => candidate.Name == function);
    return $"({string.Join(",", lowered.Parameters.Skip(1).Select(parameter => parameter.Type))}){lowered.ReturnType}";
  }

  private static IrModule Imported(string source) {
    var result = VBScriptFrontend.Import("t.vbs", source, new VBScriptImportOptions());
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
    var path = Path.Combine(Path.GetTempPath(), $"vbs-members-{Guid.NewGuid():N}.vbs");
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
