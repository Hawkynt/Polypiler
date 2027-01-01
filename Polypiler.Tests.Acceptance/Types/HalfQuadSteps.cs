using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types.SoftFloat;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-halfquad.feature</c>: binary16 and binary128 (#384).</summary>
[Binding, Scope(Feature = "binary16 and binary128")]
public sealed class HalfQuadSteps {

  private FloatValue _value;
  private FloatValue _wide;
  private FloatValue _result;
  private string _ir = "";
  private Dictionary<string, string> _types = [];
  private string? _code;

  private static FloatValue Evaluate(string operation, params FloatValue[] operands) => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), operands).Value;

  /// <summary>Converts an f32 literal with an operation.</summary>
  [When("^the f32 value (\\S+) is converted with \"([^\"]*)\"$")]
  public void Convert(string literal, string operation)
    => this._result = Evaluate(operation, new FloatValue("f32", FloatLiteral.Encode(literal, IeeeBinaryFamily.Binary32)));

  /// <summary>Interprets an operation on literal operands of its own format.</summary>
  [When("^\"(\\S+) ([^\"]*)\" is interpreted$")]
  public void Interpret(string operation, string operands) {
    var parsed = FloatOperation.Parse(operation);
    var format = FloatFormats.Require(parsed.Type);
    this._result = Evaluate(operation, [.. operands.Split(',', StringSplitOptions.TrimEntries).Select(literal => new FloatValue(parsed.Type, FloatLiteral.Encode(literal, format)))]);
  }

  /// <summary>The bits of the result.</summary>
  [Then("^the bits are (0x[0-9A-Fa-f]+)$")]
  public void Bits(string bits) => Assert.That(this._result.Bits, Is.EqualTo(FloatLiteral.Bits(bits)));

  /// <summary>A value of binary16 by its bits.</summary>
  [Given("^the f16 bit pattern (0x[0-9A-Fa-f]+)$")]
  public void Pattern(string bits) => this._value = new("f16", FloatLiteral.Bits(bits));

  /// <summary>Widens the value to a format and narrows it back.</summary>
  [When("^it is converted to (\\w+) and back to f16 with \\[(\\w+)\\]$")]
  public void RoundTrip(string wide, string mode) {
    this._wide = Evaluate($"FloatConvert.{wide}[{mode}]", this._value);
    this._result = Evaluate($"FloatConvert.f16[{mode}]", this._wide);
  }

  /// <summary>The widened value, as binary64 prints it, and the bits after the way back.</summary>
  [Then("^the f64 value is (\\S+) and the f16 bits are (0x[0-9A-Fa-f]+)$")]
  public void RoundTripped(string value, string bits) {
    Assert.Multiple(() => {
      Assert.That(BitConverter.UInt64BitsToDouble((ulong)this._wide.Bits).ToString("R", CultureInfo.InvariantCulture), Is.EqualTo(double.Parse(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture)));
      Assert.That(this._result.Bits, Is.EqualTo(FloatLiteral.Bits(bits)));
    });
  }

  /// <summary>An instruction and the types of its operands.</summary>
  [Given("^the IR \"([^\"]*)\" with a of type (\\w+) and b of type (\\w+)$")]
  public void Instruction(string ir, string a, string b) {
    this._ir = ir;
    this._types = new() { ["a"] = a, ["b"] = b };
  }

  /// <summary>Verifies the instruction against its operands' types.</summary>
  [When("^the module is verified$")]
  public void Verify() {
    var match = Regex.Match(this._ir, @"^%\w+ = (\S+) (.*)$");
    var operands = match.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries).Select(operand => this._types[operand.TrimStart('%')]).ToList();
    this._code = FloatEvaluator.Verify(FloatOperation.Parse(match.Groups[1].Value), operands)?.Code;
  }

  /// <summary>The code verification fails with.</summary>
  [Then("^verification fails with (PLY[0-9]{4})$")]
  public void Fails(string code) => Assert.That(this._code, Is.EqualTo(code));

}
