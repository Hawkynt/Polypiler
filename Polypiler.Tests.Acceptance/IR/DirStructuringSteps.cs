using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-dir-structuring.feature</c> (#2209): a DIR function structured by
/// <see cref="DirToTree"/> and run by <see cref="IrInterpreter"/>.
/// </summary>
[Binding, Scope(Feature = "Structuring DIR into the tree")]
public sealed class DirStructuringSteps {

  /// <summary>A loop that swaps its two block arguments on every iteration and returns a * 10 + b.</summary>
  private const string Swap = """
    fn swap(a0: i32, b0: i32, n: i32) -> i32 {
    entry: jump header(a0, b0, 0)
    header(a: i32, b: i32, i: i32):
      c = lt.i32 i, n
      branch c, body(), done()
    body():
      i1 = add.i32 i, 1
      jump header(b, a, i1)
    done():
      t = mul.i32 a, 10
      r = add.i32 t, b
      return r
    }
    """;

  private DirFunction? _function;
  private IrFunction? _tree;
  private object? _result;
  private readonly List<Diagnostic> _diagnostics = [];

  /// <summary>The loop of the core feature.</summary>
  [Given("^the DIR function sum of the core feature$")]
  public void SumFunction() => this._function = DirText.Parse(DirInterpreterSteps.Sum);

  /// <summary>The two-entry loop of the irreducible fixtures.</summary>
  [Given("^the DIR function with blocks entry -> A, entry -> B, A -> B, B -> A, A -> exit$")]
  public void TwoEntryLoop()
    => this._function = DirText.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "dataflow", "irreducible", "two-entry.dir")));

  /// <summary>The loop that swaps its block arguments.</summary>
  [Given("^a loop that jumps to header\\(b, a\\) from header\\(a: i32, b: i32\\)$")]
  public void SwapLoop() => this._function = DirText.Parse(Swap);

  /// <summary>Structures the function.</summary>
  [When("^it is structured$")]
  public void Structure() {
    this._tree = DirToTree.Structure(this._function!, this._diagnostics);
    Assert.That(IrVerifier.Verify(new IrModule("m", [this._tree])), Is.Empty);
  }

  /// <summary>Structures the swap loop and runs it.</summary>
  [When("^it is structured and run for (\\d+) iterations from a = (-?\\d+), b = (-?\\d+)$")]
  public void StructureAndRun(int iterations, int a, int b) {
    this.Structure();
    this._result = this.Run(a, b, iterations);
  }

  /// <summary>The loops and switches of the tree.</summary>
  [Then("^the tree holds one IrWhile and no IrSwitch$")]
  public void OneWhile() {
    var statements = Statements(this._tree!.Body).ToList();
    Assert.That(statements.OfType<IrWhile>().Count(), Is.EqualTo(1));
    Assert.That(statements.OfType<IrSwitch>(), Is.Empty);
  }

  /// <summary>The dispatch loop: an endless loop around one switch over a local.</summary>
  [Then("^the tree holds one IrWhile\\(true\\) with an IrSwitch over a label local$")]
  public void DispatchLoop() {
    var loop = Statements(this._tree!.Body).OfType<IrWhile>().Single();
    Assert.That(loop.Condition, Is.EqualTo(new IrConst(IrType.Bool, 1)));
    var dispatch = (IrSwitch)loop.Body.Statements.Single();
    Assert.That(dispatch.Value, Is.TypeOf<IrLocalRef>());
    Assert.That(this._tree.Locals, Does.Contain(((IrLocalRef)dispatch.Value).Local));
  }

  /// <summary>The one diagnostic reported.</summary>
  [Then("^(PLY\\d{4}) is reported for the function$")]
  public void Reported(string code) {
    Assert.That(this._diagnostics.Single().Code, Is.EqualTo(code));
    Assert.That(this._diagnostics.Single().Message, Does.StartWith($"'{this._function!.Name}': "));
  }

  /// <summary>What the structured function returns for one argument.</summary>
  [Then("^IrInterpreter returns (-?\\d+) for \\w+ = (-?\\d+)$")]
  public void ReturnsFor(int expected, int argument) => Assert.That(this.Run(argument), Is.EqualTo(expected));

  /// <summary>The structured function and the DIR function, run on each input.</summary>
  [Then("^IrInterpreter agrees with DirInterpreter on the inputs (-?\\d+), (-?\\d+) and (-?\\d+)$")]
  public void Agrees(int first, int second, int third) {
    foreach (var input in new[] { first, second, third })
      Assert.That(this.Run(input), Is.EqualTo(DirInterpreter.Run(new DirModule("m", [this._function!]), this._function!.Name, [input])), $"input {input}");
  }

  /// <summary>The block arguments when the loop ended, read from a * 10 + b.</summary>
  [Then("^it returns a = (-?\\d+) and b = (-?\\d+)$")]
  public void ReturnsPair(int a, int b) => Assert.That(this._result, Is.EqualTo(a * 10 + b));

  private object? Run(params object[] arguments) => IrInterpreter.Call(new IrModule("m", [this._tree!]), this._tree!.Name, arguments);

  private static IEnumerable<IrStmt> Statements(IrStmt statement) {
    yield return statement;
    foreach (var inner in (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(Statements))
      yield return inner;
  }

}
