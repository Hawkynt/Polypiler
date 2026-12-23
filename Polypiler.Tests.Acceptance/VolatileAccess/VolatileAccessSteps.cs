using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VolatileAccess;

/// <summary>The C++ function a scenario of the volatile accesses starts from (#2047 to #2051), imported once per scenario.</summary>
public sealed class VolatileSource {

  /// <summary>The imported module.</summary>
  public IrModule? Module { get; set; }

  /// <summary>The one function of the module.</summary>
  public IrFunction Function => this.Module!.Functions.Single();

  /// <summary>Imports the function, which must import without a diagnostic.</summary>
  public void Import(string source) {
    var result = CppFrontend.Import("volatile.cpp", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    this.Module = result.Module;
  }

  /// <summary>Runs a process to its end and gives its exit code and output.</summary>
  public static (int ExitCode, string Output, string Error) Run(string tool, IReadOnlyList<string> arguments, string directory) {
    var start = new ProcessStartInfo(tool) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output.Result, error);
  }

}

/// <summary>The step every feature of the volatile accesses begins with.</summary>
[Binding]
[Scope(Feature = "A step through a volatile pointer whose value is used"), Scope(Feature = "Volatile accesses in Rust"), Scope(Feature = "Volatile accesses on the JVM")]
[Scope(Feature = "Volatile accesses in MSIL"), Scope(Feature = "Volatile accesses in JavaScript")]
public sealed class VolatileSourceSteps(VolatileSource source) {

  [Given("^the C\\+\\+ function \"(.*)\"$")]
  public void TheFunction(string text) => source.Import(text);

}

/// <summary>The steps of <c>tests/features/lang/cpp/fe-cpp-volatile-steps.feature</c> (#2047).</summary>
[Binding, Scope(Feature = "A step through a volatile pointer whose value is used")]
public sealed class VolatileStepSteps(VolatileSource source) {

  private int[] _array = [];
  private object? _result;

  [When("^it is imported and run on \\[(.*)\\]$")]
  public void Run(string values) {
    this._array = [.. values.Split(", ").Select(int.Parse)];
    this._result = IrInterpreter.Call(source.Module!, source.Function.Name, [this._array]);
  }

  [Then("^it returns (-?\\d+) and the array is \\[(.*)\\]$")]
  public void Returns(int result, string values) {
    Assert.That(this._result, Is.EqualTo(result));
    Assert.That(this._array, Is.EqualTo(values.Split(", ").Select(int.Parse).ToArray()));
  }

  [Then("^the function makes one volatile load and one volatile store$")]
  public void OneLoadAndOneStore() {
    var body = source.Function.Body;
    var loads = IrTree.Nodes(body).OfType<IrArrayLoad>().Count(load => load.Array.Type.IsVolatile);
    var stores = IrTree.Nodes(body).OfType<IrBlockValue>().SelectMany(value => value.Body.Statements).OfType<IrStore>().Count(store => store.Array.Type.IsVolatile);
    Assert.That((loads, stores), Is.EqualTo((1, 1)));
  }

}
