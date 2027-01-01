using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Numbers that are parsed for an integer (#4744): the form of the C++, and its values and exceptions in every standard
/// against the interpreter of the IR.
/// </summary>
[TestFixture]
public sealed class CppParsedIntegerTests {

  private static readonly IrLocal _s = L("s", IrType.String);
  private static readonly IrLocal _r = L("r", IrType.I32);

  // No digit, one, eight and nine of them, the limits of the types, and what parseInt takes beside digits.
  private static readonly string[] _texts = [
    "", "0", "f", "F", "z", "Z", "7f", "80", "ff", "100", "127", "128", "255", "256", "7fffffff", "80000000", "ffffffff", "1ffffffff", "2147483647", "2147483648",
    "zzzzzzzz", "00000000f", "123456789012345678901234", "-0", "-5", "+7", " 7", "7 ", "\t12", "0x1f", "0X1F", "-0x1f", "12z", "1.9", "g", "-", "@", "[", "`", "{", "/", ":", "\u00e9", "1\u00e9"
  ];

  private static readonly int[] _radices = [0, 1, 2, 10, 16, 36, 37];

  private static IrIntrinsic Parsed(params IrExpr[] arguments) => new(IrIntrinsicOp.ParseIntEcma, IrType.F64, arguments);

  private static IrModule Module(IrType type, IrExpr value) => new("Numbers", [Function("f", type, [_s, _r], new IrReturn(value))]);

  private static string Ran(IrModule module, string text, int radix) {
    try {
      return $"{Eval(module, "f", text, radix)}";
    } catch (IrTrapException) {
      return "trap";
    }
  }

  private static string Quoted(string text) => $"\"{string.Concat(text.Select(unit => $"\\{Convert.ToString(unit, 8).PadLeft(3, '0')}"))}\"";

  /// <summary>Holds <c>f</c> against the interpreter for every text and radix, and gives the C++20.</summary>
  private static string Written(IrModule module, params CppProfile[] profiles) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var calls = (from radix in _radices from text in _texts select (text, radix)).ToArray();
    var expected = calls.Select(call => $"{call.radix} {Quoted(call.text)} {Ran(module, call.text, call.radix)}");
    foreach (var profile in profiles) {
      var output = CompileAndRun(Legalize(module, profile), profile, $$"""
        #include "{{CppNaming.FileStem(module.Name)}}.hpp"
        #include <iostream>
        #include <stdexcept>
        #include <string>

        int main() {
          const std::string texts[] = { {{string.Join(", ", _texts.Select(Quoted))}} };
          for (int radix : { {{string.Join(", ", _radices)}} })
            for (const auto& text : texts) {
              try {
                std::cout << std::to_string({{CppNaming.Namespace(module.Name, null)}}::f(text, radix)) << '\n';
              } catch (const std::overflow_error&) {
                std::cout << "trap\n";
              }
            }
        }
        """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : null);
      var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
      Assert.That(calls.Zip(lines, (call, line) => $"{call.radix} {Quoted(call.text)} {line}"), Is.EqualTo(expected), $"{profile.Standard}");
    }

    return CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20)[1].Content;
  }

  private static IEnumerable<TestCaseData> Integers() {
    foreach (var (type, name) in new[] { (IrType.U8, "std::uint8_t"), (IrType.I8, "std::int8_t"), (IrType.U16, "std::uint16_t"), (IrType.I16, "std::int16_t"), (IrType.U32, "std::uint32_t"), (IrType.I32, "std::int32_t"), (IrType.U64, "std::uint64_t"), (IrType.I64, "std::int64_t") })
      foreach (var contract in new[] { IrConversion.Trap, IrConversion.Saturate })
        yield return new TestCaseData(type, contract, $"return ply_parse_int<{name}, {(contract == IrConversion.Trap ? "true" : "false")}>(s, r);").SetArgDisplayNames(name, $"{contract}");
  }

  [TestCaseSource(nameof(Integers))]
  public void AConversion_IsParsedAsAnInteger(IrType type, IrConversion contract, string expected)
    => Assert.That(Written(Module(type, new IrConvert(type, Parsed(R(_s), R(_r)), contract)), CppProfile.Cpp20), Does.Contain(expected));

  [Test]
  public void AWord_IsParsedAsOne()
    => Assert.That(Written(Module(IrType.I32, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Parsed(R(_s), R(_r))])), AllProfiles), Does.Contain("return ply_parse_int32(s, r);").And.Not.Contain("ply_parse_int<"));

  [Test]
  public void AnUnsignedWord_IsTheSameOne()
    => Assert.That(Written(Module(IrType.U32, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [Parsed(R(_s), R(_r))])), AllProfiles), Does.Contain("return static_cast<std::uint32_t>(ply_parse_int32(s, r));"));

  [Test]
  public void WithoutARadix_ItIsNone()
    => Assert.That(Written(Module(IrType.U8, new IrConvert(IrType.U8, Parsed(R(_s)), IrConversion.Trap)), AllProfiles), Does.Contain("ply_parse_int<std::uint8_t, true>(s, 0)"));

  [Test]
  public void ANumberThatStaysOne_IsADouble()
    => Assert.That(Written(Module(IrType.I32, new IrConvert(IrType.I32, Bin(IrBinaryOp.Add, Parsed(R(_s), R(_r)), F64(0.5)), IrConversion.Saturate)), CppProfile.Cpp20),
      Does.Contain("ply_parse_int_ecma(s, r)").And.Contain("ply_float_to_int<").And.Not.Contain("ply_short_digits"));

  [TestCase(IrIntrinsicOp.ParseNumberEcma, "ply_parse_number_ecma(s)")]
  [TestCase(IrIntrinsicOp.ParseFloatEcma, "ply_parse_float_ecma(s)")]
  public void AnotherParser_KeepsTheConversion(IrIntrinsicOp parser, string expected)
    => Assert.That(Written(Module(IrType.I32, new IrConvert(IrType.I32, new IrIntrinsic(parser, IrType.F64, [R(_s)]), IrConversion.Saturate)), CppProfile.Cpp20), Does.Contain($"ply_float_to_int<std::int32_t, false>({expected})"));

  [Test]
  public void AConversionToASmallerReal_StaysOne()
    => Assert.That(CppEmitter.Emit(Legalize(Module(IrType.F32, new IrConvert(IrType.F32, Parsed(R(_s), R(_r)), IrConversion.Wrap)), CppProfile.Cpp20), CppProfile.Cpp20)[1].Content, Does.Contain("static_cast<float>(ply_parse_int_ecma(s, r))"));

  [Test]
  public void AWideText_IsNarrowedFirst() {
    var imported = JavaScriptFrontend.Import("wide.js", """
      /** @param {string} s @returns {number} */
      export function f(s) { return (s === '\u0119' ? 1 : 0) + (parseInt(s, 16) | 0); }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(CppEmitter.Emit(Legalize(imported.Module!, CppProfile.Cpp20), CppProfile.Cpp20)[1].Content, Does.Contain("ply_parse_int32(ply_number_text(s, "));
  }

}
