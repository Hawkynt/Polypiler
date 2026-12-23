using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.DataFlow;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-tree-to-dir.feature</c> (#2208): a C# method imported into the tree
/// and converted by <see cref="TreeToDir"/>. The method is the one the shared step <c>the C# method "…"</c>
/// of <see cref="PrototypeSteps"/> gave.
/// </summary>
[Binding, Scope(Feature = "SSA construction from the tree")]
public sealed class TreeToDirSteps(PrototypeScenario scenario) {

  private IrModule? _module;
  private IrFunction? _tree;
  private byte[] _bytes = [];
  private DirFunction? _function;
  private readonly List<Diagnostic> _diagnostics = [];

  /// <summary>An async method that awaits.</summary>
  [Given("^a function containing an await$")]
  public void Await() => this.Import("static async System.Threading.Tasks.Task<int> F() { await System.Threading.Tasks.Task.CompletedTask; return 1; }");

  /// <summary>Converts the method.</summary>
  [When("^it is converted to DIR$")]
  public void Convert() {
    if (this._module is null)
      this.Import(scenario.Text);

    this._function = TreeToDir.Convert(this._module!, this._tree!, this._diagnostics);
  }

  /// <summary>The parameters of the block that tests the loop condition.</summary>
  [Then("^the loop header block has exactly the parameters (\\w+) and (\\w+)$")]
  public void HeaderParameters(string first, string second) {
    var header = this._function!.Blocks.Single(block => this._function.NameOf(block) == "loop");
    Assert.That(this._function.ParametersOf(header).Select(parameter => this._function.NameOf(parameter)), Is.EquivalentTo(new[] { first, second }));
  }

  /// <summary>What the function returns for one argument.</summary>
  [Then("^DirInterpreter returns (-?\\d+) for \\w+ = (-?\\d+)$")]
  public void ReturnsFor(int expected, int argument) => Assert.That(this.Run(argument), Is.EqualTo(expected));

  /// <summary>What the function of no arguments returns.</summary>
  [Then("^DirInterpreter returns (-?\\d+)$")]
  public void Returns(int expected) => Assert.That(this.Run(), Is.EqualTo(expected));

  /// <summary>The local lives in a region of one element: made from its value, read and written by element.</summary>
  [Then("^(\\w+) is accessed by load and store$")]
  public void LoadAndStore(string local) {
    var operations = this._function!.Blocks.SelectMany(this._function.InstructionsOf).Select(value => this._function.InstructionOf(value).Operation).ToList();
    Assert.Multiple(() => {
      Assert.That(this._tree!.Body.Statements.OfType<IrDeclare>().Select(declare => declare.Local.Name), Does.Contain(local));
      Assert.That(operations, Has.Some.EqualTo(new DirIntrinsic(IrIntrinsicOp.ArrayOf)));
      Assert.That(operations, Has.Some.InstanceOf<DirLoadElement>());
      Assert.That(operations, Has.Some.EqualTo(new DirIntrinsic(IrIntrinsicOp.Pin)));
    });
  }

  /// <summary>The warning that leaves the function a tree.</summary>
  [Then("^(PLY\\d{4}) is reported naming " + StepText.Quoted + "$")]
  public void ReportedNaming(string code, string construct) {
    Assert.That(this._function, Is.Null);
    Assert.That(this._diagnostics.Single().Code, Is.EqualTo(code));
    Assert.That(this._diagnostics.Single().Message, Does.Contain(construct));
  }

  /// <summary>The module still holds the function imported, and writes the bytes it wrote before the conversion.</summary>
  [Then("^the function is unchanged$")]
  public void Unchanged() {
    Assert.That(this._module!.Functions[0], Is.SameAs(this._tree));
    Assert.That(IrModuleFormat.Write(this._module), Is.EqualTo(this._bytes));
  }

  private void Import(string method) {
    this._module = CSharpFrontend.Import("Snippet.cs", $"public static class Snippet {{ {method} }}").Module!;
    this._tree = this._module.Functions[0];
    this._bytes = IrModuleFormat.Write(this._module);
  }

  private object? Run(params object[] arguments) => DirInterpreter.Run(new DirModule("m", [this._function!]), this._function!.Name, arguments);

}
