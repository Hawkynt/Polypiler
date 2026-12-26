using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// O0062 computes the operand of a conversion that wraps to an integer of at most 64 bits modulo 2^32 or
/// 2^64, as it does under a mask (#3326). The expected values are <see cref="BigInteger"/> arithmetic
/// modulo the width of the target, and node 22's for the JavaScript source.
/// </summary>
[TestFixture]
public sealed class PyIntWrappingConversionTests {

  private static readonly IrLocal _a = new("a", IrType.BigInt), _b = new("b", IrType.BigInt);

  private static readonly BigInteger[] _values = [
    0, 1, -1, 127, 128, 255, 256, uint.MaxValue, (BigInteger)uint.MaxValue + 1, long.MaxValue, long.MinValue, ulong.MaxValue, (BigInteger)ulong.MaxValue + 1,
    BigInteger.One << 70, -(BigInteger.One << 70), BigInteger.Parse("-123456789012345678901234567890", System.Globalization.CultureInfo.InvariantCulture)
  ];

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrBinary B(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);

  private static IrBinary Shift(IrBinaryOp op, IrExpr left, int count) => new(op, left, new IrConst(IrType.I32, count));

  private static IrModule Converting(IrType type, IrExpr operand, IrConversion contract = IrConversion.Wrap)
    => new("M", [new IrFunction("F", true, type, [_a, _b], [], new IrBlock([new IrReturn(new IrConvert(type, operand, contract))]))]);

  private static (IrModule Module, List<string> Report) Specialized(IrModule module) {
    var result = PyIntSpecialization.Run(module);
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    return (result.Module, [.. result.Applications.Select(application => application.Name)]);
  }

  /// <summary>The operations left on integers of any size.</summary>
  private static List<IrExpr> Exact(IrModule module)
    => [.. module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary or IrUnary && node.Type.IsBigInt)];

  private static BigInteger Number(object? value) => BigInteger.Parse(((IFormattable)value!).ToString(null, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);

  private static BigInteger Wrapped(IrType type, BigInteger value) {
    var size = BigInteger.One << type.Bits;
    var low = ((value % size) + size) % size;
    return type.IsSigned && low >= size / 2 ? low - size : low;
  }

  private static void AssertComputes(IrModule module, IrType type, Func<BigInteger, BigInteger, BigInteger> exact) {
    foreach (var a in _values)
      foreach (var b in _values)
        Assert.That(Number(IrInterpreter.Call(module, "F", [a, b])), Is.EqualTo(Wrapped(type, exact(a, b))), $"{type}: F({a}, {b})");
  }

  private static IEnumerable<TestCaseData> Closed() {
    (string Name, IrExpr Operand, Func<BigInteger, BigInteger, BigInteger> Exact)[] rows = [
      ("add", B(IrBinaryOp.Add, R(_a), R(_b)), (a, b) => a + b),
      ("subtract", B(IrBinaryOp.Subtract, R(_a), R(_b)), (a, b) => a - b),
      ("multiply", B(IrBinaryOp.Multiply, R(_a), R(_b)), (a, b) => a * b),
      ("and", B(IrBinaryOp.And, R(_a), R(_b)), (a, b) => a & b),
      ("or", B(IrBinaryOp.Or, R(_a), R(_b)), (a, b) => a | b),
      ("xor", B(IrBinaryOp.Xor, R(_a), R(_b)), (a, b) => a ^ b),
      ("negate", new IrUnary(IrUnaryOp.Negate, R(_a)), (a, _) => -a),
      ("complement", new IrUnary(IrUnaryOp.BitNot, R(_a)), (a, _) => -a - 1),
      ("shift by 0", Shift(IrBinaryOp.ShiftLeft, R(_a), 0), (a, _) => a),
      ("shift by 7", Shift(IrBinaryOp.ShiftLeft, R(_a), 7), (a, _) => a << 7),
      ("shift by 31", Shift(IrBinaryOp.ShiftLeft, R(_a), 31), (a, _) => a << 31),
      ("shift by 32", Shift(IrBinaryOp.ShiftLeft, R(_a), 32), (a, _) => a << 32),
      ("shift by 63", Shift(IrBinaryOp.ShiftLeft, R(_a), 63), (a, _) => a << 63),
      ("shift by 64", Shift(IrBinaryOp.ShiftLeft, R(_a), 64), (a, _) => a << 64),
      ("shift by 200", Shift(IrBinaryOp.ShiftLeft, R(_a), 200), (a, _) => a << 200),
      ("nested", B(IrBinaryOp.Xor, B(IrBinaryOp.Multiply, B(IrBinaryOp.Add, R(_a), new IrBigConst(0x9E3779B97F4A7C15)), R(_b)), new IrUnary(IrUnaryOp.BitNot, R(_a))), (a, b) => ((a + 0x9E3779B97F4A7C15) * b) ^ (-a - 1))
    ];
    foreach (var type in new[] { IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64 })
      foreach (var (name, operand, exact) in rows)
        yield return new TestCaseData(type, operand, exact).SetArgDisplayNames(type.ToString(), name);
  }

  /// <summary>Every operation whose low bits depend on low bits alone, for every width: nothing exact is left, and the value is the exact one cut.</summary>
  [TestCaseSource(nameof(Closed))]
  public void AClosedOperation_IsComputedInAFixedWidth(IrType type, IrExpr operand, Func<BigInteger, BigInteger, BigInteger> exact) {
    var (module, report) = Specialized(Converting(type, operand));
    Assert.That(Exact(module), Is.Empty);
    Assert.That(report, Does.Contain($"applied: a conversion to {type} -> {(type.Bits <= 32 ? "u32" : "u64")} [wrap] [proof: range-facts]"));
    AssertComputes(module, type, exact);
  }

  /// <summary>A right shift, a division and a shift by a count nobody knows need the bits above, at the root as inside a sum.</summary>
  [Test]
  public void AnOperationThatIsNotClosed_StaysExact() {
    var three = new IrBigConst(3);
    var (root, report) = Specialized(Converting(IrType.U8, Shift(IrBinaryOp.ShiftRight, R(_a), 3)));
    Assert.That(Exact(root).Single(), Is.InstanceOf<IrBinary>().With.Property("Op").EqualTo(IrBinaryOp.ShiftRight));
    Assert.That(report, Has.None.StartsWith("applied: a conversion"));
    AssertComputes(root, IrType.U8, (a, _) => a >> 3);

    var (inner, _) = Specialized(Converting(IrType.U64, B(IrBinaryOp.Add, B(IrBinaryOp.Divide, R(_a), three), R(_b))));
    Assert.That(Exact(inner).Single(), Is.InstanceOf<IrBinary>().With.Property("Op").EqualTo(IrBinaryOp.Divide));
    AssertComputes(inner, IrType.U64, (a, b) => (a / 3) + b);

    var (unknown, _) = Specialized(Converting(IrType.U64, new IrBinary(IrBinaryOp.ShiftLeft, R(_a), new IrConvert(IrType.I32, B(IrBinaryOp.And, R(_b), new IrBigConst(0x7F))))));
    Assert.That(Exact(unknown), Has.Some.InstanceOf<IrBinary>().With.Property("Op").EqualTo(IrBinaryOp.ShiftLeft));
    AssertComputes(unknown, IrType.U64, (a, b) => a << (int)(b & 0x7F));
  }

  /// <summary>A variable that is no operation enters as its low bits, as it did.</summary>
  [Test]
  public void AVariable_IsConvertedAsItIs() {
    var (module, report) = Specialized(Converting(IrType.U64, R(_a)));
    Assert.That(report, Has.None.StartsWith("applied: a conversion"));
    AssertComputes(module, IrType.U64, (a, _) => a);
  }

  /// <summary>A conversion that traps needs the exact product: 2^32 * 2^32 does not fit, though its low bits do.</summary>
  [Test]
  public void AConversionThatTraps_KeepsTheExactProduct() {
    var (module, report) = Specialized(Converting(IrType.U64, B(IrBinaryOp.Multiply, R(_a), R(_b)), IrConversion.Trap));
    Assert.That(Exact(module), Has.Count.EqualTo(1));
    Assert.That(report, Has.None.StartsWith("applied: a conversion"));
    Assert.That(Number(IrInterpreter.Call(module, "F", [(BigInteger)uint.MaxValue, (BigInteger)uint.MaxValue])), Is.EqualTo((BigInteger)uint.MaxValue * uint.MaxValue));
    Assert.That(() => IrInterpreter.Call(module, "F", [BigInteger.One << 32, BigInteger.One << 32]), Throws.InstanceOf<IrException>().With.Message.Contains("integer overflow"));
  }

  /// <summary>The generator of a Cipher file: every word is held in u64, and no operation on integers of any size is left. node 22 gives the value.</summary>
  [Test]
  public void AMaskedGenerator_IsNativeArithmetic() {
    var imported = JavaScriptFrontend.Import("splitmix.mjs", """
      const MASK = 0xFFFFFFFFFFFFFFFFn;
      /** @param {number} count */
      export function splitmix(count) {
        let state = 0x9E3779B97F4A7C15n;
        let sum = 0n;
        for (let i = 0; i < count; ++i) {
          state = (state + 0x9E3779B97F4A7C15n) & MASK;
          let z = state;
          z = ((z ^ (z >> 30n)) * 0xBF58476D1CE4E5B9n) & MASK;
          z = ((z ^ (z >> 27n)) * 0x94D049BB133111EBn) & MASK;
          sum = (sum + (z ^ (z >> 31n))) & MASK;
        }
        return sum;
      }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    var (module, _) = Specialized(imported.Module!);
    Assert.That(Exact(module), Is.Empty);
    Assert.That(Number(IrInterpreter.Call(module, "splitmix", [1000.0])), Is.EqualTo((BigInteger)13642583720730662173UL));
  }

}
