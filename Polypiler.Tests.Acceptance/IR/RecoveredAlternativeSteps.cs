using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>The steps of <c>tests/features/ir/ir-recovered-alternative.feature</c>: alternatives of recovered operations (#2194).</summary>
[Binding, Scope(Feature = "A recovered operation keeps the code it replaced")]
public sealed class RecoveredAlternativeSteps {

  private string _methods = "";
  private IrModule? _module;

  private IrModule Module => this._module!;

  private IrFunction F => this.Module.Functions.Single(function => function.Name == "F");

  /// <summary>The method of the scenario, in a class of its own.</summary>
  [Given("^F is the C# method " + StepText.Quoted + "$")]
  public void Method(string methods) => this._methods = methods;

  /// <summary>Imports the method and runs the rules at the level of the option, keeping the alternatives.</summary>
  [When("^it is imported and optimized with \"--opt (none|default)\"$")]
  public void Optimized(string level) => this._module = Optimizer.Run(PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(this._methods)), RecognitionFixtures.Options with {
    Level = level == "none" ? OptimizationLevel.None : OptimizationLevel.Default,
    KeepAlternatives = true
  }).Module;

  /// <summary>A function built in the IR whose return value is an alternative of two parts of different types.</summary>
  [Given("^a function F that returns an alternative of a u32 part and an i32 part$")]
  public void Mismatched() => this._module = new IrModule("M", [new IrFunction("F", true, IrType.U32, [], [],
    new IrBlock([new IrReturn(new IrAlternative(new IrConst(IrType.U32, 1), new IrConst(IrType.I32, 1)))]))]);

  /// <summary>The text of the function holds the expression.</summary>
  [Then("^the IR text of F holds " + StepText.Quoted + "$")]
  public void Holds(string text) => Assert.That(IrText.Of(this.Module with { Functions = [this.F] }), Does.Contain(text));

  /// <summary>The body of the function holds one statement alternative, and its original part holds the loop.</summary>
  [Then("^F holds one statement alternative whose original block contains the while loop$")]
  public void HoldsTheLoop() {
    var alternatives = this.F.Body.Statements.OfType<IrAlternativeStmt>().ToList();
    Assert.That(alternatives, Has.Count.EqualTo(1));
    Assert.That(alternatives[0].Original.Statements, Has.Some.InstanceOf<IrWhile>());
    Assert.That(IrVerifier.Verify(this.Module), Is.Empty);
  }

  /// <summary>The interpreter, running both parts of every alternative, returns the value.</summary>
  [Then(@"^the interpreter with CheckAlternatives returns (0x[0-9A-Fa-f]+|\d+) for F\((0x[0-9A-Fa-f]+|\d+)\)$")]
  public void Returns(string value, string argument) {
    var before = IrInterpreter.CheckAlternatives;
    IrInterpreter.CheckAlternatives = true;
    try {
      var parameter = this.F.Parameters[0].Type;
      var result = IrInterpreter.Call(this.Module, "F", [parameter == IrType.U32 ? (object)(uint)Number(argument) : (int)Number(argument)]);
      Assert.That(Convert.ToUInt64(result, CultureInfo.InvariantCulture) & 0xFFFFFFFF, Is.EqualTo(Number(value)));
    } finally {
      IrInterpreter.CheckAlternatives = before;
    }
  }

  /// <summary>The check of the C# backend, on the module as the optimizer left it, refuses the function.</summary>
  [Then("^the C# backend's check without legalization reports (PLY\\d{4}) naming " + StepText.Quoted + " in F$")]
  public void Refuses(string code, string text) {
    var problems = CSharpEmitter.Check(this.Module);
    Assert.That(problems.Select(problem => problem.Code), Is.EqualTo(new[] { code }));
    Assert.That(problems[0].Message, Does.Contain(text).And.Contain("'F'"));
  }

  /// <summary>The verifier refuses the module with the text.</summary>
  [Then("^the verifier reports (PLY\\d{4}) " + StepText.Quoted + "$")]
  public void Verifier(string code, string text) => Assert.That(IrVerifier.Verify(this.Module).Select(problem => (problem.Code, problem.Message)),
    Has.Some.Matches<(string Code, string Message)>(problem => problem.Code == code && problem.Message.Contains(text, StringComparison.Ordinal)));

  private static ulong Number(string text) => text.StartsWith("0x", StringComparison.Ordinal)
    ? ulong.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : ulong.Parse(text, CultureInfo.InvariantCulture);

}
