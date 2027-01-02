using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tests.Frontends.VisualBasic;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-variants.feature</c> (#4881): the emitted class called by a Java program.</summary>
[Binding, Scope(Feature = "Values of a kind known at run time on the JVM")]
public sealed class JvmVariantSteps {

  private IrModule? _module;
  private int _cases;
  private IReadOnlyList<GeneratedFile> _files = [];
  private IReadOnlyList<string> _documented = [];

  [Given("^the module of values (of every kind|in every place|that hold .*|whose text may be missing)$")]
  public void TheModule(string values) {
    (var make, this._cases) = GoVariantCases.Modules[values];
    this._module = make();
  }

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheJavaScriptSource(string source) {
    var imported = JavaScriptFrontend.Import("module.js", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module;
  }

  [Given("^the Visual Basic fixture \"(.*)\"$")]
  public void TheVisualBasicFixture(string name) {
    this._module = ClassicCases.Import(name + ".bas", name + ".cases.txt");
    this._documented = ClassicCases.Lines(name + ".expected.txt");
  }

  [When("^it is translated to JVM bytecode for \"(.*)\"$")]
  public void Translate(string profile) {
    var parsed = JvmProfile.Parse(profile);
    var legalized = JvmEmitter.Legalize(this._module! with { Name = "Translated" }, () => PrecomputedImplementations.Module, parsed);
    Assert.That(JvmEmitter.Check(legalized, parsed), Is.Empty);
    this._files = JvmEmitter.Emit(legalized, parsed, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [Then("^every call gives what the interpreter gives$")]
  public void GivesTheInterpreters() {
    var calls = GoVariantCases.Calls(this._module!, this._cases);
    Assert.That(calls, Is.Not.Empty);
    Assert.That(JvmVariantCases.Outcomes(this.Printed(calls), this._module!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"),
      Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module!, call)}")));
  }

  [Then("^every expression gives the documented value$")]
  public void GivesTheDocumented() {
    PrototypeCall[] calls = [.. this._documented.Select((_, index) => new PrototypeCall(ClassicCases.Name(index), []))];
    Assert.That(JvmVariantCases.Outcomes(this.Printed(calls), this._module!, calls), Is.EqualTo(this._documented));
  }

  [Then("^(\\w+) of (-?\\d+) is \"(.*)\"$")]
  public void Gives(string function, int argument, string value) {
    var isFloat = this._module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsFloat;
    PrototypeCall[] calls = [new(function, [isFloat ? (double)argument : (object)argument])];
    Assert.That(JvmVariantCases.Outcomes(this.Printed(calls), this._module, calls), Is.EqualTo(new[] { value }));
  }

  [Then("^the call of (\\w+) throws \"(.*)\"$")]
  public void Throws(string function, string type)
    => Assert.That(this.Printed([new(function, [(object)0])]), Is.EqualTo("x" + type));

  private string Printed(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-variants-").FullName;
    try {
      foreach (var file in this._files)
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      var list = Path.Combine(work, "calls.txt");
      JvmNumberTextCases.Write(list, calls);
      File.WriteAllText(Path.Combine(work, "Harness.java"), JvmNumberTextCases.Program("Translated", list));
      return JvmTools.Harness(work);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
