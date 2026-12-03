using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>The steps of <c>tests/features/ir/ir-interp.feature</c>: runs of the reference interpreter (#119).</summary>
[Binding, Scope(Feature = "Reference interpreter")]
public sealed class ReferenceInterpreterSteps {

  private IrModule? _module;
  private InterpreterOptions _options = InterpreterOptions.Default;
  private ExecutionResult? _result;

  private ExecutionResult Result => this._result!;

  /// <summary>Imports C# methods into a module.</summary>
  [Given("^the IR of \"(.*)\"$")]
  public void Methods(string methods) => this._module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods.Replace("\\\"", "\"")));

  /// <summary>Models a void external as an event of its arguments.</summary>
  [Given("^(\\w+) modelled as a ([\\w.]+):(\\w+) event$")]
  public void Modelled(string function, string kind, string channel)
    => this._options = this._options with { Externals = new ExternalModel().Emitting(function, kind, channel) };

  /// <summary>Sets the step budget.</summary>
  [Given("^MaxSteps ([0-9]+)$")]
  public void Budget(long steps) => this._options = this._options with { MaxSteps = steps };

  /// <summary>Runs a function without arguments.</summary>
  [When("^@(\\w+) is interpreted$")]
  public void Interpret(string function) => this._result = IrInterpreter.Run(this._module!, function, [], this._options);

  /// <summary>Runs a function with arguments, each of its parameter's type.</summary>
  [When("^@(\\w+) is interpreted with (.+)$")]
  public void InterpretWith(string function, string arguments) {
    var parameters = this._module!.Functions.Single(candidate => candidate.Name == function).Parameters;
    var values = arguments.Split(", ").Select((argument, index) => argument is "true" or "false"
      ? IrValue.Of(argument == "true")
      : IrValue.Of(parameters[index].Type, long.Parse(argument, CultureInfo.InvariantCulture)));
    this._result = IrInterpreter.Run(this._module, function, [.. values], this._options);
  }

  /// <summary>A returned value and the steps taken.</summary>
  [Then("^the outcome is Returned with value ([0-9]+) and ([0-9]+) steps$")]
  public void ReturnedIn(string value, long steps) {
    this.Returned(value);
    Assert.That(this.Result.Steps, Is.EqualTo(steps));
  }

  /// <summary>A returned value.</summary>
  [Then("^the outcome is Returned with value ([0-9]+)$")]
  public void Returned(string value) {
    Assert.That(this.Result.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(this.Result.Value!.ToString(), Is.EqualTo(value));
  }

  /// <summary>The trace, two events in order.</summary>
  [Then("^the trace is \"([^\"]+)\" followed by \"([^\"]+)\"$")]
  public void Trace(string first, string second)
    => Assert.That(this.Result.Trace.Select(effect => effect.ToString()), Is.EqualTo(new[] { first, second }));

  /// <summary>An abort after a number of steps.</summary>
  [Then("^the outcome is Aborted with (PLY[0-9]{4}) after exactly ([0-9]+) steps$")]
  public void AbortedAfter(string code, long steps) {
    this.Aborted(code);
    Assert.That(this.Result.Steps, Is.EqualTo(steps));
  }

  /// <summary>An abort whose message names something.</summary>
  [Then("^the outcome is Aborted with (PLY[0-9]{4}) naming \"([^\"]+)\"$")]
  public void AbortedNaming(string code, string name) {
    this.Aborted(code);
    Assert.That(this.Result.Diagnostic!.Message, Does.Contain($"'{name}'"));
  }

  /// <summary>No effect happened.</summary>
  [Then("^the trace contains no event$")]
  public void NoEvent() => Assert.That(this.Result.Trace, Is.Empty);

  /// <summary>The probes.</summary>
  [Then("^MaxFrameDepth is ([0-9]+) and Allocations is ([0-9]+)$")]
  public void Probes(int depth, long allocations)
    => Assert.That((this.Result.MaxFrameDepth, this.Result.Allocations), Is.EqualTo((depth, allocations)));

  private void Aborted(string code) {
    Assert.That(this.Result.Outcome, Is.EqualTo(Outcome.Aborted));
    Assert.That(this.Result.Diagnostic!.Code, Is.EqualTo(code));
  }

}
