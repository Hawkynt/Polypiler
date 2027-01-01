using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Steps;

/// <summary>The steps of <c>tests/features/lang/py/be-py-list-literals.feature</c>.</summary>
[Binding, Scope(Feature = "List literals in Python")]
public sealed class PythonListLiteralSteps {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private readonly List<IrFunction> _functions = [];
  private string _text = "";

  /// <summary>A function <c>make</c> that returns the literal of the operands, <c>none</c> for the empty one.</summary>
  [Given("^a function returning the list literal of (.*)$")]
  public void Literal(string operands) {
    IrExpr[] values = operands == "none" ? [] : [.. operands.Split(", ").Select(value => (IrExpr)new IrConst(IrType.I32, long.Parse(value, System.Globalization.CultureInfo.InvariantCulture)))];
    this._functions.Add(new IrFunction("make", true, Ints, [], [], new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListOf, Ints, values))])));
  }

  /// <summary>A function <c>grow</c> whose checked loop adds every element of its list to the list again.</summary>
  [Given("^a module with a checked loop that adds to the list it walks$")]
  public void Grow() {
    var (list, item) = (new IrLocal("list", Ints), new IrLocal("item", IrType.I32));
    var add = new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrLocalRef(item)]));
    this._functions.Add(new IrFunction("grow", true, IrType.Void, [list], [item], new IrBlock([
      new IrForEachCollection(new IrLocalRef(list), EnumerationMode.Checked, item, null, new IrBlock([add])),
      new IrReturn(null)
    ])));
  }

  /// <summary>The module of the functions in Python.</summary>
  [When("^it is translated to python$")]
  public void Translated() => this._text = PythonEmitter.Emit(new IrModule("M", [.. this._functions]), PythonProfile.Default).Single().Content;

  /// <summary><c>make</c> returns the display.</summary>
  [Then("^the function returns (.*)$")]
  public void Returns(string display) => Assert.That(this._text, Does.Contain("return " + display));

}
