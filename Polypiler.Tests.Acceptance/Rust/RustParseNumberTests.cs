using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// ECMA-262's <c>StringToNumber</c> in Rust (#4757), which <c>===</c> and <c>Number(s)</c> read a text by, built by
/// <c>rustc</c>: every class of text gives the double node gives, bit for bit, and what the interpreter gives - the white
/// space at both ends, the empty text, the sign, the decimal literal without digits before or after its point, the words
/// Rust reads and ECMA-262 does not, the three radixes, a digit that is none, the rounding to even and the overflow.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustParseNumberTests {

  /// <summary>The text and the bits of what node gives for <c>Number(text)</c>.</summary>
  private static readonly (string Text, ulong Bits)[] _cases = [
    ("", 0x0), ("  \u00a0\ufeff\n", 0x0), ("42", 0x4045000000000000), (" -0 ", 0x8000000000000000), ("+.5", 0x3FE0000000000000),
    ("5.", 0x4014000000000000), ("1e3", 0x408F400000000000), ("1E-2", 0x3F847AE147AE147B), (".", 0x7FF8000000000000), ("e5", 0x7FF8000000000000),
    ("1e", 0x7FF8000000000000), ("--1", 0x7FF8000000000000), ("1 2", 0x7FF8000000000000), ("Infinity", 0x7FF0000000000000), ("+Infinity", 0x7FF0000000000000),
    ("-Infinity", 0xFFF0000000000000), ("infinity", 0x7FF8000000000000), ("inf", 0x7FF8000000000000), ("nan", 0x7FF8000000000000), ("NaN", 0x7FF8000000000000),
    ("0x1F", 0x403F000000000000), ("0XfF", 0x406FE00000000000), ("0x", 0x7FF8000000000000), ("0xg", 0x7FF8000000000000), ("-0x1", 0x7FF8000000000000),
    ("0b101", 0x4014000000000000), ("0B2", 0x7FF8000000000000), ("0o17", 0x402E000000000000), ("0O8", 0x7FF8000000000000), ("0x20000000000001", 0x4340000000000000),
    ("0x3ffffffffffffe80", 0x43CFFFFFFFFFFFFF), ("1e400", 0x7FF0000000000000), ("4.9e-324", 0x1), ("0.1", 0x3FB999999999999A), ("9007199254740993", 0x4340000000000000),
    ("1_0", 0x7FF8000000000000), ("12px", 0x7FF8000000000000), ("0", 0x0), ("00x1", 0x7FF8000000000000), ("\u00e9", 0x7FF8000000000000)
  ];

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task EveryText_IsWhatNodeAndTheInterpreterGive() {
    var text = new IrLocal("x", IrType.String);
    var module = new IrModule("Parse", [
      new IrFunction("Number", true, IrType.F64, [text], [], new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [new IrLocalRef(text)]))]))
    ]);
    var calls = _cases.Select(@case => new PrototypeCall("Number", [@case.Text])).ToList();
    var expected = _cases.Select((@case, index) => $"{@case.Text}: {PrototypeFixture.Outcome(BitConverter.UInt64BitsToDouble(@case.Bits), calls[index].FreshArguments())}").ToList();
    Assert.That(_cases.Select((@case, index) => $"{@case.Text}: {PrototypeFixture.InterpretedOutcome(module, calls[index])}"), Is.EqualTo(expected), "the interpreter");
    var actual = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic);
    Assert.That(_cases.Select((@case, index) => $"{@case.Text}: {actual[index]}"), Is.EqualTo(expected));
  }

}
