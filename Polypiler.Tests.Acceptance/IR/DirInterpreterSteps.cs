using System;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-dir-interpreter.feature</c> (#2207): a DIR function run by
/// <see cref="DirInterpreter"/>.
/// </summary>
[Binding, Scope(Feature = "The DIR interpreter")]
public sealed class DirInterpreterSteps {

  /// <summary>The loop of the scenario of <c>ir-dir-core.feature</c>.</summary>
  internal const string Sum = """
    fn sum(n: i32) -> i32 {
    entry: jump loop(0, 0)
    loop(i: i32, s: i32):
      c = lt.i32 i, n
      branch c, body(), exit(s)
    body():
      s2 = add.i32 s, i
      i2 = add.i32 i, 1
      jump loop(i2, s2)
    exit(r: i32): return r
    }
    """;

  private DirFunction? _function;
  private object? _result;
  private Exception? _error;

  /// <summary>The loop of the core feature.</summary>
  [Given("^the DIR function sum of the core feature$")]
  public void SumFunction() => this._function = DirText.Parse(Sum);

  /// <summary>A function of <c>a</c> and <c>b</c> that returns the value of one instruction.</summary>
  [Given("^a DIR function returning " + StepText.Quoted + "$")]
  public void Returning(string instruction)
    => this._function = DirText.Parse($"fn f(a: i32, b: i32) -> i32 {{\nentry:\n  r = {instruction}\n  return r\n}}");

  /// <summary>A function that enters the block given.</summary>
  [Given("^a DIR block " + StepText.Quoted + "$")]
  public void Block(string block) {
    var name = block[..block.IndexOf('(', StringComparison.Ordinal)];
    this._function = DirText.Parse($"fn f() {{\nentry: jump {name}()\n{block}\n}}");
  }

  /// <summary>Runs the loop.</summary>
  [When("^DirInterpreter runs it with n = (-?\\d+)$")]
  public void RunWithN(int n) => this.Run(DirInterpreterOptions.Default, n);

  /// <summary>Runs the function of two values.</summary>
  [When("^it runs with a = (-?\\d+) and b = (-?\\d+)$")]
  public void RunWithAB(int a, int b) => this.Run(DirInterpreterOptions.Default, a, b);

  /// <summary>Runs the function of no arguments within a budget.</summary>
  [When("^it runs with a budget of (\\d+) steps$")]
  public void RunWithBudget(long steps) => this.Run(new DirInterpreterOptions { MaxSteps = steps });

  /// <summary>The value returned.</summary>
  [Then("^it returns (-?\\d+)$")]
  public void Returns(int expected) {
    Assert.That(this._error, Is.Null);
    Assert.That(this._result, Is.EqualTo(expected));
  }

  /// <summary>The trap raised.</summary>
  [Then("^it raises the trap (\\w+)$")]
  public void Raises(string trap) {
    Assert.That(this._error, Is.TypeOf<IrTrapException>());
    Assert.That(((IrTrapException)this._error!).Trap, Is.EqualTo(Enum.Parse<IrTrap>(trap)));
  }

  /// <summary>The diagnostic the run ended with.</summary>
  [Then("^(PLY\\d{4}) is reported$")]
  public void Reported(string code) {
    Assert.That(this._error, Is.TypeOf<DirException>());
    Assert.That(((DirException)this._error!).Diagnostic.Code, Is.EqualTo(code));
  }

  private void Run(DirInterpreterOptions options, params object[] arguments) {
    try {
      this._result = DirInterpreter.Run(new DirModule("m", [this._function!]), this._function!.Name, arguments, options);
    } catch (Exception exception) when (exception is IrTrapException or DirException) {
      this._error = exception;
    }
  }

}
