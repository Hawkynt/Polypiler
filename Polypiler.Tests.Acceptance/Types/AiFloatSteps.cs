using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types.SoftFloat;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-aifloat.feature</c>: the reduced-precision floats (#889).</summary>
[Binding, Scope(Feature = "Reduced-precision floats")]
public sealed class AiFloatSteps {

  private string _blockType = "";
  private List<FloatValue> _operands = [];
  private FloatOutcome? _outcome;
  private readonly List<FloatOutcome> _outcomes = [];
  private Diagnostic? _diagnostic;

  private static UInt128 Hex(string text) => UInt128.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static float Single(FloatValue value) => BitConverter.UInt32BitsToSingle((uint)value.Bits);

  /// <summary>Converts an encoding to <c>f32</c>, rounding to nearest even.</summary>
  [When("^the (\\w+) bit pattern (0x[0-9A-Fa-f]+) is converted to f32$")]
  public void PatternToSingle(string type, string bits)
    => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("FloatConvert.f32[rne]"), [new FloatValue(type, Hex(bits))]);

  /// <summary>Converts an <c>f32</c> value under the attributes of a <c>FloatConvert</c>.</summary>
  [When("^the f32 value (\\S+) is converted to (\\w+) with (\\[.*\\])$")]
  public void FromSingle(string value, string type, string attributes) {
    var bits = FloatLiteral.Encode(value, FloatFormats.Require("f32"), RoundingMode.NearestEven);
    this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.{type}{attributes}"), [new FloatValue("f32", bits)]);
  }

  /// <summary>Converts one <c>f32</c> encoding under two attribute lists.</summary>
  [When("^the f32 bit pattern (0x[0-9A-Fa-f]+) is converted to (\\w+) with (\\[.*?\\]) and with (\\[.*?\\])$")]
  public void PatternTwice(string bits, string type, string first, string second) {
    foreach (var attributes in new[] { first, second })
      this._outcomes.Add(FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.{type}{attributes}"), [new FloatValue("f32", Hex(bits))]));
  }

  /// <summary>An operand of a block type.</summary>
  [Given("^an element of an (mxfp4<\\d+>) block$")]
  public void Element(string block) => this._blockType = block;

  /// <summary>Verifies a <c>FloatConvert</c> of the block operand.</summary>
  [When("^it is converted to f32 with FloatConvert$")]
  public void ConvertElement() => this._diagnostic = FloatEvaluator.Verify(FloatOperation.Parse("FloatConvert.f32[rne]"), [this._blockType]);

  /// <summary>A block of two elements under a scale.</summary>
  [Given("^an (mxfp4<\\d+>) block with scale e8m0 (0x[0-9A-Fa-f]+) and elements (0x[0-9A-Fa-f]+) and (0x[0-9A-Fa-f]+)$")]
  public void Block(string block, string scale, string first, string second) {
    this._blockType = block;
    this._operands = [new("e8m0", Hex(scale)), new("e2m1", Hex(first)), new("e2m1", Hex(second))];
  }

  /// <summary>Evaluates an opcode on the block.</summary>
  [When("^\"(\\w+)\" is interpreted$")]
  public void Interpret(string opcode) => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"{opcode}.{this._blockType}"), this._operands);

  /// <summary>The value of the <c>f32</c> result.</summary>
  [Then("^the result is (\\S+)$")]
  public void Result(string value) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(Single(this._outcome.Value), Is.EqualTo(float.Parse(value, CultureInfo.InvariantCulture)));
  }

  /// <summary>The encoding of the result.</summary>
  [Then("^the bit pattern is (0x[0-9A-Fa-f]+)$")]
  public void Bits(string expected) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(this._outcome.Value.Bits, Is.EqualTo(Hex(expected)));
  }

  /// <summary>The encodings of the two results.</summary>
  [Then("^the bit patterns are (0x[0-9A-Fa-f]+) and (0x[0-9A-Fa-f]+)$")]
  public void TwoBits(string first, string second)
    => Assert.That(this._outcomes.Select(outcome => outcome.Value.Bits), Is.EqualTo(new[] { Hex(first), Hex(second) }));

  /// <summary>The diagnostic of the verification.</summary>
  [Then("^verification fails with (PLY\\d{4})$")]
  public void Fails(string code) => Assert.That(this._diagnostic?.Code, Is.EqualTo(code));

  /// <summary>The <c>f32</c> results.</summary>
  [Then("^the f32 results are (\\S+) and (\\S+)$")]
  public void Results(string first, string second) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(this._outcome.Values.Select(Single), Is.EqualTo(new[] { float.Parse(first, CultureInfo.InvariantCulture), float.Parse(second, CultureInfo.InvariantCulture) }));
  }

}
