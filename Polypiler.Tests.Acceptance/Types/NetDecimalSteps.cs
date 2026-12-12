using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types.Decimal;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-netdecimal.feature</c>: the .NET decimal (#897).</summary>
[Binding, Scope(Feature = ".NET decimal")]
public sealed class NetDecimalSteps {

  private FloatValue _a;
  private FloatValue _b;
  private FloatValue _constant;
  private FloatOutcome? _outcome;
  private Diagnostic? _diagnostic;

  private static FloatValue Operand(string text) => new("netdec", NetDecimalFormat.Instance.Parse(text));

  /// <summary>Evaluates an operation on two operands, rounding to nearest even.</summary>
  [When("^\"(\\w+)\" is interpreted on netdec operands (\\S+) and (\\S+)$")]
  public void Interpret(string op, string a, string b)
    => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"{op}.netdec[rne]"), [Operand(a), Operand(b)]);

  /// <summary>The printed result and its scale.</summary>
  [Then("^the result (?:prints as|is) (\\S+) with scale ([0-9]+)$")]
  public void Result(string text, int scale) {
    Assert.That(this._outcome!.Trap, Is.Null);
    Assert.That(NetDecimalFormat.Format(this._outcome.Value.Bits), Is.EqualTo(text));
    Assert.That(NetDecimalFormat.Unpack(this._outcome.Value.Bits).Scale, Is.EqualTo(scale));
  }

  /// <summary>Two operands, the first with its comment.</summary>
  [Given("^a = (\\S+) \\(decimal\\.MaxValue\\) and b = (\\S+)$")]
  public void Operands(string a, string b) {
    this._a = Operand(a);
    this._b = Operand(b);
    Assert.That(this._a.Bits, Is.EqualTo((UInt128)uint.MaxValue << 64 | ulong.MaxValue));
  }

  /// <summary>Evaluates the operation on the given operands.</summary>
  [When("^\"(.+) %a, %b\" is interpreted$")]
  public void InterpretGiven(string operation) => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse(operation), [this._a, this._b]);

  /// <summary>Evaluates an operation on constant operands.</summary>
  [When("^\"(\\S+(?: [^\\]]*\\])?) ([^%\\s]\\S*), ([^%\\s]\\S*)\" is interpreted$")]
  public void InterpretConstants(string operation, string a, string b)
    => this._outcome = FloatEvaluator.Evaluate(FloatOperation.Parse(operation), [Operand(a), Operand(b)]);

  /// <summary>The trap the operation raised.</summary>
  [Then("^the outcome is the trap (\\w+)$")]
  public void Trapped(string label) => Assert.That(this._outcome!.Trap, Is.EqualTo(label));

  /// <summary>A constant whose flags word holds a scale.</summary>
  [Given("^a netdec constant whose flags encode scale ([0-9]+)$")]
  public void Constant(uint scale) => this._constant = new("netdec", ((UInt128)(scale << 16) << 96) | 1);

  /// <summary>Checks the constant.</summary>
  [When("^the module is verified$")]
  public void Verify() => this._diagnostic = FloatEvaluator.VerifyConstant(this._constant);

  /// <summary>The code of the diagnostic.</summary>
  [Then("^verification fails with (PLY[0-9]{4})$")]
  public void Fails(string code) => Assert.That(this._diagnostic?.Code, Is.EqualTo(code));

}
