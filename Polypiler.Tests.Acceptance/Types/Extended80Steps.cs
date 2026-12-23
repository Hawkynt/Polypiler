using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types.SoftFloat;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-extended80.feature</c>: the x87 double-extended format (#131).</summary>
[Binding, Scope(Feature = "x87 double-extended")]
public sealed class Extended80Steps {

  private readonly Dictionary<string, FloatValue> _operands = new(StringComparer.Ordinal);
  private FloatValue _constant;
  private FloatOutcome? _outcome;
  private FloatOutcome? _converted;
  private Diagnostic? _diagnostic;

  private static UInt128 Hex(string text) => UInt128.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static FloatValue F80(string literal) => new("f80", FloatLiteral.Encode(literal, Extended80Format.Instance));

  /// <summary>An operation with two literal operands.</summary>
  [When("^\"([^\"]+)\" is interpreted with a = (\\S+) and b = (\\S+)$")]
  public void Interpret(string operation, string a, string b)
    => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse(operation), [F80(a), F80(b)]);

  /// <summary>The encoding of the result.</summary>
  [Then("^the (?:bits of the result|result bits|bits|f80 bits) are (0x[0-9A-Fa-f]+)$")]
  public void Bits(string bits) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(this._outcome.Value.Bits, Is.EqualTo(Hex(bits)));
  }

  /// <summary>Named operands of a type.</summary>
  [Given("^a = (\\S+) and b = (\\S+) of type f80$")]
  public void Operands(string a, string b) {
    this._operands["%a"] = F80(a);
    this._operands["%b"] = F80(b);
  }

  /// <summary>An operation on named or literal operands, under a NaN policy.</summary>
  private FloatOutcome Run(string text, NanPolicy nan) {
    var space = text.IndexOf(' ', StringComparison.Ordinal);
    var operands = text[(space + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
      .Select(operand => this._operands.TryGetValue(operand, out var named) ? named : F80(operand)).ToList();
    return FloatEvaluator.Evaluate(FloatOperation.Parse(text[..space]), operands, nan);
  }

  /// <summary>An operation, its result then converted to <c>f64</c>.</summary>
  [When("^\"([^\"]+)\" is interpreted and the result converted to f64 with (\\[.*\\])$")]
  public void InterpretAndConvert(string text, string attributes) {
    this._outcome = this.Run(text, NanPolicy.Propagate);
    this._converted = FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.f64{attributes}"), [this._outcome.Value]);
  }

  /// <summary>The value of the <c>f64</c> conversion.</summary>
  [Then("^the f64 result is exactly (\\S+)$")]
  public void Double(string value)
    => Assert.That(BitConverter.UInt64BitsToDouble((ulong)this._converted!.Value.Bits), Is.EqualTo(double.Parse(value, CultureInfo.InvariantCulture)));

  /// <summary>An operation under the canonical NaN policy.</summary>
  [When("^\"([^\"]+)\" is interpreted with nan\\(canonical\\)$")]
  public void InterpretCanonical(string text) => this._outcome = this.Run(text, NanPolicy.Canonical);

  /// <summary>A constant <c>f80(bits 0x…)</c>.</summary>
  [Given("^the constant \"f80\\(bits (0x[0-9A-Fa-f]+)\\)\"$")]
  public void Constant(string bits) => this._constant = new("f80", Hex(bits));

  /// <summary>Verifies the constant.</summary>
  [When("^the module is verified$")]
  public void Verify() => this._diagnostic = FloatEvaluator.VerifyConstant(this._constant);

  /// <summary>The diagnostic of the constant.</summary>
  [Then("^verification fails with (PLY[0-9]{4}) naming \"([^\"]+)\"$")]
  public void Fails(string code, string kind) {
    Assert.That(this._diagnostic?.Code, Is.EqualTo(code));
    Assert.That(this._diagnostic!.Message, Does.Contain($"({kind})"));
  }

  /// <summary>An encoding.</summary>
  [Given("^the f80 bit pattern (0x[0-9A-Fa-f]+)$")]
  public void Pattern(string bits) => this._constant = new("f80", Hex(bits));

  /// <summary>Multiplies the encoding by a literal.</summary>
  [When("^it is multiplied by (\\S+) with (\\S+)$")]
  public void Multiply(string factor, string operation)
    => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse(operation), [this._constant, F80(factor)]);

}
