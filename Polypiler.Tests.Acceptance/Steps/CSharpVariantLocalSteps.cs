using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Steps;

/// <summary>The steps of <c>tests/features/lang/cs/be-cs-variant-locals.feature</c>.</summary>
[Binding, Scope(Feature = "Variant locals in C#")]
public sealed class CSharpVariantLocalSteps {

  private readonly IrLocal _value = new("value", IrType.Variant);
  private readonly IrLocal _local = new("local", IrType.Variant);
  private IrExpr? _made;
  private string _text = "";

  /// <summary>The variant of the tag: of the number 1 for a tag with a payload, of nothing otherwise.</summary>
  [Given("^a variant local declared as the variant of the tag (\\w+)$")]
  public void Declared(string tag) {
    var parsed = Enum.Parse<IrVariantTag>(tag);
    this._made = parsed == IrVariantTag.I64 ? new IrVariantOf(parsed, new IrConst(IrType.I64, 1)) : new IrVariantOf(parsed, null);
  }

  /// <summary>Nothing to do: the function of the next step assigns the parameter to the local.</summary>
  [Given("^assigned a parameter later$")]
  public void Assigned() { }

  /// <summary>F declares the local, assigns it its parameter and returns it.</summary>
  [When("^it is translated to csharp$")]
  public void Translated() {
    var function = new IrFunction("F", true, IrType.Variant, [this._value], [this._local], new IrBlock([
      new IrDeclare(this._local, this._made!),
      new IrAssign(this._local, new IrLocalRef(this._value)),
      new IrReturn(new IrLocalRef(this._local))
    ]));
    this._text = CSharpEmitter.Emit(new IrModule("M", [function]), CSharpProfile.Default).Single().Content;
  }

  /// <summary>The declaration names object, and the compiled F gives its argument back.</summary>
  [Then("^the local is declared object and F\\(\"(.*)\"\\) returns \"(.*)\"$")]
  public void Returns(string argument, string expected) {
    Assert.That(this._text, Does.Contain("object local = "));
    Assert.That(GeneratedCSharp.CompileSource(this._text).Method("F").Invoke(null, [argument]), Is.EqualTo(expected));
  }

}
