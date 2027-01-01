using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The program's path in the IR (#1874): <see cref="IrHostOp.Program"/> is an operation of the process
/// without operands, run by the interpreter against a fixed host, checked by the verifier, kept by the
/// module format, and written by C# as the full path of its first command-line argument and by node as
/// the script it runs.
/// </summary>
[TestFixture]
public sealed class HostProgramTests {

  /// <summary>The program's path written to standard output, in brackets.</summary>
  private static IrModule Program() => new("HostProgram", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([
    new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("["), IrHost.Of(IrHostOp.Program), new IrStrConst("]")]))),
    new IrReturn(null)
  ]))]);

  private static string Interpret(IrModule module, FixedHost host) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    IrInterpreter.InstantiateHosted(module, host).Call("Run", []);
    return host.Output;
  }

  [Test]
  public void TheInterpreter_GivesTheHostsProgram()
    => Assert.That(Interpret(Program(), new FixedHost([], new Dictionary<string, string>()) { Program = @"C:\x\y.vbs" }), Is.EqualTo(@"[C:\x\y.vbs]"));

  [Test]
  public void TheFixedHost_HasAProgramUnlessGivenOne()
    => Assert.That(Interpret(Program(), new FixedHost([], new Dictionary<string, string>())), Is.EqualTo("[/fixed/program]"));

  [Test]
  public void TheProgram_IsAStringOfTheProcess() {
    Assert.That(IrHostOperations.TypeOf(IrHostOp.Program), Is.EqualTo(IrType.String));
    Assert.That(IrHostOperations.OperandsOf(IrHostOp.Program), Is.Empty);
    Assert.That(IrHostOperations.Name(IrHostOp.Program), Is.EqualTo("HostProgram"));
    Assert.That(IrHostOperations.IsFile(IrHostOp.Program), Is.False);
    Assert.That(IrHostOperations.IsFile(IrHostOp.Input), Is.True);
  }

  [Test]
  public void TheDirectories_FollowTheProgram_SoThatWrittenModulesKeepTheirNumbers()
    => Assert.That((int)IrHostOp.MakeDirectory, Is.EqualTo((int)IrHostOp.Program + 1));

  /// <summary>
  /// Every operation is of exactly one group, listed by name rather than by a range of numbers, so that
  /// an operation appended later is classified on purpose: this table fails until it is.
  /// </summary>
  [Test]
  public void EveryOperation_IsOfExactlyOneGroup() {
    var groups = new Dictionary<IrHostOp, string> {
      [IrHostOp.Arguments] = "process", [IrHostOp.WriteOutput] = "process", [IrHostOp.WriteError] = "process", [IrHostOp.Exit] = "process",
      [IrHostOp.Environment] = "process", [IrHostOp.Platform] = "process", [IrHostOp.Program] = "process", [IrHostOp.Random] = "process",
      [IrHostOp.SecureRandomBytes] = "process",
      [IrHostOp.Open] = "file", [IrHostOp.Read] = "file", [IrHostOp.ReadLine] = "file", [IrHostOp.WriteFile] = "file", [IrHostOp.Close] = "file",
      [IrHostOp.Exists] = "file", [IrHostOp.Remove] = "file", [IrHostOp.Input] = "file",
      [IrHostOp.MakeDirectory] = "file", [IrHostOp.RemoveDirectory] = "file", [IrHostOp.List] = "file", [IrHostOp.Size] = "file",
      [IrHostOp.IsDirectory] = "file", [IrHostOp.Modified] = "file", [IrHostOp.Rename] = "file", [IrHostOp.WorkingDirectory] = "file",
      [IrHostOp.StreamOpen] = "file", [IrHostOp.StreamCreate] = "file",
      [IrHostOp.WallClock] = "clock", [IrHostOp.LocalOffset] = "clock", [IrHostOp.MonotonicClock] = "clock", [IrHostOp.Sleep] = "clock",
      [IrHostOp.LocalIsDst] = "clock", [IrHostOp.LocalAbbreviation] = "clock",
      [IrHostOp.DigestNew] = "digest", [IrHostOp.DigestUpdate] = "digest", [IrHostOp.DigestFinish] = "digest"
    };
    Assert.That(Enum.GetValues<IrHostOp>(), Is.EquivalentTo(groups.Keys), "an operation without a group");
    foreach (var (op, group) in groups)
      Assert.That(IrHostOperations.IsFile(op) ? "file" : IrHostOperations.IsClock(op) ? "clock" : IrHostDigests.IsDigest(op) ? "digest" : "process", Is.EqualTo(group), op.ToString());
    Assert.That(groups.Keys.Count(op => IrHostOperations.IsFile(op) && IrHostOperations.IsClock(op)), Is.Zero);
  }

  [Test]
  public void TheVerifier_RefusesAProgramWithAnOperand()
    => Assert.That(IrVerifier.Verify(new IrModule("HostProgram", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([
      new IrExprStmt(new IrHost(IrHostOp.Program, IrType.String, [new IrStrConst("x")])), new IrReturn(null)]))])).Select(problem => problem.Message),
      Has.Some.Contains("HostProgram takes 0 operands, not 1"));

  [Test]
  public void TheModuleFormat_KeepsTheProgram() {
    var host = new FixedHost([], new Dictionary<string, string>()) { Program = "/p" };
    Assert.That(Interpret(IrModuleFormat.Read(IrModuleFormat.Write(Program())), host), Is.EqualTo("[/p]"));
  }

  [Test]
  public void CSharp_EveryProfile_TakesTheFullPathOfTheFirstArgument() {
    foreach (var profile in CSharpProfile.All)
      Assert.That(CSharpEmitter.Check(Program(), profile), Is.Empty, profile.Name);
    Assert.That(CSharpEmitter.Emit(Program(), CSharpProfile.Net100).Single().Content, Does.Contain("global::System.IO.Path.GetFullPath(global::System.Environment.GetCommandLineArgs()[0])"));
  }

  [Test]
  public void CSharp_WithoutTheProcess_RefusesTheProgram() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Process));
    Assert.That(CSharpEmitter.Check(Program(), CSharpProfile.Net100, table).Select(problem => problem.Message),
      Has.Some.EqualTo("host operation 'HostProgram' cannot be expressed in profile 'net10.0': it has no process"));
  }

  [Test]
  public void JavaScript_OnNode_TakesTheScript() {
    Assert.That(JavaScriptEmitter.Check(Program(), JavaScriptProfile.Default), Is.Empty);
    Assert.That(JavaScriptEmitter.Emit(Program(), JavaScriptProfile.Default).Single().Content, Does.Contain("$hostProgram()").And.Contain("process.argv[1]"));
  }

  [Test]
  public void JavaScript_InABrowser_RefusesTheProgram()
    => Assert.That(JavaScriptEmitter.Check(Program(), JavaScriptProfile.Parse("es2022", "esm") with { Host = JavaScriptHost.Browser }).Select(problem => problem.Message),
      Has.Some.EqualTo("host operation 'HostProgram' cannot be expressed in profile 'es2022': it has no process"));

  /// <summary>A C# program gives the full path of its assembly, which <c>dotnet</c> starts.</summary>
  [Test]
  [Category("EndToEnd")]
  public void CSharp_GivesItsOwnPath() {
    var text = CSharpEmitter.Emit(Program(), CSharpProfile.Net100).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-program-").FullName;
    try {
      var program = Path.Combine(work, "program.dll");
      var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
        .Select(RuntimeReferences.Of);
      var source = text + "\npublic static class PolypilerEntry { public static void Main() { HostProgram.Run(); } }\n";
      var compiled = CSharpCompilation.Create("program", [CSharpSyntaxTree.ParseText(source)], assemblies, new CSharpCompilationOptions(OutputKind.ConsoleApplication)).Emit(program);
      Assert.That(compiled.Success, Is.True, source);
      File.WriteAllText(Path.Combine(work, "program.runtimeconfig.json"),
        $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
      Assert.That(Start("dotnet", work, "program.dll"), Is.EqualTo($"[{program}]"), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A node program gives the full path of the script node runs, given relative to its folder.</summary>
  [Test]
  [Category("EndToEnd")]
  public void JavaScript_GivesTheScriptsPath() {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = JavaScriptEmitter.Emit(Program(), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-program-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "program" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const m = await import("./program{{profile.Extension}}");
        const module = m.default ?? m;
        (module.Run ?? module.run)();
        """);
      Assert.That(Start("node", work, "run.mjs"), Is.EqualTo($"[{Path.Combine(work, "run.mjs")}]"), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Start(string program, string directory, string argument) {
    var start = new ProcessStartInfo(program, [argument]) { WorkingDirectory = directory, RedirectStandardOutput = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return output;
  }

}
