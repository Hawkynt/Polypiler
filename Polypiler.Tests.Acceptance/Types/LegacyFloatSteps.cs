using System;
using System.Globalization;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types.SoftFloat;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-legacyfloat.feature</c>: IBM hexadecimal and VAX F floats (#896).</summary>
[Binding, Scope(Feature = "IBM hexadecimal and VAX F floats")]
public sealed class LegacyFloatSteps {

  private FloatValue _operand;
  private FloatOutcome? _outcome;

  private static UInt128 Hex(string text) => UInt128.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  /// <summary>An encoding of a legacy format.</summary>
  [Given("^the (\\w+) bit pattern (0x[0-9A-Fa-f]+)$")]
  public void Pattern(string type, string bits) => this._operand = new(type, Hex(bits));

  /// <summary>Converts the encoding to <c>f64</c>, rounding to nearest even.</summary>
  [When("^it is converted to f64$")]
  public void ToDouble() => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("FloatConvert.f64[rne]"), [this._operand]);

  /// <summary>Converts an encoding to <c>f64</c>.</summary>
  [When("^the (\\w+) bit pattern (0x[0-9A-Fa-f]+) is converted to f64$")]
  public void PatternToDouble(string type, string bits) {
    this.Pattern(type, bits);
    this.ToDouble();
  }

  /// <summary>Converts an <c>f64</c> value under the attributes of a <c>FloatConvert</c>.</summary>
  [When("^the f64 value (\\S+) is converted to (\\w+) with (\\[.*\\])$")]
  public void FromDouble(string value, string type, string attributes) {
    var bits = FloatLiteral.Encode(value, FloatFormats.Require("f64"), RoundingMode.NearestEven);
    this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.{type}{attributes}"), [new FloatValue("f64", bits)]);
  }

  /// <summary>The value of the <c>f64</c> result.</summary>
  [Then("^the result is (\\S+)$")]
  public void Result(string value) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(BitConverter.UInt64BitsToDouble((ulong)this._outcome.Value.Bits), Is.EqualTo(double.Parse(value, CultureInfo.InvariantCulture)));
  }

  /// <summary>The encoding of the result, and the encoding it is not.</summary>
  [Then("^the bit pattern is (0x[0-9A-Fa-f]+), not (0x[0-9A-Fa-f]+)$")]
  public void Bits(string expected, string other) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(this._outcome.Value.Bits, Is.EqualTo(Hex(expected)).And.Not.EqualTo(Hex(other)));
  }

  /// <summary>The trap the conversion raised.</summary>
  [Then("^the outcome is the trap (\\w+)$")]
  public void Trapped(string label) => Assert.That(this._outcome!.Trap, Is.EqualTo(label));

}
