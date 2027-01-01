using System;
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
/// ECMA-262's <c>parseInt</c> in Rust (#1365), built by <c>rustc</c> with overflow checks on and off:
/// every class of text and radix gives the double node gives, bit for bit, and what the interpreter
/// gives - the white space of ECMA-262, the sign, the prefix <c>0x</c>, a radix out of range, no digit,
/// the digits up to the first that is none, the correctly rounded decimal, the exact rounding to even
/// of a radix that is a power of two, the approximation of any other radix, and an overflow to infinity.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustParseIntTests {

  /// <summary>The text, the radix (0 for none), the bits of what node 22 gives.</summary>
  private static readonly (string Text, int Radix, ulong Bits)[] _cases = [
    ("0", 0, 0x0), ("-0", 0, 0x8000000000000000), ("  42abc", 0, 0x4045000000000000), ("\u00a0\ufeff+17", 0, 0x4031000000000000),
    ("0x1F", 0, 0x403F000000000000), ("0X", 0, 0x7FF8000000000000), ("ff", 16, 0x406FE00000000000), ("-0xff", 16, 0xC06FE00000000000),
    ("0x10", 8, 0x0), ("1e3", 0, 0x3FF0000000000000), ("12345678901234567890123", 0, 0x4484EA15B273B38A), ("z", 36, 0x4041800000000000),
    ("ZZZZZZZZZZZZZZZZZZ", 36, 0x45C0A9F2345C8E37), ("6666666666666666666666", 7, 0x43CB213CC3A81131), ("", 0, 0x7FF8000000000000),
    ("-", 0, 0x7FF8000000000000), ("9", 8, 0x7FF8000000000000), ("12", 1, 0x7FF8000000000000), ("12", 37, 0x7FF8000000000000),
    (new string('1', 55) + "0", 2, 0x4370000000000000), ("100000000000000000000000000000000000000000000000000000011", 2, 0x4370000000000000),
    ("fffffffffffffff8", 16, 0x43F0000000000000), ("fffffffffffffff7", 16, 0x43F0000000000000), ("fffffffffffffff80", 16, 0x4430000000000000),
    (new string('1', 1100), 2, 0x7FF0000000000000)
  ];

  private static IrModule Module() {
    var text = new IrLocal("x", IrType.String);
    var radix = new IrLocal("r", IrType.I32);
    return new IrModule("Parse", [
      new IrFunction("WithRadix", true, IrType.F64, [text, radix], [],
        new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [new IrLocalRef(text), new IrLocalRef(radix)]))])),
      new IrFunction("WithoutRadix", true, IrType.F64, [text], [],
        new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [new IrLocalRef(text)]))]))
    ]);
  }

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task EveryText_IsWhatNodeAndTheInterpreterGive(OverflowChecks checks) {
    var module = Module();
    var calls = _cases.Select(@case => @case.Radix == 0 ? new PrototypeCall("WithoutRadix", [@case.Text]) : new PrototypeCall("WithRadix", [@case.Text, @case.Radix])).ToList();
    var expected = _cases.Select((@case, index) => PrototypeFixture.Outcome(BitConverter.UInt64BitsToDouble(@case.Bits), calls[index].FreshArguments())).ToList();
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call)), Is.EqualTo(expected), "the interpreter");
    var actual = await RustRun.OutcomesAsync(module, calls, checks);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index)
      if (actual[index] != expected[index])
        mismatches.Add($"parseInt({_cases[index].Text[..Math.Min(40, _cases[index].Text.Length)]}, {_cases[index].Radix}): Rust {actual[index]}, node {expected[index]}");

    Assert.That(mismatches, Is.Empty);
  }

}
