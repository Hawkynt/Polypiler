using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-number-text.feature</c> (#4600): the emitted class called by a Java program.</summary>
[Binding, Scope(Feature = "Numbers of text on the JVM")]
public sealed class JvmNumberTextSteps {

  private IrModule? _module;
  private IReadOnlyList<GeneratedFile> _files = [];
  private IReadOnlyList<Diagnostic> _diagnostics = [];
  private IReadOnlyList<(PrototypeCall Call, string Value)> _cases = [];
  private Func<string, Type> _results = _ => typeof(double);

  [Given("^the C# functions that read and write numbers$")]
  public void TheMembers() {
    this._module = PrototypeFixture.Import("Numbers.cs", JvmNumberTextCases.Source);
    var compiled = GeneratedCSharp.CompileSource(JvmNumberTextCases.Source);
    this._results = method => compiled.Method(method).ReturnType;
    this._cases = [.. JvmNumberTextCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
  }

  [Given("^the JavaScript fixture \"(.*)\"$")]
  public void TheFixture(string file) {
    var imported = JavaScriptFrontend.Import(file, File.ReadAllText(NumberTextFixtures.PathOf(file)));
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
    this._cases = GoNumberTextCases.ScriptCalls;
  }

  [Given("^a function that writes a double as Visual Basic does$")]
  public void TheVisualBasicText() {
    var number = new IrLocal("x", IrType.F64);
    this._module = new("M", [new("F", true, IrType.String, [number], [], new([new IrReturn(NumberTextOperations.VisualBasic(new IrLocalRef(number), '.'))]))]);
  }

  [When("^(?:they are|it is) translated to JVM bytecode for \"(.*)\"$")]
  public void Translate(string profile) {
    var parsed = JvmProfile.Parse(profile);
    this._module = this._module! with { Name = "Translated" };
    Assert.That(JvmEmitter.Check(this._module, parsed), Is.Empty);
    this._files = JvmEmitter.Emit(this._module, parsed, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [When("^it is checked for the JVM$")]
  public void Check() => this._diagnostics = JvmEmitter.Check(this._module!);

  [Then("^every call gives what (?:.NET|node) gives$")]
  public void GivesAll() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = this._cases.Select(entry => entry.Call).ToList();
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-number-text-").FullName;
    try {
      foreach (var file in this._files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      var list = Path.Combine(work, "calls.txt");
      JvmNumberTextCases.Write(list, calls);
      File.WriteAllText(Path.Combine(work, "Harness.java"), JvmNumberTextCases.Program("Translated", list));
      var outcomes = JvmNumberTextCases.Outcomes(JvmTools.Harness(work), calls, this._results);
      Assert.That(outcomes.Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(this._cases.Select(entry => $"{entry.Call}: {entry.Value}")));
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Then("^it is refused with (PLY\\d+)$")]
  public void Refused(string code) => Assert.That(this._diagnostics.Select(problem => problem.Code), Is.EqualTo(new[] { code }));

}
