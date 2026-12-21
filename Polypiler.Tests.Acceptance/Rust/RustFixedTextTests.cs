using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// ECMA-262's <c>toFixed</c> in Rust (#1365), built by <c>rustc</c>: every class of number gives the
/// text node gives and the interpreter gives - a tie away from zero, a carry into a new digit, a
/// number below a tie that its shortest digits show as one, the minus sign of a negative number that
/// rounds to zero and none of -0, the text of a number from 1e21 on, of NaN and of the infinities, and
/// the exact digits of the most digits there are.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFixedTextTests {

  /// <summary>The number, the digits (0, 2 or 100), the text node 22 gives.</summary>
  private static readonly (double Value, int Digits, string Text)[] _cases = [
    (0.5, 0, "1"), (2.5, 0, "3"), (-2.5, 0, "-3"), (99.5, 0, "100"), (1.005, 2, "1.00"), (0.125, 2, "0.13"), (9.995, 2, "9.99"),
    (-0.0001, 2, "-0.00"), (-0.0, 2, "0.00"), (1e21, 2, "1e+21"), (-1e21, 0, "-1e+21"), (1e20, 2, "100000000000000000000.00"),
    (double.NaN, 2, "NaN"), (double.PositiveInfinity, 2, "Infinity"), (double.NegativeInfinity, 0, "-Infinity"),
    (123.456, 100, "123.4560000000000030695446184836328029632568359375000000000000000000000000000000000000000000000000000000"),
    (double.Epsilon, 100, "0." + new string('0', 100)),
    (0.1, 100, "0.1000000000000000055511151231257827021181583404541015625000000000000000000000000000000000000000000000")
  ];

  private static IrModule Module() {
    var x = new IrLocal("x", IrType.F64);
    IrFunction Fixed(string name, int digits) => new(name, true, IrType.String, [x], [],
      new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.FixedEcma, IrType.String, [new IrLocalRef(x), new IrConst(IrType.I32, digits)]))]));
    return new IrModule("Fixed", [Fixed("None", 0), Fixed("Two", 2), Fixed("Most", 100)]);
  }

  [Test]
  public async Task EveryNumber_IsWhatNodeAndTheInterpreterGive() {
    var module = Module();
    var calls = _cases.Select(@case => new PrototypeCall(@case.Digits switch { 0 => "None", 2 => "Two", _ => "Most" }, [@case.Value])).ToList();
    var expected = _cases.Select((@case, index) => PrototypeFixture.Outcome(@case.Text, calls[index].FreshArguments())).ToList();
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call)), Is.EqualTo(expected), "the interpreter");
    var actual = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index)
      if (actual[index] != expected[index])
        mismatches.Add($"({_cases[index].Value}).toFixed({_cases[index].Digits}): Rust {actual[index]}, node {expected[index]}");

    Assert.That(mismatches, Is.Empty);
  }

}
