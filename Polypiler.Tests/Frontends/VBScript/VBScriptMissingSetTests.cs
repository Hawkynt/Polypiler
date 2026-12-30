using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A <c>Variant</c> local the framework proves to hold one kind, <c>Empty</c> or <c>Null</c> is stored as an
/// optional of them (#2029, step 2c): the IR says precisely what it holds whatever the target. A target
/// that writes such optionals writes them, natively or as a struct; every other one is given the
/// variant again, which holds <c>Empty</c> and <c>Null</c> as tags of their own. Every form prints what
/// cscript prints, <c>Empty</c> as <c>""</c> and 0 among it.
/// </summary>
[TestFixture]
public sealed class VBScriptMissingSetTests {

  /// <summary>An <c>Integer</c> local that is <c>Empty</c> until assigned and may be <c>Null</c>, its result, and a script variable never assigned.</summary>
  private const string Script = """
    Function F(n)
      Dim v
      If n = 1 Then v = 5
      If n = 2 Then v = Null
      F = v
    End Function
    Dim i, r
    For i = 1 To 3
      r = F(i)
      WScript.Echo "[" & r & "] " & IsEmpty(r) & " " & IsNull(r) & " " & (r + 0)
    Next
    Dim e
    WScript.Echo "[" & e & "] " & (e + 0) & " " & Len(e)

    """;

  /// <summary>What cscript prints: a value, <c>Null</c> (which propagates through <c>+</c>), and <c>Empty</c> as <c>""</c> and 0.</summary>
  private const string Printed = "[5] False False 5\n[] False True \n[] True False 0\n[] 0 0";

  private static IrModule Imported() {
    var result = VBScriptFrontend.Import("t.vbs", Script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static string Interpreted(IrModule module) {
    var lines = new List<string>();
    IrInterpreter.Instantiate(module, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

  [Test]
  public void TheLocal_IsAnOptionalOfEmptyAndNull() {
    var f = Imported().Functions.Single(function => function.Name == "F");
    Assert.That(f.Locals.Single(local => local.Name == "v").Type, Is.EqualTo(IrType.Optional(IrType.I16, IrMissing.Null | IrMissing.Empty)));
    Assert.That(f.Parameters.Single().Type, Is.EqualTo(IrType.Variant), "a parameter is left as it is");
  }

  [Test]
  public void TheInterpreter_PrintsWhatCScriptPrints()
    => Assert.That(Interpreted(Imported()), Is.EqualTo(Printed));

  /// <summary>The two forms a target is given: the struct of a target that writes the set, the variant of every other.</summary>
  [Test]
  public void AsStructsAndAsVariants_TheInterpreterPrintsTheSame() {
    var module = Imported();
    var structs = IrMissingSets.ToStructs(module);
    var variants = IrMissingSets.ToVariants(module);
    Assert.That(IrVerifier.Verify(structs), Is.Empty);
    Assert.That(IrVerifier.Verify(variants), Is.Empty);
    Assert.That((Interpreted(structs), Interpreted(variants)), Is.EqualTo((Printed, Printed)));
    Assert.That(IrMissingSets.Of(variants), Is.Empty);
  }

  /// <summary>A local assigned a string as well stays a variant: an optional holds one kind.</summary>
  [Test]
  public void ALocalOfTwoKinds_StaysAVariant() {
    var result = VBScriptFrontend.Import("t.vbs", "Function G(n)\n  Dim v\n  If n = 1 Then v = 5\n  If n = 2 Then v = \"a\"\n  G = v\nEnd Function\nWScript.Echo G(1) & G(2) & G(3)\n");
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(result.Module!.Functions.Single(function => function.Name == "G").Locals.Single(local => local.Name == "v").Type, Is.EqualTo(IrType.Variant));
    Assert.That(Interpreted(result.Module), Is.EqualTo("5a"));
  }

  /// <summary>The translations, run: JavaScript, Python and C# write the set; VBScript, given the variant, runs in cscript.</summary>
  [TestCase("javascript")]
  [TestCase("python")]
  [TestCase("csharp")]
  [TestCase("vbscript")]
  [Category("EndToEnd")]
  public void TheTranslation_PrintsWhatCScriptPrints(string target) {
    var directory = Directory.CreateTempSubdirectory("polypiler-vbs-sets-").FullName;
    try {
      var source = Path.Combine(directory, "sets.vbs");
      File.WriteAllText(source, Script);
      var output = Path.Combine(directory, target);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([source, "--from", "vbscript", "--to", target, "--output", output], printed, error), Is.Zero, error.ToString());
      Assert.That(Run(target, output), Is.EqualTo(Printed));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string Run(string target, string output) {
    switch (target) {
      case "vbscript":
        var (exit, lines) = CScriptHost.Lines(File.ReadAllText(Path.Combine(output, "sets.vbs")) + "Call Main\n", "vbs-missing-sets");
        Assert.That(exit, Is.Zero);
        return lines;
      case "csharp":
        var program = HostFilesEndToEndTests.BuildProgram(File.ReadAllText(Path.Combine(output, "sets.cs")), output);
        return Start("dotnet", [program], output);
      case "python":
        return Start(OperatingSystem.IsWindows() ? "python" : "python3", ["-c", "import sets; sets.main()"], output);
      default:
        File.WriteAllText(Path.Combine(output, "run.mjs"), "const m = await import('./sets.mjs');\nm.Main();\n");
        return Start("node", [Path.Combine(output, "run.mjs")], output);
    }
  }

  private static string Start(string program, IEnumerable<string> arguments, string directory) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var text = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    Assert.That(process.WaitForExit(60000), Is.True);
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    return text.Result.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
  }

}
