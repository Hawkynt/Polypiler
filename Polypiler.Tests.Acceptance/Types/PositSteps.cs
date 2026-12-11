using System;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.SoftFloat;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-posit.feature</c>: posits (#898).</summary>
[Binding, Scope(Feature = "Posits")]
public sealed class PositSteps {

  private readonly Dictionary<string, FloatValue> _values = [];
  private readonly List<FloatOutcome> _outcomes = [];
  private TypeRegistryException? _failure;

  private static UInt128 Hex(string text) => UInt128.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static FloatOutcome Run(string operation, params FloatValue[] operands) => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), operands);

  /// <summary>Converts an encoding to <c>f64</c>.</summary>
  [When("^the (\\w+) bit pattern (0x[0-9A-Fa-f]+) is converted to f64$")]
  public void ToDouble(string type, string bits) => this._outcomes.Add(Run("FloatConvert.f64[rne]", new FloatValue(type, Hex(bits))));

  /// <summary>The value of the <c>f64</c> result.</summary>
  [Then("^the result is (\\S+)$")]
  public void Result(string value)
    => Assert.That(BitConverter.UInt64BitsToDouble((ulong)this._outcomes[^1].Value.Bits), Is.EqualTo(double.Parse(value, CultureInfo.InvariantCulture)));

  /// <summary>Two named constants.</summary>
  [Given("^a = (\\w+)\\(bits (0x[0-9A-Fa-f]+)\\) and b = (\\w+)\\(bits (0x[0-9A-Fa-f]+)\\)$")]
  public void Pair(string typeA, string a, string typeB, string b) {
    this._values["a"] = new(typeA, Hex(a));
    this._values["b"] = new(typeB, Hex(b));
  }

  /// <summary>One named constant.</summary>
  [Given("^(\\w+) = (\\w+)\\(bits (0x[0-9A-Fa-f]+)\\)$")]
  public void Single(string name, string type, string bits) => this._values[name] = new(type, Hex(bits));

  private FloatValue Operand(string type, string text) => text.StartsWith('%')
    ? this._values[text[1..]]
    : new(type, FloatLiteral.Encode(text, FloatFormats.Require(type)));

  private FloatOutcome Interpret(string text) {
    var space = text.IndexOf(' ', StringComparison.Ordinal);
    var operation = FloatOperation.Parse(text[..space]);
    var operands = text[(space + 1)..].Split(", ");
    return FloatEvaluator.Evaluate(operation, Array.ConvertAll(operands, operand => this.Operand(operation.Type, operand)));
  }

  /// <summary>Interprets two operations.</summary>
  [When("^\"([^\"]+)\" and \"([^\"]+)\" are interpreted$")]
  public void InterpretBoth(string first, string second) {
    this._outcomes.Add(this.Interpret(first));
    this._outcomes.Add(this.Interpret(second));
  }

  /// <summary>Interprets one operation.</summary>
  [When("^\"([^\"]+)\" is interpreted$")]
  public void InterpretOne(string text) => this._outcomes.Add(this.Interpret(text));

  /// <summary>The bits of the two results.</summary>
  [Then("^the bits are (0x[0-9A-Fa-f]+) and (0x[0-9A-Fa-f]+)$")]
  public void BothBits(string first, string second) {
    Assert.That(this._outcomes[^2].Value.Bits, Is.EqualTo(Hex(first)));
    Assert.That(this._outcomes[^1].Value.Bits, Is.EqualTo(Hex(second)));
  }

  /// <summary>The bits of the result.</summary>
  [Then("^the bits are (0x[0-9A-Fa-f]+)$")]
  public void Bits(string bits) => Assert.That(this._outcomes[^1].Value.Bits, Is.EqualTo(Hex(bits)));

  /// <summary>The result converted to <c>f64</c> is a NaN.</summary>
  [Then("^converting that value to f64 gives NaN$")]
  public void NaN() {
    this._values["nar"] = this._outcomes[^1].Value;
    var wide = Run("FloatConvert.f64[rne]", this._values["nar"]);
    Assert.That(double.IsNaN(BitConverter.UInt64BitsToDouble((ulong)wide.Value.Bits)), Is.True);
  }

  /// <summary>A comparison is true.</summary>
  [Then("^\"([^\"]+)\" is true$")]
  public void True(string text) => Assert.That(this.Interpret(text).Value.Bits, Is.EqualTo(UInt128.One));

  /// <summary>Resolves a spelling, keeping the refusal.</summary>
  [When("^the type \"([^\"]+)\" is resolved$")]
  public void Resolve(string spelling) {
    try {
      TypeRegistry.CreateDefault().Require(spelling);
    } catch (TypeRegistryException exception) {
      this._failure = exception;
    }
  }

  /// <summary>The code of the refusal.</summary>
  [Then("^resolution fails with (PLY[0-9]{4})$")]
  public void Fails(string code) => Assert.That(this._failure?.Diagnostic.Code, Is.EqualTo(code));

}
