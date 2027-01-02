using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The sign of a zero in Perl (#4284): perl computes two whole numbers as integers, which have one zero, so a negation or a
/// product gives +0 where IEEE 754 gives -0. The oracle is the same arithmetic of .NET's doubles.
/// </summary>
[TestFixture]
public sealed class PerlZeroSignTests {

  private static readonly double[] _values = [0.0, -0.0, 1, -1, 2, 0.5, -0.5, double.Epsilon, -double.Epsilon, double.PositiveInfinity, double.NaN];

  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _y = L("y", IrType.F64);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);
  private static readonly IrLocal _r = L("r", IrType.F64);

  private static IrExpr Times(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Multiply, left, right);

  private static IrExpr Minus(IrExpr value) => new IrUnary(IrUnaryOp.Negate, value);

  private static IrExpr Real(IrExpr value) => new IrConvert(IrType.F64, value);

  private static string Perl(double value) => $"unpack('d', pack('Q', {BitConverter.DoubleToUInt64Bits(value).ToString(CultureInfo.InvariantCulture)}))";

  private static string Shown(double value)
    => double.IsNaN(value) ? "nan" : double.IsInfinity(value) ? (value < 0 ? "-inf" : "inf") : BitConverter.DoubleToInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

  private const string Show = "sub shown { my $v = $_[0]; return $v != $v ? 'nan' : $v == 9**9**9 ? 'inf' : $v == -9**9**9 ? '-inf' : unpack('H*', pack('d>', $v)); }\n";

  /// <summary>Runs <c>f</c> on every row of doubles in Perl, each value used in a sum before, which perl notes on it, and compares with .NET.</summary>
  private static void AgreesOnDoubles(IrModule module, Func<double[], double> oracle, IEnumerable<double[]> rows) {
    var cases = rows.ToArray();
    var expected = cases.Select(row => Shown(oracle(row)));
    var calls = cases.Select(row => $"{{ my @a = ({string.Join(", ", row.Select(Perl))}); my $s = 0; $s += $_ for @a; push @o, shown(M::f(@a)); }}\n");
    Assert.That(PerlReferenceTests.Run(module, $"{Show}my @o;\n{string.Concat(calls)}print join ' ', @o;"), Is.EqualTo(string.Join(' ', expected)), Emit(module));
  }

  private static void AgreesOnIntegers(IrModule module, Func<int[], double> oracle, IEnumerable<int[]> rows) {
    var cases = rows.ToArray();
    var expected = cases.Select(row => Shown(oracle(row)));
    Assert.That(PerlReferenceTests.Run(module, $"{Show}print join ' ', {string.Join(", ", cases.Select(row => $"shown(M::f({string.Join(", ", row)}))"))};"), Is.EqualTo(string.Join(' ', expected)), Emit(module));
  }

  [Test]
  public void ANegation_TurnsTheSignOfAZero() {
    AgreesOnDoubles(Returning(IrType.F64, [_x], Minus(R(_x))), row => -row[0], _values.Select(value => new[] { value }));
    AgreesOnDoubles(Returning(IrType.F64, [_x], Minus(Minus(R(_x)))), row => -(-row[0]), _values.Select(value => new[] { value }));
    AgreesOnDoubles(Returning(IrType.F64, [_x, _y], Minus(Bin(IrBinaryOp.Subtract, R(_x), R(_y)))), row => -(row[0] - row[1]), [[1, 1], [2, 1], [0.5, 0.5]]);
  }

  /// <summary>The product of any two doubles, one of them a product itself, or one a constant that is whole or not.</summary>
  [Test]
  public void AProduct_HasTheSignOfItsFactors() {
    AgreesOnDoubles(Returning(IrType.F64, [_x, _y], Times(R(_x), R(_y))), row => row[0] * row[1], _values.SelectMany(x => _values.Select(y => new[] { x, y })));
    AgreesOnDoubles(Returning(IrType.F64, [_x, _y], Times(Times(R(_x), F64(3)), R(_y))), row => row[0] * 3 * row[1], _values.SelectMany(x => _values.Select(y => new[] { x, y })));
    foreach (var factor in new[] { 2.0, -1.0, 0.5, -0.5, 0.0, -0.0 }) {
      AgreesOnDoubles(Returning(IrType.F64, [_x], Times(R(_x), F64(factor))), row => row[0] * factor, _values.Select(value => new[] { value }));
      AgreesOnDoubles(Returning(IrType.F64, [_x], Times(F64(factor), R(_x))), row => factor * row[0], _values.Select(value => new[] { value }));
    }
  }

  /// <summary>Integers made doubles: 0, 1 and -1 of the issue, and the product of two of them.</summary>
  [Test]
  public void AConvertedInteger_GivesTheZeroOfADouble() {
    AgreesOnIntegers(Returning(IrType.F64, [_i], Minus(Real(R(_i)))), row => -(double)row[0], [[0], [1], [-1]]);
    AgreesOnIntegers(Returning(IrType.F64, [_i], Times(Real(R(_i)), F64(-1))), row => row[0] * -1.0, [[0], [1], [-1]]);
    AgreesOnIntegers(Returning(IrType.F64, [_i], Times(F64(4), Real(R(_i)))), row => 4.0 * row[0], [[0], [1], [-1]]);
    AgreesOnIntegers(Returning(IrType.F64, [_i, _j], Times(Real(R(_i)), Real(R(_j)))), row => (double)row[0] * row[1], [[0, 0], [0, -1], [-1, 0], [0, 1], [-1, -1]]);
  }

  /// <summary>Two integers are written twice, which costs less than a lexical for each in a do block.</summary>
  [Test]
  public void TwoIntegers_AreNotHeld()
    => Assert.That(Emit(Returning(IrType.F64, [_i, _j], Times(Real(R(_i)), Real(R(_j))))), Does.Contain(" || _ply_zero_f64(($i + 0.0), ($j + 0.0))").And.Not.Contain("my ($_l, $_r)"));

  /// <summary>A binary32 keeps the sign, its rounding done behind the product.</summary>
  [Test]
  public void ABinary32_KeepsTheSign() {
    var x = L("x", IrType.F32);
    var wide = (IrExpr value) => new IrConvert(IrType.F64, value);
    AgreesOnIntegers(Returning(IrType.F64, [_i], wide(Minus(new IrConvert(IrType.F32, R(_i))))), row => -(float)row[0], [[0], [1], [-1]]);
    var module = new IrModule("M", [Function("f", IrType.F64, [_i], new IrDeclare(x, new IrConvert(IrType.F32, R(_i))), new IrReturn(wide(Times(R(x), F32(-2)))))]);
    AgreesOnIntegers(module, row => (float)row[0] * -2f, [[0], [1], [-1]]);
    AgreesOnDoubles(Returning(IrType.F64, [_x], wide(new IrConvert(IrType.F32, R(_x)))), row => (float)row[0], [[0.0], [-0.0], [0.1], [-2]]);
  }

  /// <summary>Profiles before perl 5.22 have no <c>POSIX::signbit</c>.</summary>
  [Test]
  public void AProfileWithoutSignbit_ReadsTheBits() {
    var text = Emit(Returning(IrType.F64, [_x, _y], Times(R(_x), R(_y))), PerlProfile.Perl56);
    Assert.That(text, Does.Contain(" || _ply_zero_f64($"));
    Assert.That(text, Does.Not.Contain("POSIX::signbit"));
  }

  /// <summary>Whether the text of the function repairs a zero.</summary>
  private static bool Repairs(params IrStmt[] body)
    => Emit(new IrModule("M", [Function("f", IrType.F64, [_x, _y, _i], body)]) { Constants = [.. body.SelectMany(IrTree.Nodes).OfType<IrConstRef>().Select(read => read.Constant)] }) is var text && (text.Contains("|| 0.0", StringComparison.Ordinal) || text.Contains("sin(", StringComparison.Ordinal) || text.Contains("_ply_zero", StringComparison.Ordinal) || text.Contains("|| -0.0", StringComparison.Ordinal));

  private static IrExpr Chosen(IrExpr condition) => new IrConditional(condition, F64(1), F64(2));

  /// <summary>Arithmetic whose zero nothing tells from the other one stays as short as it was.</summary>
  [Test]
  public void AZeroNothingReadsTheSignOf_IsLeft() {
    var product = Times(R(_x), R(_y));
    Assert.Multiple(() => {
      Assert.That(Repairs(new IrReturn(product)), Is.True);
      Assert.That(Repairs(new IrReturn(Chosen(Bin(IrBinaryOp.Less, product, Minus(R(_x)))))), Is.False, "a comparison");
      Assert.That(Repairs(new IrReturn(Bin(IrBinaryOp.Add, product, Minus(R(_y))))), Is.False, "a sum, whose zero perl makes +0");
      Assert.That(Repairs(new IrReturn(Real(new IrConvert(IrType.I32, product, IrConversion.Saturate)))), Is.False, "an integer");
      Assert.That(Repairs(new IrReturn(new IrIntrinsic(IrIntrinsicOp.Abs, IrType.F64, [product]))), Is.False, "a magnitude");
      Assert.That(Repairs(new IrExprStmt(product), new IrReturn(F64(1))), Is.False, "a value nothing takes");
      Assert.That(Repairs(new IrReturn(new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [product]))), Is.True, "a rounding hands it on");
      Assert.That(Repairs(new IrReturn(Bin(IrBinaryOp.Divide, F64(1), product))), Is.True, "a divisor");
      Assert.That(Repairs(new IrReturn(Bin(IrBinaryOp.Divide, product, F64(3)))), Is.True, "a dividend hands it on");
      Assert.That(Repairs(new IrReturn(Chosen(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, product, F64(3)), F64(1))))), Is.False, "a quotient that is compared");
      Assert.That(Repairs(new IrReturn(Bin(IrBinaryOp.Remainder, F64(5), product))), Is.False, "the divisor of a remainder");
      Assert.That(Repairs(new IrReturn(Bin(IrBinaryOp.Remainder, product, F64(5)))), Is.True, "the dividend of a remainder");
      Assert.That(Repairs(new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_x), F64(1)), product, F64(2)))), Is.True, "a choice hands it on");
    });
  }

  /// <summary>A variable shows the sign where something behind it does.</summary>
  [Test]
  public void AVariable_ShowsTheSignItsReadersSee() {
    var product = Times(R(_x), R(_y));
    Assert.Multiple(() => {
      Assert.That(Repairs(new IrDeclare(_r, product), new IrReturn(R(_r))), Is.True);
      Assert.That(Repairs(new IrDeclare(_r, product), new IrReturn(Chosen(Bin(IrBinaryOp.Less, R(_r), F64(1))))), Is.False);
      Assert.That(Repairs(new IrDeclare(_r, F64(1)), new IrAssign(_r, product), new IrReturn(Bin(IrBinaryOp.Add, R(_r), F64(1)))), Is.False);
      Assert.That(Repairs(new IrDeclare(_r, F64(1)), new IrReturn(Bin(IrBinaryOp.Add, new IrBind(_r, product), Bin(IrBinaryOp.Divide, F64(1), R(_r))))), Is.True, "bound in an expression");
      Assert.That(Repairs(new IrDeclare(_r, product), new IrReturn(new IrStep(R(_r), true, true, false))), Is.True, "the value before a step");
      Assert.That(Repairs(new IrDeclare(_r, null), new IrAssign(_r, product), new IrReturn(R(_r))), Is.True, "declared without a value");
    });
  }

  /// <summary>What a closure captures is read by it, and its own arithmetic is looked at as a function's is.</summary>
  [Test]
  public void AClosure_SeesWhatItCaptures() {
    var type = IrType.Function(IrType.F64);
    var made = L("g", type);
    IrStmt[] body(IrExpr inner) => [new IrDeclare(_r, Times(R(_x), R(_y))), new IrDeclare(made, new IrLambda(type, [_r], [], [], Block(new IrReturn(inner)))), new IrReturn(Bin(IrBinaryOp.Add, new IrInvoke(IrType.F64, R(made), []), F64(1)))];
    Assert.Multiple(() => {
      Assert.That(Repairs(body(R(_r))), Is.True);
      Assert.That(Repairs(new IrDeclare(made, new IrLambda(type, [_x], [], [], Block(new IrReturn(Minus(R(_x)))))), new IrReturn(new IrInvoke(IrType.F64, R(made), []))), Is.True);
    });
  }

  /// <summary>Factors that cannot make a -0, or whose product perl computes as doubles, need nothing.</summary>
  [Test]
  public void FactorsWithoutANegativeZero_NeedNothing() {
    var byteLocal = L("b", IrType.U8);
    var words = new IrModuleConst("Words", IrType.I32, [16]);
    var half = new IrModuleConst("Half", IrType.F64, [BitConverter.DoubleToInt64Bits(0.5)]);
    Assert.Multiple(() => {
      Assert.That(Repairs(new IrReturn(Times(R(_x), R(_x)))), Is.False, "a square");
      Assert.That(Repairs(new IrReturn(Times(R(_x), F64(0.5)))), Is.False, "a factor with a fraction");
      Assert.That(Repairs(new IrReturn(Times(F64(-0.5), R(_x)))), Is.False, "a factor with a fraction on the left");
      Assert.That(Repairs(new IrReturn(Times(Real(R(_i)), F64(4)))), Is.False, "an integer times a positive number");
      Assert.That(Repairs(new IrReturn(Times(Real(R(_i)), F64(-4)))), Is.True, "an integer times a negative number");
      Assert.That(Repairs(new IrDeclare(byteLocal, new IrConvert(IrType.U8, R(_i), IrConversion.Wrap)), new IrReturn(Times(Real(R(byteLocal)), Bin(IrBinaryOp.Add, Real(R(byteLocal)), F64(1))))), Is.False, "numbers not below zero");
      Assert.That(Repairs(new IrDeclare(byteLocal, new IrConvert(IrType.U8, R(_i), IrConversion.Wrap)), new IrReturn(Minus(Bin(IrBinaryOp.Add, Real(R(byteLocal)), F64(1))))), Is.True);
      Assert.That(Repairs(new IrReturn(Times(Real(new IrConstRef(words)), Real(R(_i))))), Is.False, "a constant of the module above zero");
      Assert.That(Repairs(new IrReturn(Times(new IrConstRef(half), R(_x)))), Is.False, "a constant of the module with a fraction");
      Assert.That(Repairs(new IrReturn(Minus(F64(3)))), Is.False, "a number that is no zero");
    });
  }

}
