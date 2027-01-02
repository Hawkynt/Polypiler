using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Python;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>The steps of <c>tests/features/ir/ir-storage-references.feature</c> and its <c>-python</c> and <c>-perl</c> siblings.</summary>
[Binding, Scope(Feature = "Storage references"), Scope(Feature = "Storage references in Python"), Scope(Feature = "Storage references in Perl")]
public sealed class StorageReferenceSteps {

  /// <summary>Every call of the fixture: each place, the aliasing, out and in, and the bounds trap where a reference is bound.</summary>
  private static readonly PrototypeCall[] _fixtureCalls = [
    new("Local", [1]), new("Element", [0]), new("Element", [2]), new("Field", [4]), new("Static", [3]),
    new("Aliased", [1]), new("Out", [9]), new("Out", [8]), new("In", [5]), new("Outside", [2]), new("Outside", [1])
  ];

  /// <summary>Every call of the fixture of spans (#3873): elements of the stack, of a part of an array and of a slice, and the bounds of each.</summary>
  private static readonly PrototypeCall[] _spanCalls = [
    new("Words", [1u]), new("Words", [uint.MaxValue]), new("Same", [int.MaxValue]), new("Part", [7]), new("Sliced", [0]), new("Sliced", [3]), new("Sliced", [5]),
    new("Model", [5]), new("OutAndIn", [255]), new("OutAndIn", [256]), new("Outside", [-1]), new("Outside", [1]), new("Outside", [2])
  ];

  private Type _compiled = typeof(Polypiler.Fixtures.Prototype.References.StorageReferences);
  private IrModule? _module;
  private PrototypeCall[] _calls = [];
  private IReadOnlyList<string> _outcomes = [];

  private IrModule Module => this._module ?? throw new AssertionException("no module was given");

  /// <summary>The fixture, imported by the C# frontend.</summary>
  [Given("^the prototype fixture \"(.*)\"$")]
  public void Fixture(string fixture) {
    this._module = PrototypeFixture.Imported(fixture);
    (this._calls, this._compiled) = fixture == "references/SpanElements" ? (_spanCalls, typeof(Polypiler.Fixtures.Prototype.References.SpanElements)) : (_fixtureCalls, this._compiled);
  }

  /// <summary>A sub <c>f</c> that returns a string.</summary>
  [Given("^the Perl sub \"(.*)\"$")]
  public void PerlSub(string sub) {
    var result = PerlFrontend.Import("alias.pl", sub + "\n1;\n", new PerlImportOptions { Contracts = "f.return: str" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    this._module = result.Module;
    this._calls = [new("f", []) { Returns = typeof(string) }];
  }

  /// <summary>The outcome of every call in the target, its own compiler or runtime running the translation.</summary>
  [When("^it is translated to (csharp|javascript|python|perl)$")]
  public void TranslatedTo(string target) {
    Assert.That(IrVerifier.Verify(this.Module), Is.Empty);
    this._outcomes = target switch {
      "csharp" => this.InCSharp(),
      "javascript" => this.InNode(),
      "perl" => this.InPerl(),
      _ => this.InPython()
    };
  }

  private IReadOnlyList<string> InCSharp() {
    var generated = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(this.Module)[0].Content);
    return [.. this._calls.Select(generated.Outcome)];
  }

  private IReadOnlyList<string> InNode() {
    Require("node");
    var directory = Directory.CreateTempSubdirectory("polypiler-references-").FullName;
    try {
      File.WriteAllText(Path.Combine(directory, "references.mjs"), LegalizedJavaScript.Emit(this.Module).Single().Content);
      return Toolchain.NodeOutcomes(directory, "references.mjs", this._calls);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private IReadOnlyList<string> InPython() {
    Require("python");
    var translated = PythonFixtures.Translate(this.Module);
    Assert.That(translated.Problems, Is.Empty);
    return PythonDriver.OutcomesAsync(translated.Source!, [.. this._calls.Select(call => call with { Method = translated.Names![call.Method] })]).GetAwaiter().GetResult();
  }

  /// <summary>Perl writes an outcome as the others do: the value, the elements of an array between brackets, a trap by its name.</summary>
  private IReadOnlyList<string> InPerl() {
    Require("perl");
    var module = PerlEmitter.Legalize(this.Module, () => Polypiler.Cli.PrecomputedImplementations.Module);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var file = PerlEmitter.Emit(module)[0];
    var names = PerlEmitter.FunctionNames(module);
    var calls = this._calls.Select(call => $"sub {{ {PerlNaming.Package(module.Name)}::{names[call.Method]}({string.Join(", ", call.Arguments.Select(Argument))}) }}");
    var directory = Directory.CreateTempSubdirectory("polypiler-references-").FullName;
    try {
      var path = Path.Combine(directory, file.Path);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, file.Content);
      File.WriteAllText(Path.Combine(directory, "run.pl"), $$"""
        use strict; use warnings; require './{{file.Path}}';
        for my $f ({{string.Join(", ", calls)}}) {
          my $r = eval { $f->() };
          print $@ =~ /^IndexOutOfRange/ ? 'trap: index out of range' : $@ || (ref $r ? '[' . join(',', @$r) . ']' : $r), "\n";
        }
        """);
      using var process = Process.Start(new ProcessStartInfo("perl", "run.pl") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
      var error = process.StandardError.ReadToEndAsync();
      var run = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")), file.Content);
      return [.. run.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n')];
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string Argument(object argument) => argument is byte[] bytes ? $"[{string.Join(", ", bytes)}]" : Convert.ToString(argument, CultureInfo.InvariantCulture)!;

  /// <summary>The functions of a C# source, each taking bytes.</summary>
  [Given("^the C# source \"(.*)\"$")]
  public void Source(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^it is translated to perl and F is called with the bytes 1 and 2$")]
  public void CalledInPerl() {
    this._calls = [new("F", [new byte[] { 1, 2 }])];
    this._outcomes = this.InPerl();
  }

  [Then("^the call gives (.*)$")]
  public void CallGives(string value) => Assert.That(this._outcomes, Is.EqualTo(new[] { value }));

  [Given("^a module that passes an element of a list by reference$")]
  public void AListElement() {
    var list = new IrLocal("l", IrType.List(IrType.I32));
    var reference = new IrLocal("x", IrType.I32) { Mode = IrLocalMode.Ref };
    var element = new IrRef(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list), new IrConst(IrType.I32, 0)]));
    this._module = new("M", [
      new("Set", false, IrType.Void, [reference], [], new([new IrRefStore(reference, new IrConst(IrType.I32, 1))])),
      new("F", true, IrType.Void, [list], [], new([new IrExprStmt(new IrCall("Set", IrType.Void, [element]))]))
    ]);
  }

  [When("^it is checked for perl$")]
  public void CheckedForPerl() => this._outcomes = [.. PerlEmitter.Check(this.Module).Select(problem => $"{problem.Code}: {problem.Message}")];

  [Then("^it is refused with \"(.*)\"$")]
  public void RefusedWith(string problem) => Assert.That(this._outcomes, Is.EqualTo(new[] { problem }));

  /// <summary>Ends the scenario as the attribute ends a test where the toolchain is missing.</summary>
  private static void Require(string toolchain) => new RequiresToolchainAttribute(toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));

  /// <summary>Every outcome is the one of the fixture as the C# compiler built it.</summary>
  [Then("^every call has the outcome of the compiled fixture$")]
  public void AsCompiled()
    => Assert.That(this._outcomes, Is.EqualTo(CompiledOutcomes(this._calls, this._compiled)));

  /// <summary>Guards the compiled fixture, whose <c>Static</c> writes a static field that every scenario shares (#2718).</summary>
  private static readonly object _compiledLock = new();

  /// <summary>
  /// The outcomes of calls of the fixture as the C# compiler built it, one caller at a time: the
  /// scenarios run in parallel and share the fixture's static field, so two callers at once would race
  /// on it (#2718).
  /// </summary>
  internal static IReadOnlyList<string> CompiledOutcomes(IEnumerable<PrototypeCall> calls, Type compiled) {
    lock (_compiledLock)
      return [.. calls.Select(call => PrototypeFixture.InvokedOutcome(compiled.GetMethod(call.Method)!, call))];
  }

  /// <summary>The target's <c>f()</c> is perl's, and so is the interpreter's.</summary>
  [Then("^f gives \"(.*)\"$")]
  public void Gives(string result) {
    Assert.That(IrInterpreter.Call(this.Module, "f", []), Is.EqualTo(result));
    Assert.That(this._outcomes, Is.EqualTo(new[] { PrototypeFixture.InterpretedOutcome(this.Module, this._calls[0]) }));
  }

}
