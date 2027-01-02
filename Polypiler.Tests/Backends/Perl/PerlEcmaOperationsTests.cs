using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The operations JavaScript brings into the IR, written as Perl (#2441): ECMA-262's <c>ToInt32</c> and
/// <c>ToUint32</c>, <c>parseInt</c>, <c>parseFloat</c>, <c>toString(radix)</c> and a regular expression's
/// <c>test</c>. Each runs under perl on the happy path, the boundaries of its range and the values
/// JavaScript treats apart: NaN, the infinities, negative zero, numbers beyond 2^53 and 2^63.
/// </summary>
[TestFixture]
public sealed class PerlEcmaOperationsTests {

  private static readonly PerlProfile[] _profiles = [PerlProfile.Perl56, PerlProfile.Perl58, PerlProfile.Default];

  private static IrModule Conversions() {
    var d = L("d", IrType.F64);
    var s = L("s", IrType.String);
    var radix = L("radix", IrType.I32);
    return new IrModule("EcmaOps", [
      Function("toInt32", IrType.I32, [d], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [R(d)]))),
      Function("toUint32", IrType.U32, [d], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(d)]))),
      Function("parseInt", IrType.F64, [s], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(s)]))),
      Function("parseIntRadix", IrType.F64, [s, radix], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(s), R(radix)]))),
      Function("parseFloat", IrType.F64, [s], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseFloatEcma, IrType.F64, [R(s)])))
    ]);
  }

  [Test]
  public void NumberConversions_RunUnderPerl_OnEveryProfile() {
    var module = Conversions();
    foreach (var profile in _profiles) {
      Assert.That(PerlEmitter.Check(module, profile), Is.Empty, profile.Name);
      RunPerl(Emit(module, profile), "EcmaOps", """
        my $nan = unpack('d', pack('Q', 9221120237041090560));
        my $inf = 9**9**9;
        sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
        sub negzero { my ($v) = @_; return $v == 0 && sprintf('%g', $v) eq '-0'; }
        is(EcmaOps::to_int32($nan), 0, 'nan');
        is(EcmaOps::to_int32($inf), 0, 'inf');
        is(EcmaOps::to_int32(-$inf), 0, '-inf');
        is(EcmaOps::to_int32(3.9), 3, 'fraction');
        is(EcmaOps::to_int32(-3.9), -3, 'negative fraction');
        is(EcmaOps::to_int32(2147483647), 2147483647, 'int32 max');
        is(EcmaOps::to_int32(2147483648), -2147483648, 'int32 max + 1');
        is(EcmaOps::to_int32(-2147483648), -2147483648, 'int32 min');
        is(EcmaOps::to_int32(-2147483649), 2147483647, 'int32 min - 1');
        is(EcmaOps::to_int32(4294967301), 5, '2^32 + 5');
        is(EcmaOps::to_int32(1e20), 1661992960, 'beyond 2^63');
        is(EcmaOps::to_int32(1e19), -1981284352, 'beyond 2^63, negative');
        is(EcmaOps::to_int32(-1e20), -1661992960, 'below -2^63');
        is(EcmaOps::to_uint32(-1), 4294967295, 'uint -1');
        is(EcmaOps::to_uint32(4294967296), 0, 'uint 2^32');
        is(EcmaOps::to_uint32(1e19), 2313682944, 'uint beyond 2^63');
        is(EcmaOps::to_uint32($nan), 0, 'uint nan');
        is(EcmaOps::parse_int('  42abc'), 42, 'leading space and trailing text');
        is(EcmaOps::parse_int('0x1F'), 31, 'hexadecimal prefix');
        is(EcmaOps::parse_int('+7'), 7, 'plus');
        is(EcmaOps::parse_int('-12'), -12, 'minus');
        die 'negative zero' unless negzero(EcmaOps::parse_int('-0'));
        die 'empty' unless EcmaOps::parse_int('') != EcmaOps::parse_int('');
        die 'no digit' unless EcmaOps::parse_int('x') != EcmaOps::parse_int('x');
        is(EcmaOps::parse_int_radix('ff', 16), 255, 'radix 16');
        is(EcmaOps::parse_int_radix('0xff', 16), 255, 'radix 16 with prefix');
        is(EcmaOps::parse_int_radix('0xff', 10), 0, 'radix 10 keeps the prefix');
        is(EcmaOps::parse_int_radix('Zz', 36), 35 * 36 + 35, 'radix 36');
        is(EcmaOps::parse_int_radix('1012', 2), 5, 'radix 2 stops at a digit beyond it');
        is(EcmaOps::parse_int_radix('ffffffffffffffffff', 16), 4.722366482869645e21, 'beyond 2^53, rounded once');
        is(EcmaOps::parse_int_radix('17', 0), 17, 'radix 0 is 10');
        my $low = EcmaOps::parse_int_radix('1', 1);
        my $high = EcmaOps::parse_int_radix('1', 37);
        die 'radix 1' unless $low != $low;
        die 'radix 37' unless $high != $high;
        is(EcmaOps::parse_float('3.25abc'), 3.25, 'trailing text');
        is(EcmaOps::parse_float(' .5'), 0.5, 'leading point');
        is(EcmaOps::parse_float('1e3x'), 1000, 'exponent');
        is(EcmaOps::parse_float('-Infinityx'), -$inf, 'infinity');
        is(EcmaOps::parse_float('+Infinity'), $inf, 'plus infinity');
        die 'parseFloat negative zero' unless negzero(EcmaOps::parse_float('-0'));
        my $none = EcmaOps::parse_float('abc');
        die 'parseFloat nan' unless $none != $none;
        """);
    }
  }

  /// <summary>
  /// parseInt at radix 16 (#3197): 1 to 13 hex digits and nothing else take hex(), which gives them exactly below 2^52; the
  /// boundaries - 13 digits, 14 and 2^53 - 1, mixed case, leading zeros - and the other classes - a 0x prefix, a sign, white space
  /// on either side, a trailing non-digit, the empty string, no digit, radix 10 and 2 - give what node gives (node 22 on the same
  /// strings and radixes).
  /// </summary>
  [Test]
  public void HexDigits_TakeHex_EverythingElseTheGeneralParser() {
    var module = Conversions();
    var source = Emit(module, PerlProfile.Default);
    Assert.That(source, Does.Contain("if (defined $radix && $radix == 16 && $s =~ /\\A[0-9A-Fa-f]{1,13}\\z/) {"));
    foreach (var profile in _profiles)
      RunPerl(Emit(module, profile), "EcmaOps", """
        sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
        sub nan { my ($got, $what) = @_; die "$what: got $got, want NaN\n" unless $got != $got; }
        is(EcmaOps::parse_int_radix('ff', 16), 255, 'lower case');
        is(EcmaOps::parse_int_radix('FF', 16), 255, 'upper case');
        is(EcmaOps::parse_int_radix('aB', 16), 171, 'mixed case');
        is(EcmaOps::parse_int_radix('0', 16), 0, 'one digit');
        is(EcmaOps::parse_int_radix('00000000000ff', 16), 255, 'leading zeros');
        is(EcmaOps::parse_int_radix('1a2B3c4D5e6F7', 16), 460367961908983, '13 digits, mixed case');
        is(EcmaOps::parse_int_radix('fffffffffffff', 16), 4503599627370495, '13 digits, the largest');
        is(EcmaOps::parse_int_radix('10000000000000', 16), 4503599627370496, '14 digits');
        is(EcmaOps::parse_int_radix('1fffffffffffff', 16), 9007199254740991, '2^53 - 1');
        is(EcmaOps::parse_int_radix('0xff', 16), 255, 'a 0x prefix');
        is(EcmaOps::parse_int_radix('0Xff', 16), 255, 'a 0X prefix');
        is(EcmaOps::parse_int_radix('ff ', 16), 255, 'trailing space');
        is(EcmaOps::parse_int_radix('ffg', 16), 255, 'a trailing non-digit');
        is(EcmaOps::parse_int_radix(' ff', 16), 255, 'leading space');
        is(EcmaOps::parse_int_radix('+ff', 16), 255, 'plus');
        is(EcmaOps::parse_int_radix('-ff', 16), -255, 'minus');
        is(EcmaOps::parse_int_radix("ff\n", 16), 255, 'a trailing line break');
        is(EcmaOps::parse_int_radix('12ff', 10), 12, 'radix 10');
        is(EcmaOps::parse_int_radix('101', 2), 5, 'radix 2');
        nan(EcmaOps::parse_int_radix('ff', 10), 'hex digits at radix 10');
        nan(EcmaOps::parse_int_radix('', 16), 'empty');
        nan(EcmaOps::parse_int_radix('g', 16), 'no digit');
        nan(EcmaOps::parse_int_radix('zz', 16), 'no digit, two characters');
        """);
  }

  [Test]
  public void Radix_WritesTwoComplementAndSignMagnitude() {
    var i = L("i", IrType.I32);
    var b = L("b", IrType.U8);
    var l = L("l", IrType.I64);
    var module = new IrModule("RadixOps", [
      Function("hex8", IrType.String, [i], new IrReturn(NumberTextOperations.Radix(R(i), 16, 8, false, RadixMode.TwoComplement))),
      Function("hexUpper", IrType.String, [i], new IrReturn(NumberTextOperations.Radix(R(i), 16, 0, true, RadixMode.TwoComplement))),
      Function("octal", IrType.String, [i], new IrReturn(NumberTextOperations.Radix(R(i), 8, 0, false, RadixMode.TwoComplement))),
      Function("bits", IrType.String, [b], new IrReturn(NumberTextOperations.Radix(R(b), 2, 8, false, RadixMode.TwoComplement))),
      Function("long", IrType.String, [l], new IrReturn(NumberTextOperations.Radix(R(l), 16, 0, false, RadixMode.TwoComplement))),
      Function("base36", IrType.String, [i], new IrReturn(NumberTextOperations.Radix(R(i), 36, 0, false, RadixMode.SignMagnitude))),
      Function("base3", IrType.String, [l], new IrReturn(NumberTextOperations.Radix(R(l), 3, 4, false, RadixMode.SignMagnitude)))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "RadixOps", """
      sub is { my ($got, $want) = @_; die "got '$got', want '$want'\n" unless $got eq $want; }
      is(RadixOps::hex8(-1), 'ffffffff');
      is(RadixOps::hex8(255), '000000ff');
      is(RadixOps::hex_upper(-2147483648), '80000000');
      is(RadixOps::hex_upper(48879), 'BEEF');
      is(RadixOps::octal(8), '10');
      is(RadixOps::bits(5), '00000101');
      is(RadixOps::long(-1), 'ffffffffffffffff');
      is(RadixOps::base36(-35), '-z');
      is(RadixOps::base36(0), '0');
      is(RadixOps::base36(2147483647), 'zik0zj');
      is(RadixOps::base3(-5), '-0012');
      is(RadixOps::base3(9223372036854775807), '2021110011022210012102010021220101220221');
      """);
  }

  [Test]
  public void RegularExpression_MatchesWhatECMAScriptMatches() {
    var s = L("s", IrType.String);
    var module = new IrModule("RegexOps", [
      Function("isHex", IrType.Bool, [s], new IrReturn(RegexOperations.Test(R(s), "^[0-9a-f]+$", "i"))),
      Function("hasDigits", IrType.Bool, [s], new IrReturn(RegexOperations.Test(R(s), "\\d{2,3}", ""))),
      Function("never", IrType.Bool, [s], new IrReturn(RegexOperations.Test(R(s), "a[]", ""))),
      Function("slashes", IrType.Bool, [s], new IrReturn(RegexOperations.Test(R(s), "^a/b|c\\.d$", "")))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("=~ m/"));
    RunPerl(source, "RegexOps", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
      is(RegexOps::is_hex('00ffAB'), 1, 'hex in either case');
      is(RegexOps::is_hex('0g'), 0, 'not hex');
      is(RegexOps::is_hex("ab\n"), 0, 'the end is the end, not a line feed before it');
      is(RegexOps::is_hex(''), 0, 'empty');
      is(RegexOps::has_digits('a12b'), 1, 'two digits');
      is(RegexOps::has_digits('a1b'), 0, 'one digit');
      is(RegexOps::has_digits("\x{0661}\x{0662}"), 0, 'digits are ASCII');
      is(RegexOps::never('a'), 0, 'an empty class matches nothing');
      is(RegexOps::slashes('a/bc'), 1, 'a slash');
      is(RegexOps::slashes('xc.d'), 1, 'a point');
      is(RegexOps::slashes('xcxd'), 0, 'an escaped point');
      """);
  }

  [Test]
  public void PerlPatterns_WriteEveryCodeUnitOut() {
    Assert.That(RegexOperations.ToPerl("^a.b$", ""), Is.EqualTo("^a[\\x{0000}-\\x{0009}\\x{000B}\\x{000C}\\x{000E}-\\x{2027}\\x{202A}-\\x{FFFF}]b\\z"));
    Assert.That(RegexOperations.ToPerl("x[]", ""), Is.EqualTo("x(?!)"));
    Assert.That(RegexOperations.ToPerl("(?:ab)*", "i"), Is.EqualTo("(?:[Aa][Bb])*"));
    Assert.That(() => RegexOperations.ToPerl("a", "g"), Throws.ArgumentException);
  }

  /// <summary>
  /// The module's initialization casts a subclass to its base, which needs the @ISA of the class
  /// packages: the globals are package variables declared at the top and given their values after the
  /// packages. An empty block is left out, and a list that is a field is cleared through @{(do ...)}.
  /// </summary>
  [Test]
  public void Initialization_RunsAfterTheClassPackages_AndEmptyBlocksAndFieldListsAreValidPerl() {
    var animal = new IrClassType("Animal");
    var items = new IrField("Items", IrType.List(IrType.I32), false);
    animal.Define([items]);
    var animalCtor = new IrConstructor("Animal__ctor");
    animal.DefineMembers([animalCtor], [], [], []);
    var dog = new IrClassType("Dog");
    dog.Inherit(animal, []);
    dog.Define([]);
    var dogCtor = new IrConstructor("Dog__ctor");
    dog.DefineMembers([dogCtor], [], [], []);
    var animalSelf = L("self", IrType.Object(animal));
    var dogSelf = L("self", IrType.Object(dog));
    var pet = new IrGlobal("Pet", IrType.Object(animal), null);
    var count = new IrGlobal("Count", IrType.I32, I(3));
    var module = new IrModule("Zoo", [
      Function("Animal__ctor", false, IrType.Void, [animalSelf],
        new IrFieldStore(R(animalSelf), items, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrFieldLoad(R(animalSelf), items), I(1)])),
        new IrReturn(null)),
      Function("Dog__ctor", false, IrType.Void, [dogSelf], new IrExprStmt(new IrCall("Animal__ctor", IrType.Void, [R(dogSelf)])), new IrReturn(null)),
      Function("Init", false, IrType.Void, [],
        Block(),
        Block(Block()),
        new IrGlobalAssign(pet, new IrCast(IrType.Object(animal), new IrNew(IrType.Object(dog), dogCtor, []))),
        new IrReturn(null)),
      Function("Clear", IrType.I32, [],
        new IrExprStmt(new IrCollection(IrCollectionOp.ListClear, IrType.Void, [new IrFieldLoad(new IrGlobalRef(pet), items)])),
        new IrReturn(Bin(IrBinaryOp.Add, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrFieldLoad(new IrGlobalRef(pet), items)]), new IrGlobalRef(count))))
    ]) { Types = [animal, dog], Globals = [pet, count], Initializer = "Init" };
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("our $_g_pet;\nour $_g_count;\n"));
    Assert.That(source.IndexOf("$_g_count = 3;", StringComparison.Ordinal), Is.GreaterThan(source.IndexOf("package Zoo::Dog;", StringComparison.Ordinal)));
    Assert.That(source, Does.Not.Contain("{\n    }"));
    RunPerl(source, "Zoo", """
      die 'the pet' unless ref($Zoo::_g_pet) eq 'Zoo::Dog';
      die 'the list' unless @{$Zoo::_g_pet->{items}} == 1;
      die 'cleared' unless Zoo::clear() == 3;
      """);
  }

  /// <summary>
  /// A statement inside an expression that does not run first - under <c>&amp;&amp;</c> - is the call of a
  /// closure where it stands (#1994): it runs only when the operand is evaluated, and what it assigns
  /// to a variable of the sub is seen after it.
  /// </summary>
  [Test]
  public void StatementInsideAnExpression_IsAClosureCall_ThatSharesTheVariablesOfTheSub() {
    var x = L("x", IrType.I32);
    var n = L("n", IrType.I32);
    var block = new IrBlockValue(Block(new IrAssign(n, Bin(IrBinaryOp.Add, R(n), R(x)))), Bin(IrBinaryOp.Greater, R(n), I(5)));
    var module = new IrModule("Values", [
      Function("count", IrType.I32, [x],
        new IrDeclare(n, I(1)),
        new IrIf(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, R(x), I(0)), block), Block(new IrReturn(Bin(IrBinaryOp.Add, R(n), I(100)))), null),
        new IrReturn(R(n)))
    ]);
    var source = Legalized(module);
    Assert.That(source, Does.Contain("sub {"));
    RunPerl(source, "Values", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
      is(Values::count(10), 111, 'the body ran and the value held');
      is(Values::count(2), 3, 'the body ran and the value did not hold');
      is(Values::count(-4), 1, 'the body did not run');
      """);
  }

  /// <summary>
  /// ECMA-262's <c>Math.round</c> rounds a half up, towards positive infinity, and keeps the sign of a
  /// zero it rounds to: -0.5 and -0.3 give -0.
  /// </summary>
  [Test]
  public void RoundHalfUp_IsMathRound_OnEveryProfile() {
    var d = L("d", IrType.F64);
    var module = new IrModule("Rounds", [
      Function("round", IrType.F64, [d], new IrReturn(new IrIntrinsic(IrIntrinsicOp.RoundHalfUp, IrType.F64, [R(d)])))
    ]);
    foreach (var profile in _profiles)
      RunPerl(Emit(module, profile), "Rounds", """
        sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
        sub negzero { my ($v) = @_; return $v == 0 && sprintf('%g', $v) eq '-0'; }
        is(Rounds::round(2.5), 3, 'half up');
        is(Rounds::round(-2.5), -2, 'negative half towards positive infinity');
        is(Rounds::round(-2.6), -3, 'below the half');
        is(Rounds::round(2.4999), 2, 'just below the half');
        die "-0.5\n" unless negzero(Rounds::round(-0.5));
        die "-0.3\n" unless negzero(Rounds::round(-0.3));
        die "-0\n" unless negzero(Rounds::round(unpack('d', pack('Q', 9223372036854775808))));
        die "0.3\n" if negzero(Rounds::round(0.3));
        my $inf = 9**9**9;
        is(Rounds::round($inf), $inf, 'infinity');
        my $nan = Rounds::round(unpack('d', pack('Q', 9221120237041090560)));
        die "nan\n" unless $nan != $nan;
        """);
  }

  /// <summary>
  /// ECMA-262's <c>toFixed</c>: the exact value of the double rounded, a tie to the larger magnitude,
  /// the sign of a negative number kept where it rounds to zero, from 1e21 on the text of the number.
  /// The results are node's.
  /// </summary>
  [TestCase(1.005, 2, "1.00")]
  [TestCase(2.5, 0, "3")]
  [TestCase(-2.5, 0, "-3")]
  [TestCase(0.5, 0, "1")]
  [TestCase(1.45, 1, "1.4")]
  [TestCase(-0.0001, 2, "-0.00")]
  [TestCase(-0.0, 2, "0.00")]
  [TestCase(123.456, 10, "123.4560000000")]
  [TestCase(1e21, 2, "1e+21")]
  [TestCase(999.995, 2, "1000.00")]
  [TestCase(0.000001, 7, "0.0000010")]
  [TestCase(5e-324, 3, "0.000")]
  [TestCase(9.995, 2, "9.99")]
  [TestCase(99.5, 0, "100")]
  [TestCase(1.23e20, 1, "123000000000000000000.0")]
  [TestCase(double.NaN, 2, "NaN")]
  public void Fixed_IsToFixed(double value, int digits, string expected) {
    var module = new IrModule("Fixed", [
      Function("fixed", IrType.String, [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.FixedEcma, IrType.String, [F64(value), I(digits)])))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "Fixed", $$"""
      my $got = Fixed::fixed();
      die "got $got\n" unless $got eq '{{expected}}';
      """);
  }

  /// <summary>
  /// Perl adds and multiplies integers exactly, where IEEE 754 rounds a result beyond 2^53: a sum or a
  /// product of <c>f64</c> whose bound is not known, and a 64-bit integer converted, are rounded to a
  /// double as JavaScript rounds them (node's results). A product of bytes needs no rounding.
  /// </summary>
  [Test]
  public void FloatArithmetic_BeyondTwoToTheFiftyThree_RoundsAsIeee() {
    var a = L("a", IrType.F64);
    var b = L("b", IrType.F64);
    var u = L("u", IrType.U64);
    var x = L("x", IrType.U8);
    var module = new IrModule("Floats", [
      Function("mul", IrType.U32, [a, b], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [Bin(IrBinaryOp.Multiply, R(a), R(b))]))),
      Function("add", IrType.F64, [a, b], new IrReturn(Bin(IrBinaryOp.Add, R(a), R(b)))),
      Function("minus", IrType.F64, [a, b], new IrReturn(Bin(IrBinaryOp.Subtract, R(a), R(b)))),
      Function("nested", IrType.F64, [a, b], new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(a), R(b)), R(a)))),
      Function("wide", IrType.F64, [u], new IrReturn(new IrConvert(IrType.F64, R(u), IrConversion.Wrap))),
      Function("square", IrType.F64, [x], new IrReturn(Bin(IrBinaryOp.Multiply, new IrConvert(IrType.F64, R(x), IrConversion.Wrap), new IrConvert(IrType.F64, R(x), IrConversion.Wrap)))),
      Function("bounded", IrType.F64, [x], new IrReturn(Bin(IrBinaryOp.Multiply,
        new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [new IrConvert(IrType.F64, R(x), IrConversion.Wrap)]),
        new IrConditional(Bin(IrBinaryOp.Greater, new IrConvert(IrType.I32, R(x), IrConversion.Wrap), I(3)),
          new IrIntrinsic(IrIntrinsicOp.Max, IrType.F64, [new IrConvert(IrType.F64, R(x), IrConversion.Wrap), F64(-2.5)]),
          F64(1.5)))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    var add = source[source.IndexOf("sub add", StringComparison.Ordinal)..];
    Assert.That(add[..add.IndexOf("\n}", StringComparison.Ordinal)], Does.Contain("unpack('d', pack('d', ($a_ + $b_)))").And.Not.Contain("$_f"), "plain operands, the sum again");
    var nested = source[source.IndexOf("sub nested", StringComparison.Ordinal)..];
    Assert.That(nested[..nested.IndexOf("\n}", StringComparison.Ordinal)], Does.Contain("my $_f = "), "an operand that is computed, held once");
    var square = source[source.IndexOf("sub square", StringComparison.Ordinal)..];
    Assert.That(square[..square.IndexOf("\n}", StringComparison.Ordinal)], Does.Not.Contain("pack"), "a product of bytes is exact");
    var bounded = source[source.IndexOf("sub bounded", StringComparison.Ordinal)..];
    Assert.That(bounded[..bounded.IndexOf("\n}", StringComparison.Ordinal)], Does.Not.Contain("$_f"), "roundings, choices and maxima of bytes are bounded");
    RunPerl(source, "Floats", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
      is(Floats::mul(1099087573, 4160548829), 4206073856, 'a product beyond 2^53');
      is(Floats::mul(3, 5), 15, 'a small product');
      is(Floats::add(9007199254740992, 1), 9007199254740992, '2^53 + 1');
      is(Floats::minus(-9007199254740992, 1), -9007199254740992, '-2^53 - 1');
      is(Floats::add(0.5, 0.25), 0.75, 'fractions');
      is(Floats::nested(1, 9007199254740992), 9007199254740992, 'a computed operand beyond 2^53');
      is(Floats::nested(2, 3), 8, 'a computed operand');
      is(Floats::wide(1152921504606846977), 1152921504606846976, '2^60 + 1 converted');
      is(Floats::wide(5), 5, 'a small integer converted');
      is(Floats::square(255), 65025, 'bytes');
      is(Floats::bounded(200), 40000, 'a bounded product');
      is(Floats::bounded(2), 3, 'the other choice');
      """);
  }

  /// <summary>
  /// An integer that holds statements - a closure where it stands once legalized - is bounded by its
  /// type alone: the analysis knows none of the variables those statements declare (lzf's
  /// <c>input[ip++] + 7</c>).
  /// </summary>
  [Test]
  public void FloatArithmetic_OfAStatementInsideAnExpression_AsksTheAnalysisNothing() {
    var x = L("x", IrType.U8);
    var t = L("t", IrType.U8);
    var n = L("n", IrType.I32);
    var stepped = new IrBlockValue(Block(new IrDeclare(t, R(x)), new IrAssign(n, Bin(IrBinaryOp.Add, R(n), I(1)))), R(t));
    var module = new IrModule("Lowered", [
      new IrFunction("lowered", true, IrType.F64, [x], [n, t], Block(
        new IrDeclare(n, I(0)),
        new IrReturn(new IrConditional(Bin(IrBinaryOp.Greater, new IrConvert(IrType.I32, R(x), IrConversion.Wrap), I(0)),
          Bin(IrBinaryOp.Add, new IrConvert(IrType.F64, R(x), IrConversion.Wrap), new IrConvert(IrType.F64, stepped, IrConversion.Wrap)), new IrConvert(IrType.F64, R(x), IrConversion.Wrap)))))
    ]);
    var source = Legalized(module);
    Assert.That(source, Does.Contain("sub {"));
    RunPerl(source, "Lowered", """
      die "got " . Lowered::lowered(200) . "\n" unless Lowered::lowered(200) == 400;
      """);
  }

  /// <summary>
  /// The arbitrary-precision integer is a <c>Math::BigInt</c>: the operators work on the two's
  /// complement, the division and the remainder truncate towards zero, a shift to the right floors, a
  /// conversion to a fixed width wraps or traps and one from a float truncates and traps on a NaN.
  /// </summary>
  [Test]
  public void BigInts_AreMathBigInt_WithTheSemanticsOfTheIr() {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var d = L("d", IrType.F64);
    var n = L("n", IrType.I32);
    BigInteger big = BigInteger.Pow(2, 70) + 5;
    var module = new IrModule("Bigs", [
      Function("mul", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Multiply, R(a), R(b)))),
      Function("plus", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Add, R(a), R(b)))),
      Function("exclusive", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Xor, R(a), R(b)))),
      Function("small", IrType.BigInt, [], new IrReturn(Bin(IrBinaryOp.Add, new IrBigConst(-7), new IrBigConst(long.MaxValue)))),
      Function("sum", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.Add, R(a), R(b)), new IrBigConst(big)))),
      Function("div", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Divide, R(a), R(b)))),
      Function("rem", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), R(b)))),
      Function("bits", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Xor, Bin(IrBinaryOp.And, R(a), R(b)), Bin(IrBinaryOp.Or, R(a), R(b))))),
      Function("shl", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(a), R(n)))),
      Function("shr", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftRight, R(a), R(n)))),
      Function("neg", IrType.BigInt, [a], new IrReturn(new IrUnary(IrUnaryOp.Negate, R(a)))),
      Function("complement", IrType.BigInt, [a], new IrReturn(new IrUnary(IrUnaryOp.BitNot, R(a)))),
      Function("toU64", IrType.U64, [a], new IrReturn(new IrConvert(IrType.U64, R(a), IrConversion.Wrap))),
      Function("toI8", IrType.I8, [a], new IrReturn(new IrConvert(IrType.I8, R(a), IrConversion.Wrap))),
      Function("toI8Trap", IrType.I8, [a], new IrReturn(new IrConvert(IrType.I8, R(a), IrConversion.Trap))),
      Function("toF64", IrType.F64, [a], new IrReturn(new IrConvert(IrType.F64, R(a), IrConversion.Wrap))),
      Function("fromF64", IrType.BigInt, [d], new IrReturn(new IrConvert(IrType.BigInt, R(d), IrConversion.Trap))),
      Function("negative", IrType.Bool, [a], new IrReturn(Bin(IrBinaryOp.Less, R(a), new IrBigConst(0)))),
      Function("same", IrType.Bool, [a, b], new IrReturn(Bin(IrBinaryOp.Equal, R(a), R(b))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("use Math::BigInt ();"));
    Assert.That(source, Does.Contain("my $_ply_big_0 = Math::BigInt->new('1180591620717411303429');\n"), "a constant is made once");
    Assert.That(source, Does.Not.Contain("$_ply_big_1"), "and once only");
    RunPerl(source, "Bigs", """
      sub B { Math::BigInt->new($_[0]) }
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      sub dies { my ($code, $want, $what) = @_; eval { $code->(); 1 } and die "$what: no error\n"; die "$what: $@" unless $@ =~ /$want/; }
      is(Bigs::mul(B('18446744073709551615'), B(3)), '55340232221128654845', 'multiply beyond 64 bits');
      is(Bigs::sum(B(1), B(2)), '-1180591620717411303426', 'constant beyond 64 bits');
      is(Bigs::div(B(-7), B(2)), '-3', 'division truncates');
      is(Bigs::rem(B(-7), B(2)), '-1', 'remainder takes the sign of the dividend');
      is(Bigs::rem(B(7), B(-2)), '1', 'remainder of a negative divisor');
      dies(sub { Bigs::div(B(1), B(0)) }, 'DivideByZero', 'division by zero');
      is(Bigs::bits(B(-6), B(3)), '-7', 'two complement bitwise');
      is(Bigs::shl(B(1), 70), '1180591620717411303424', 'shift left');
      is(Bigs::shr(B(-5), 1), '-3', 'shift right floors');
      is(Bigs::shl(B(8), -2), '2', 'negative count shifts the other way');
      is(Bigs::neg(B(5)), '-5', 'negation');
      is(Bigs::complement(B(0)), '-1', 'complement');
      is(Bigs::to_u64(B(-1)), '18446744073709551615', 'u64 wraps');
      is(Bigs::to_i8(B(200)), '-56', 'i8 wraps');
      is(Bigs::to_i8_trap(B(-128)), '-128', 'i8 in range');
      dies(sub { Bigs::to_i8_trap(B(128)) }, 'Overflow', 'i8 out of range');
      is(Bigs::to_f64(B('9007199254740993')), '9.00719925474099e+15', 'to a float');
      is(Bigs::from_f64(-2.5), '-2', 'from a float truncates');
      dies(sub { Bigs::from_f64(9**9**9) }, '.', 'from infinity');
      sub plain { my ($got, $want, $what) = @_; is($got, $want, $what); die "$what: a Math::BigInt\n" if ref $got; }
      sub big { my ($got, $want, $what) = @_; is($got, $want, $what); die "$what: no Math::BigInt\n" unless ref $got; }
      plain(Bigs::mul(3, 4), '12', 'a small product stays native');
      big(Bigs::mul(4611686018427387904, 4), '18446744073709551616', 'a product beyond 64 bits');
      big(Bigs::mul(-3037000500, 3037000500), '-9223372037000250000', 'a negative product beyond 64 bits');
      plain(Bigs::plus(9223372036854775806, 1), '9223372036854775807', 'the largest sum that fits');
      plain(Bigs::plus(9223372036854775807, 1), '9223372036854775808', 'a sum beyond 2^63 is an unsigned integer');
      big(Bigs::plus(18446744073709551615, 1), '18446744073709551616', 'a sum beyond 2^64');
      big(Bigs::plus(-9223372036854775807, -2), '-9223372036854775809', 'a sum below');
      plain(Bigs::plus(B('18446744073709551616'), B('-18446744073709551615')), '1', 'a Math::BigInt that fits again');
      plain(Bigs::plus(B('5'), 6), '11', 'a small Math::BigInt and a plain value');
      plain(Bigs::sum(B('1180591620717411303429'), 0), '0', 'a constant beyond 64 bits cancelled');
      plain(Bigs::small(), '9223372036854775800', 'constants that fit are plain');
      plain(Bigs::bits(-6, 3), '-7', 'native bitwise');
      plain(Bigs::shl(1, 62), '4611686018427387904', 'a shift that fits');
      plain(Bigs::shl(1, 63), '9223372036854775808', 'a shift to 2^63');
      big(Bigs::shl(1, 64), '18446744073709551616', 'a shift beyond');
      big(Bigs::shl(-1, 70), '-1180591620717411303424', 'a long shift');
      plain(Bigs::shr(-5, 1), '-3', 'a native shift right floors');
      plain(Bigs::negative(18446744073709551615), '0', 'an unsigned integer beyond 2^63 is not negative');
      plain(Bigs::negative(-1), '1', 'a negative number');
      plain(Bigs::same(18446744073709551615, -1), '0', 'an unsigned integer is not its two complement');
      plain(Bigs::same(9223372036854775808, 9223372036854775808), '1', 'equal unsigned integers');
      plain(Bigs::shr(-5, 80), '-1', 'a long shift right of a negative number');
      plain(Bigs::shr(5, 80), '0', 'a long shift right');
      plain(Bigs::div(-7, 2), '-3', 'a native division truncates');
      plain(Bigs::rem(-7, 2), '-1', 'a native remainder');
      plain(Bigs::div(-9223372036854775807 - 1, -1), '9223372036854775808', 'the one quotient beyond 2^63');
      plain(Bigs::div(18446744073709551615, 5), '3689348814741910323', 'an unsigned quotient');
      dies(sub { Bigs::rem(5, 0) }, 'DivideByZero', 'a native division by zero');
      plain(Bigs::neg(5), '-5', 'a native negation');
      plain(Bigs::neg(-9223372036854775807 - 1), '9223372036854775808', 'the negation of the smallest');
      big(Bigs::neg(18446744073709551615), '-18446744073709551615', 'the negation of an unsigned integer');
      big(Bigs::complement(9223372036854775808), '-9223372036854775809', 'the complement of 2^63');
      big(Bigs::exclusive(-1, 9223372036854775808), '-9223372036854775809', 'xor of a negative and 2^63');
      plain(Bigs::exclusive(-1, 5), '-6', 'xor of a negative and a positive');
      plain(Bigs::exclusive(-1, -6), '5', 'xor of two negatives');
      plain(Bigs::exclusive(18446744073709551615, 1), '18446744073709551614', 'xor of unsigned integers');
      big(Bigs::bits(-1, 18446744073709551615), '-18446744073709551616', 'and, or and xor of -1 and 2^64 - 1');
      is(Bigs::to_u64(18446744073709551615), '18446744073709551615', 'u64 of 2^64 - 1');
      is(Bigs::to_i8(18446744073709551615), '-1', 'i8 of 2^64 - 1');
      plain(Bigs::complement(5), '-6', 'a native complement');
      is(Bigs::to_u64(-1), '18446744073709551615', 'u64 of a native -1');
      is(Bigs::to_i8(200), '-56', 'i8 of a native 200');
      dies(sub { Bigs::to_i8_trap(128) }, 'Overflow', 'a native value out of i8');
      is(Bigs::to_i8_trap(-128), '-128', 'a native value in i8');
      is(Bigs::to_f64(9007199254740993), '9.00719925474099e+15', 'a native value to a float');
      plain(Bigs::from_f64(-2.5), '-2', 'a float in 64 bits');
      plain(Bigs::from_f64(1e19), '10000000000000000000', 'a float below 2^64');
      big(Bigs::from_f64(1e20), '100000000000000000000', 'a float beyond');
      """);
  }

  /// <summary>
  /// <c>x - 2^64</c>, the second half of <c>BigInt.asIntN(64, x)</c> as <c>OpCodes.ToLong</c> writes it (#4027): of a
  /// plain integer at or above 2^63 the difference fits 64 bits, so no <c>Math::BigInt</c> is made; of anything else
  /// it is the exact difference as before. A constant that fits 64 bits is plain and subtracts natively anyway.
  /// </summary>
  [Test]
  public void MinusTwoToTheSixtyFour_OfAPlainIntegerAtOrAboveTwoToTheSixtyThree_MakesNoMathBigInt() {
    var a = L("a", IrType.BigInt);
    var module = new IrModule("Longs", [
      Function("long", IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.Subtract, R(a), new IrBigConst(BigInteger.Pow(2, 64))))),
      Function("half", IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.Subtract, R(a), new IrBigConst(BigInteger.Pow(2, 63))))),
      Function("beyond", IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.Subtract, R(a), new IrBigConst(BigInteger.Pow(2, 64) + 1))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("return _ply_bi_sub_2_64($a_, $_ply_big_0);"), "x - 2^64");
    Assert.That(source, Does.Contain("return _ply_bi_sub($a_, 9223372036854775808);"), "a constant that fits is plain");
    Assert.That(source, Does.Contain("return _ply_bi_sub($a_, $_ply_big_1);"), "any other constant beyond 64 bits");
    RunPerl(source, "Longs", """
      my $made = 0;
      { no warnings 'redefine'; my $new = \&Math::BigInt::new; *Math::BigInt::new = sub { $made++; goto &$new }; }
      sub B { my $value = Math::BigInt->new($_[0]); $made = 0; $value }
      sub check { my ($got, $want, $what, $big, $makes) = @_;
        die "$what: got $got, want $want\n" unless "$got" eq "$want";
        die "$what: " . (ref $got ? 'a' : 'no') . " Math::BigInt\n" if !!ref($got) != !!$big;
        die "$what: $made Math::BigInt made\n" if $made && !$makes;
        $made = 0; }
      check(Longs::long(18446744073709551615), '-1', '2^64 - 1', 0, 0);
      check(Longs::long(9223372036854775808), '-9223372036854775808', '2^63', 0, 0);
      check(Longs::long(9223372036854775809), '-9223372036854775807', 'just above 2^63', 0, 0);
      check(Longs::long(9223372036854775807), '-9223372036854775809', 'just below 2^63', 1, 1);
      check(Longs::long(0), '-18446744073709551616', 'zero', 1, 1);
      check(Longs::long(-5), '-18446744073709551621', 'a negative integer', 1, 1);
      check(Longs::long(B('36893488147419103232')), '18446744073709551616', 'a Math::BigInt beyond', 1, 1);
      check(Longs::long(B('18446744073709551617')), '1', 'a Math::BigInt that fits after', 0, 1);
      check(Longs::half(18446744073709551615), '9223372036854775807', '2^63 subtracted', 0, 0);
      check(Longs::half(0), '-9223372036854775808', '2^63 from zero: -2^63 stays a Math::BigInt, as the native bounds and _ply_bi_norm keep it out', 1, 1);
      check(Longs::beyond(18446744073709551615), '-2', '2^64 + 1 subtracted', 0, 1);
      """);
  }

  /// <summary>
  /// A shift to the right of a negative <c>Math::BigInt</c> floors (#4028) as <c>-((-x - 1) &gt;&gt; n) - 1</c>, a shift of
  /// a value that is not negative: <c>brsft</c> of a negative value goes through <c>to_bin</c>, a binary string of the
  /// whole number, which is quadratic in its length.
  /// </summary>
  [Test]
  public void ShiftRightOfANegativeMathBigInt_Floors_WithoutItsBinaryString() {
    var a = L("a", IrType.BigInt);
    var n = L("n", IrType.I32);
    var module = new IrModule("Shifts", [
      Function("shr", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftRight, R(a), R(n))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "Shifts", """
      my $strings = 0;
      { no warnings 'redefine'; my $to_bin = \&Math::BigInt::to_bin; *Math::BigInt::to_bin = sub { $strings++; goto &$to_bin }; }
      sub B { Math::BigInt->new($_[0]) }
      sub check { my ($got, $want, $what, $big) = @_;
        die "$what: got $got, want $want\n" unless "$got" eq "$want";
        die "$what: " . (ref $got ? 'a' : 'no') . " Math::BigInt\n" if !!ref($got) != !!$big;
        die "$what: $strings binary strings\n" if $strings; }
      check(Shifts::shr(B('-1180591620717411303429'), 3), '-147573952589676412929', '-(2^70 + 5) >> 3 floors', 1);
      check(Shifts::shr(B('-1'), 5), '-1', '-1 >> 5', 0);
      check(Shifts::shr(B('-18446744073709551616'), 64), '-1', '-2^64 >> 64', 0);
      check(Shifts::shr(B('-18446744073709551617'), 64), '-2', '-(2^64 + 1) >> 64', 0);
      check(Shifts::shr(B('-1180591620717411303424'), 200), '-1', 'more bits than the value has', 0);
      check(Shifts::shr(B('-1180591620717411303424'), 0), '-1180591620717411303424', 'by nothing', 1);
      check(Shifts::shr(B('-1180591620717411303424'), -2), '-4722366482869645213696', 'a negative count shifts left', 1);
      check(Shifts::shr(B('1180591620717411303429'), 3), '147573952589676412928', 'a value that is not negative', 1);
      check(Shifts::shr(-5, 1), '-3', 'a plain negative integer', 0);
      """);
  }

  /// <summary>
  /// A shift of a <c>Math::BigInt</c> shifts its magnitude with the library behind it, <c>_lsft</c> or <c>_rsft</c>, and
  /// makes the result once (#4046): through the methods each step pays <c>objectify</c>, the NaN and infinity tests and
  /// <c>round</c>, many times the cost of the shift itself.
  /// </summary>
  [Test]
  public void ShiftOfAMathBigInt_ShiftsItsMagnitude_WithoutTheMethods() {
    var a = L("a", IrType.BigInt);
    var n = L("n", IrType.I32);
    var module = new IrModule("Shifts", [
      Function("shr", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftRight, R(a), R(n)))),
      Function("shl", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(a), R(n))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "Shifts", """
      my $methods = 0;
      { no warnings 'redefine';
        for my $name (qw(brsft blsft bneg bdec binc)) {
          my $method = \&{"Math::BigInt::$name"};
          no strict 'refs';
          *{"Math::BigInt::$name"} = sub { $methods++; goto &$method };
        } }
      sub B { Math::BigInt->new($_[0]) }
      sub check { my ($got, $want, $what, $big) = @_;
        die "$what: got $got, want $want\n" unless "$got" eq "$want";
        die "$what: " . (ref $got ? 'a' : 'no') . " Math::BigInt\n" if !!ref($got) != !!$big;
        die "$what: $methods method calls\n" if $methods; }
      check(Shifts::shr(B('1329227995784915872903807060280356921'), 32), '309485009821345068724781056', '2^120 + 12345 >> 32', 1);
      check(Shifts::shl(B('1329227995784915872903807060280356921'), 32), '5708990770823839524233143877798033566902255616', '2^120 + 12345 << 32', 1);
      check(Shifts::shr(B('-1329227995784915872903807060280356921'), 32), '-309485009821345068724781057', '-(2^120 + 12345) >> 32 floors', 1);
      check(Shifts::shl(B('-1329227995784915872903807060280356921'), 32), '-5708990770823839524233143877798033566902255616', '-(2^120 + 12345) << 32', 1);
      check(Shifts::shr(B('-1'), 5), '-1', '-1 >> 5', 0);
      check(Shifts::shr(B('-18446744073709551616'), 64), '-1', '-2^64 >> 64', 0);
      check(Shifts::shr(B('-18446744073709551617'), 64), '-2', '-(2^64 + 1) >> 64', 0);
      check(Shifts::shr(B('1180591620717411303424'), 200), '0', 'more bits than the value has', 0);
      check(Shifts::shr(B('-1180591620717411303424'), 200), '-1', 'more bits than a negative value has', 0);
      check(Shifts::shr(B('1180591620717411303424'), 0), '1180591620717411303424', 'by nothing', 1);
      check(Shifts::shl(1, 64), '18446744073709551616', '1 << 64', 1);
      check(Shifts::shl(-1, 70), '-1180591620717411303424', '-1 << 70', 1);
      check(Shifts::shr(-5, 1), '-3', 'a plain negative integer', 0);
      """);
  }

  /// <summary>
  /// Math::BigInt::Calc keeps decimal limbs: its binary shifts work out <c>2 ** n</c> on every call
  /// (#4056). A shift divides or multiplies by a power worked out once per count.
  /// </summary>
  [Test]
  public void ShiftOfAMathBigInt_WorksOutEachPowerOfTwoOnce() {
    var a = L("a", IrType.BigInt);
    var n = L("n", IrType.I32);
    var module = new IrModule("Powers", [
      Function("shr", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftRight, R(a), R(n)))),
      Function("shl", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(a), R(n))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "Powers", """
      my $powers = 0;
      { no warnings 'redefine'; no strict 'refs';
        Math::BigInt->bzero();
        my $lib = Math::BigInt->config('lib');
        my $pow = \&{"${lib}::_pow"};
        *{"${lib}::_pow"} = sub { $powers++; goto &$pow }; }
      sub B { Math::BigInt->new($_[0]) }
      sub check { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      for (1 .. 2) {
        check(Powers::shr(B('1329227995784915872903807060280356921'), 32), '309485009821345068724781056', '2^120 + 12345 >> 32');
        check(Powers::shl(B('1329227995784915872903807060280356921'), 32), '5708990770823839524233143877798033566902255616', '2^120 + 12345 << 32');
        check(Powers::shr(B('-1329227995784915872903807060280356921'), 32), '-309485009821345068724781057', '-(2^120 + 12345) >> 32 floors');
        check(Powers::shl(B('-1329227995784915872903807060280356921'), 32), '-5708990770823839524233143877798033566902255616', '-(2^120 + 12345) << 32');
      }
      check(Powers::shr(B('-18446744073709551617'), 64), '-2', '-(2^64 + 1) >> 64');
      check(Powers::shr(B('18446744073709551617'), 1), '9223372036854775808', '2^64 + 1 >> 1');
      check(Powers::shl(B('-18446744073709551617'), 1), '-36893488147419103234', '-(2^64 + 1) << 1');
      check(Powers::shr(B('1180591620717411303424'), 200), '0', 'more bits than the value has');
      check(Powers::shr(B('-1180591620717411303424'), 200), '-1', 'more bits than a negative value has');
      die "$powers powers of two for 4 counts\n" if $powers > 4;
      """);
  }

  /// <summary>
  /// A shift whose result the size of the value decides works out no power of two (#4056): zero stays zero, and a shift
  /// to the right by more bits than the value has gives 0 or -1, as node does, whatever the count.
  /// </summary>
  [TestCase("shl(0, 1000000000)", "0")]
  [TestCase("shr(B('1180591620717411303424'), 2147483647)", "0")]
  [TestCase("shr(B('-1180591620717411303424'), 2147483647)", "-1")]
  [TestCase("shr(B('1180591620717411303424'), 70)", "1")]
  [TestCase("shr(B('1180591620717411303424'), 71)", "0")]
  [TestCase("shr(B('-1180591620717411303424'), 70)", "-1")]
  [TestCase("shr(B('-1180591620717411303425'), 70)", "-2")]
  [TestCase("shr(B('9999999999999999999999'), 73)", "1")]
  [TestCase("shr(B('9999999999999999999999'), 87)", "0")]
  [TestCase("shr(B('9999999999999999999999'), 88)", "0")]
  [TestCase("shr(B('-9999999999999999999999'), 88)", "-1")]
  public void ShiftOfAMathBigInt_ByAnyCount_IsDecidedByTheSizeOfTheValue(string call, string expected)
    => RunPerl(Emit(ShiftModule()), "Shifts", $$"""
      alarm 20;
      sub B { Math::BigInt->new($_[0]) }
      my $got = Shifts::{{call}};
      die "got $got\n" unless "$got" eq '{{expected}}';
      """);

  /// <summary>
  /// The powers of two are kept for counts up to 4096 (#4056): a loop over ever larger counts would hold every power it
  /// ever made.
  /// </summary>
  [Test]
  public void ShiftOfAMathBigInt_KeepsThePowersOfSmallCountsAlone()
    => RunPerl(Emit(ShiftModule()), "Shifts", """
      my $value = Math::BigInt->new('1180591620717411303424');
      for my $count (4095, 4096, 4097, 5000) {
        my $there = Shifts::shl($value, $count);
        die "$count: not a round trip\n" unless Shifts::shr($there, $count) == $value;
      }
      my $kept = join ',', sort { $a <=> $b } keys %Shifts::_ply_bi_pow2;
      die "kept $kept\n" unless $kept eq '4095,4096';
      """);

  private static IrModule ShiftModule() {
    var a = L("a", IrType.BigInt);
    var n = L("n", IrType.I32);
    return new IrModule("Shifts", [
      Function("shr", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftRight, R(a), R(n)))),
      Function("shl", IrType.BigInt, [a, n], new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(a), R(n))))
    ]);
  }

  /// <summary>
  /// A product beyond 64 bits multiplies the magnitudes in the library of Math::BigInt, without
  /// <c>new</c>, <c>bmul</c> and <c>round</c> (#4057); a result inside the plain bounds stays plain.
  /// </summary>
  [Test]
  public void ProductBeyondSixtyFourBits_MultipliesTheMagnitudes_WithoutTheMethods() {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var module = new IrModule("Products", [
      Function("mul", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Multiply, R(a), R(b))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "Products", """
      my $methods = 0;
      { no warnings 'redefine'; no strict 'refs';
        for my $name (qw(bmul new copy)) {
          my $method = \&{"Math::BigInt::$name"};
          *{"Math::BigInt::$name"} = sub { $methods++; goto &$method };
        } }
      sub check { my ($got, $want, $what, $big) = @_;
        die "$what: got $got, want $want\n" unless "$got" eq "$want";
        die "$what: " . (ref $got ? 'a' : 'no') . " Math::BigInt\n" if !!ref($got) != !!$big;
        die "$what: $methods method calls\n" if $methods; }
      # The first product of the run, before Math::BigInt has made a value and loaded its library.
      my $first = Products::mul(4611686018427387904, -5764607523034234880);
      $methods = 0;
      check($first, '-26584559915698317458076141205606891520', '2^62 * -(5 * 2^60) first', 1);
      check(Products::mul(4611686018427387904, -5764607523034234880), '-26584559915698317458076141205606891520', '2^62 * -(5 * 2^60)', 1);
      my %big = map { $_ => Math::BigInt->new($_) } ('-1180591620717411303424', '1329227995784915872903807060280356921');
      $methods = 0;
      check(Products::mul(3, $big{'1329227995784915872903807060280356921'}), '3987683987354747618711421180841070763', 'plain times a Math::BigInt', 1);
      check(Products::mul(4294967296, 4294967296), '18446744073709551616', '2^32 * 2^32', 1);
      check(Products::mul(-4294967296, 2147483648), '-9223372036854775808', '-2^63 stays a Math::BigInt', 1);
      check(Products::mul(4294967296, 4294967295), '18446744069414584320', 'below 2^64 stays plain', 0);
      check(Products::mul($big{'-1180591620717411303424'}, $big{'-1180591620717411303424'}), '1393796574908163946345982392040522594123776', 'Math::BigInt times Math::BigInt', 1);
      check(Products::mul(0, $big{'-1180591620717411303424'}), '0', 'zero times a negative Math::BigInt', 0);
      check(Products::mul($big{'1329227995784915872903807060280356921'}, -1), '-1329227995784915872903807060280356921', 'Math::BigInt times -1', 1);
      check(Products::mul(6, 7), '42', 'plain', 0);
      """);
  }

  /// <summary>
  /// A sum or difference beyond 64 bits adds or subtracts the magnitudes in the library of
  /// Math::BigInt, without <c>new</c>, <c>badd</c>, <c>bsub</c> and <c>round</c> (#4063); a result inside
  /// the plain bounds stays plain.
  /// </summary>
  [Test]
  public void SumAndDifferenceBeyondSixtyFourBits_UseTheMagnitudes_WithoutTheMethods() {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var module = new IrModule("Sums", [
      Function("plus", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Add, R(a), R(b)))),
      Function("minus", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Subtract, R(a), R(b))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Emit(module), "Sums", """
      my $methods = 0;
      { no warnings 'redefine'; no strict 'refs';
        for my $name (qw(badd bsub new copy)) {
          my $method = \&{"Math::BigInt::$name"};
          *{"Math::BigInt::$name"} = sub { $methods++; goto &$method };
        } }
      sub check { my ($got, $want, $what, $big) = @_;
        die "$what: got $got, want $want\n" unless "$got" eq "$want";
        die "$what: " . (ref $got ? 'a' : 'no') . " Math::BigInt\n" if !!ref($got) != !!$big;
        die "$what: $methods method calls\n" if $methods; }
      # The first sum of the run, before Math::BigInt has made a value and loaded its library.
      my $first = Sums::plus(18446744073709551615, 1);
      $methods = 0;
      check($first, '18446744073709551616', '2^64 - 1 + 1 first', 1);
      my %big = map { $_ => Math::BigInt->new($_) }
        ('-26584559915698317458076141205606891520', '3987683987354747618711421180841070763', '18446744073709551616');
      $methods = 0;
      my ($x, $y) = ($big{'-26584559915698317458076141205606891520'}, $big{'3987683987354747618711421180841070763'});
      check(Sums::plus($x, $y), '-22596875928343569839364720024765820757', 'opposite signs, the first larger', 1);
      check(Sums::plus($y, $x), '-22596875928343569839364720024765820757', 'opposite signs, the second larger', 1);
      check(Sums::minus($x, $y), '-30572243903053065076787562386447962283', 'a difference of opposite signs', 1);
      check(Sums::minus($y, $x), '30572243903053065076787562386447962283', 'the other way', 1);
      check(Sums::plus($x, $x), '-53169119831396634916152282411213783040', 'equal signs', 1);
      check(Sums::plus($x, 12345), '-26584559915698317458076141205606879175', 'a Math::BigInt and a plain integer', 1);
      check(Sums::minus(-12345, $y), '-3987683987354747618711421180841083108', 'a plain integer and a Math::BigInt', 1);
      check(Sums::minus($big{'18446744073709551616'}, 1), '18446744073709551615', 'back to plain', 0);
      check(Sums::minus(-9223372036854775807, 1), '-9223372036854775808', '-2^63 stays a Math::BigInt', 1);
      check(Sums::minus($x, $x), '0', 'x - x', 0);
      check(Sums::plus($y, Sums::minus(0, $y)), '0', 'x + -x', 0);
      check(Sums::plus(6, 7), '13', 'plain', 0);
      """);
  }

  /// <summary>A sum or a difference brings only the helpers it calls: <c>_ply_bi_norm</c> is not among them any more (#4063).</summary>
  [TestCase(IrBinaryOp.Add, "_ply_bi_add")]
  [TestCase(IrBinaryOp.Subtract, "_ply_bi_sub")]
  public void SumAndDifference_BringOnlyTheHelpersTheyCall(IrBinaryOp op, string helper) {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var text = Emit(new IrModule("Sums", [Function("f", IrType.BigInt, [a, b], new IrReturn(Bin(op, R(a), R(b))))]));
    Assert.Multiple(() => {
      foreach (var name in new[] { helper, "_ply_bi_sum", "_ply_bi_parts", "_ply_bi_of_mag" })
        Assert.That(text, Does.Contain($"sub {name} {{"));
      Assert.That(text, Does.Not.Contain("sub _ply_bi_norm {"));
    });
  }

  /// <summary>
  /// The remainder of two finite doubles with a divisor other than zero goes to fmod after one test in
  /// plain arithmetic, without the four POSIX tests (#4058); the other operands give what node gives.
  /// </summary>
  [Test]
  public void RemainderOfFiniteDoubles_GoesToFmod_WithoutThePosixTests() {
    var a = L("a", IrType.F64);
    var b = L("b", IrType.F64);
    var module = new IrModule("Rems", [
      Function("modBy", IrType.F64, [a, b], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), R(b))))
    ]);
    RunPerl(Emit(module), "Rems", """
      my $tests = 0;
      { no warnings 'redefine'; no strict 'refs';
        for my $name (qw(isnan isinf)) {
          my $test = \&{"POSIX::$name"};
          *{"POSIX::$name"} = sub { $tests++; goto &$test };
        } }
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      sub bits { unpack('H*', pack('d>', $_[0])) }
      is(Rems::mod_by(7, 3), 1, '7 % 3');
      is(Rems::mod_by(-7, 3), -1, '-7 % 3');
      is(Rems::mod_by(5.5, 2), 1.5, '5.5 % 2');
      die "-0 % 1\n" unless bits(Rems::mod_by(-1e-300 * 1e-300, 1)) eq '8000000000000000';
      die "$tests POSIX tests for finite operands\n" if $tests;
      my $inf = 9**9**9;
      for ([5, 0, 'x % 0'], [$inf, 2, 'Infinity % 2'], [-$inf, 2, '-Infinity % 2'], [$inf - $inf, 1, 'NaN % 1'], [1, $inf - $inf, '1 % NaN']) {
        my $r = Rems::mod_by($_->[0], $_->[1]);
        die "$_->[2]: got $r, want NaN\n" unless $r != $r;
      }
      is(Rems::mod_by(2, $inf), 2, '2 % Infinity');
      is(Rems::mod_by(-2, -$inf), -2, '-2 % -Infinity');
      """);
  }

  /// <summary>
  /// The remainder of doubles by a finite constant other than zero is C's fmod, written directly; by
  /// zero or by a variable the helper decides. The results are node's of the same operations.
  /// </summary>
  [Test]
  public void FloatRemainderByAConstant_IsFmod_AsNodeComputesIt() {
    var a = L("a", IrType.F64);
    var b = L("b", IrType.F64);
    var module = new IrModule("Rems", [
      Function("mod17", IrType.F64, [a], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), F64(17)))),
      Function("modHalf", IrType.F64, [a], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), F64(2.5)))),
      Function("modZero", IrType.F64, [a], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), F64(0)))),
      Function("modBy", IrType.F64, [a, b], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), R(b))))
    ]);
    var source = Emit(module);
    Assert.That(source, Does.Contain("POSIX::fmod($a_, 17.0)").And.Contain("_ply_frem_f64($a_, 0.0)").And.Contain("_ply_frem_f64($a_, $b_)"));
    RunPerl(source, "Rems", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      is(Rems::mod17(-5.5), -5.5, 'a dividend below the divisor');
      is(Rems::mod17(40), 6, 'a whole remainder');
      is(Rems::mod17(-40), -6, 'the sign of the dividend');
      is(Rems::mod17(1e300), 6, 'a large dividend');
      is(Rems::mod_half(17.5), 0, 'a fractional divisor');
      die "infinity\n" unless Rems::mod17(9**9**9) != Rems::mod17(9**9**9);
      die "negative zero\n" unless unpack('H*', pack('d>', Rems::mod17(-1e-300 * 1e-300))) eq '8000000000000000';
      die "by zero\n" unless Rems::mod_zero(5) != Rems::mod_zero(5);
      is(Rems::mod_by(40, 17), 6, 'a variable divisor');
      """);
  }

  /// <summary>
  /// An element of an array or a list read at an index that are a variable, a field of the receiver
  /// or a constant is checked and read in one expression, without the lexicals of a <c>do</c> block;
  /// any other operand is held once as before. Both trap alike outside the bounds.
  /// </summary>
  [Test]
  public void ElementsOfPlainOperands_AreReadInOneExpression() {
    var arr = L("arr", IrType.Array(IrType.I32));
    var list = L("list", IrType.List(IrType.I32));
    var i = L("i", IrType.I32);
    var next = Bin(IrBinaryOp.Add, R(i), I(1));
    var module = new IrModule("Elements", [
      Function("at", IrType.I32, [arr, i], new IrReturn(new IrArrayLoad(R(arr), R(i)))),
      Function("third", IrType.I32, [arr], new IrReturn(new IrArrayLoad(R(arr), I(2)))),
      Function("atNext", IrType.I32, [arr, i], new IrReturn(new IrArrayLoad(R(arr), next))),
      Function("item", IrType.I32, [list, i], new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), R(i)]))),
      Function("itemNext", IrType.I32, [list, i], new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), next])))
    ]);
    var source = Emit(module);
    string Body(string name) {
      var body = source[source.IndexOf($"sub {name} ", StringComparison.Ordinal)..];
      return body[..body.IndexOf("\n}", StringComparison.Ordinal)];
    }
    Assert.That(Body("at"), Does.Contain("? $arr->[$i] : die").And.Not.Contain("do {"));
    Assert.That(Body("third"), Does.Contain("? $arr->[2] : die").And.Not.Contain("do {"));
    Assert.That(Body("item"), Does.Contain("? $list->[$i] : die").And.Not.Contain("do {"));
    Assert.That(Body("at_next"), Does.Contain("do {"));
    Assert.That(Body("item_next"), Does.Contain("do {"));
    RunPerl(source, "Elements", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      sub dies { my ($code, $want, $what) = @_; eval { $code->(); 1 } and die "$what: no error\n"; die "$what: $@" unless $@ eq $want; }
      is(Elements::at([5, 6, 7], 1), 6, 'an element');
      is(Elements::at([5, 6, 7], 2), 7, 'the last element');
      dies(sub { Elements::at([5, 6, 7], 3) }, "IndexOutOfRange: index 3\n", 'just past the end');
      dies(sub { Elements::at([5, 6, 7], -1) }, "IndexOutOfRange: index -1\n", 'a negative index');
      is(Elements::third([1, 2, 3]), 3, 'a constant index');
      dies(sub { Elements::third([1, 2]) }, "IndexOutOfRange: index 2\n", 'a constant index past the end');
      is(Elements::at_next([1, 2], 0), 2, 'a computed index');
      is(Elements::item([4, 5], 1), 5, 'an item');
      dies(sub { Elements::item([4], -1) }, "ArgumentOutOfRange: index -1\n", 'an item before the start');
      dies(sub { Elements::item_next([4], 0) }, "ArgumentOutOfRange: index 1\n", 'a computed index past the end');
      """);
  }

  /// <summary>
  /// A function that only wraps an operator of the arbitrary-precision integer is replaced by the
  /// operator at its calls (mixmax's <c>OpCodes.AndN(OpCodes.MulN(a, b), mask)</c>), and a sum, a
  /// difference or a product masked with <c>2^k - 1</c> is computed natively modulo 2^64 where both
  /// operands are plain. A function that reads a parameter twice, out of order or traps stays a call.
  /// </summary>
  [Test]
  public void BigIntWrappers_AreInlined_AndMaskedArithmeticWrapsNatively() {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var t = L("t", IrType.BigInt);
    var x = L("x", IrType.I32);
    var y = L("y", IrType.I32);
    var d = L("d", IrType.F64);
    IrExpr Call(string name, params IrExpr[] arguments) => new IrCall(name, IrType.BigInt, arguments);
    IrFunction Wrapper(string name, IrExpr body) => Function(name, false, IrType.BigInt, [a, b], new IrReturn(body));
    var mask64 = new IrBigConst(ulong.MaxValue);
    var module = new IrModule("Wraps", [
      Wrapper("andN", Bin(IrBinaryOp.And, R(a), R(b))),
      Wrapper("mulN", Bin(IrBinaryOp.Multiply, R(a), R(b))),
      Wrapper("addN", Bin(IrBinaryOp.Add, R(a), R(b))),
      Wrapper("subN", Bin(IrBinaryOp.Subtract, R(a), R(b))),
      Wrapper("swapped", Bin(IrBinaryOp.Subtract, R(b), R(a))),
      Wrapper("quotient", Bin(IrBinaryOp.Divide, R(a), R(b))),
      Function("twice", false, IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.Multiply, R(a), R(a)))),
      Function("low8", false, IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.And, R(a), new IrBigConst(255)))),
      Function("nothing", false, IrType.Void, [], new IrReturn(null)),
      Function("noted", false, IrType.BigInt, [a], new IrDeclare(t, R(a)), new IrReturn(R(t))),
      Function("small", false, IrType.I32, [x, y], new IrReturn(Bin(IrBinaryOp.And, R(x), R(y)))),
      Function("plus32", false, IrType.U32, [x, y], new IrReturn(new IrConvert(IrType.U32, Bin(IrBinaryOp.Add, R(x), R(y)), IrConversion.Wrap))),
      Function("shift32", false, IrType.I32, [x, y], new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(x), R(y)))),
      Function("sum", false, IrType.I32, [x, y], new IrReturn(Bin(IrBinaryOp.AddChecked, R(x), R(y)))),
      Function("narrow", false, IrType.I8, [x], new IrReturn(new IrConvert(IrType.I8, R(x), IrConversion.Trap))),
      Function("half", false, IrType.F64, [d], new IrReturn(Bin(IrBinaryOp.Add, R(d), F64(0.5)))),
      Function("words", IrType.U32, [x, y], new IrReturn(new IrCall("plus32", IrType.U32, [new IrCall("shift32", IrType.I32, [R(x), I(31)]), R(y)]))),
      Function("kept", IrType.F64, [x, y, d], new IrReturn(Bin(IrBinaryOp.Add,
        new IrConvert(IrType.F64, Bin(IrBinaryOp.Add, new IrCall("sum", IrType.I32, [R(x), R(y)]), new IrConvert(IrType.I32, new IrCall("narrow", IrType.I8, [R(x)]), IrConversion.Wrap)), IrConversion.Wrap),
        new IrCall("half", IrType.F64, [R(d)])))),
      Function("low", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Add, Call("low8", Call("mulN", R(a), R(b))), Call("low8", R(a))))),
      Function("zero", IrType.BigInt, [a, b], new IrReturn(Call("andN", Call("mulN", R(a), R(b)), new IrBigConst(0)))),
      Function("rest", IrType.I32, [x, y], new IrExprStmt(new IrCall("nothing", IrType.Void, [])), new IrReturn(Bin(IrBinaryOp.Add, new IrCall("small", IrType.I32, [R(x), R(y)]), new IrConvert(IrType.I32, Call("noted", new IrBigConst(5)), IrConversion.Wrap)))),
      Function("mul64", IrType.BigInt, [a, b], new IrReturn(Call("andN", Call("mulN", R(a), R(b)), mask64))),
      Function("sub64", IrType.BigInt, [a, b], new IrReturn(Call("andN", mask64, Call("subN", R(a), R(b))))),
      Function("add32", IrType.BigInt, [a, b], new IrReturn(Call("andN", Call("addN", R(a), R(b)), new IrBigConst(uint.MaxValue)))),
      Function("odd", IrType.BigInt, [a, b], new IrReturn(Call("andN", Call("mulN", R(a), R(b)), new IrBigConst(6)))),
      Function("wide", IrType.BigInt, [a, b], new IrReturn(Call("andN", Call("mulN", R(a), R(b)), new IrBigConst(System.Numerics.BigInteger.Pow(2, 65) - 1)))),
      Function("byMask", IrType.BigInt, [a, b], new IrReturn(Call("andN", Call("mulN", R(a), R(a)), R(b)))),
      Function("others", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, Call("swapped", R(a), R(b)), Call("quotient", R(a), R(b))), Call("twice", R(a)))))
    ]);
    var source = Legalized(module);
    var others = source[source.IndexOf("sub others", StringComparison.Ordinal)..];
    others = others[..others.IndexOf("\n}", StringComparison.Ordinal)];
    Assert.That(others, Does.Contain("_swapped(").And.Contain("_quotient(").And.Contain("_twice("), "no wrappers");
    string Body(string name) {
      var body = source[source.IndexOf($"sub {name} ", StringComparison.Ordinal)..];
      return body[..body.IndexOf("\n}", StringComparison.Ordinal)];
    }
    Assert.That(Body("words"), Does.Not.Contain("_plus32(").And.Not.Contain("_shift32("), "integer wrappers");
    Assert.That(Body("rest"), Does.Not.Contain("_small("), "an integer wrapper");
    Assert.That(Body("kept"), Does.Contain("_sum(").And.Contain("_narrow(").And.Contain("_half("), "a trap or a float");
    Assert.That(source, Does.Not.Contain("_and_n($").And.Contain("_ply_bi_wrap_mul(").And.Contain("_ply_bi_wrap_sub(").And.Contain("_ply_bi_wrap_add("));
    var wide = source[source.IndexOf("sub wide", StringComparison.Ordinal)..];
    Assert.That(wide[..wide.IndexOf("\n}", StringComparison.Ordinal)], Does.Not.Contain("_ply_bi_wrap"), "a mask beyond 64 bits");
    RunPerl(source, "Wraps", """
      sub B { Math::BigInt->new($_[0]) }
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      is(Wraps::mul64(13787848793156543929, 10723151780598845931), '4815724677941504467', 'a product of 64-bit words');
      is(Wraps::mul64(18446744073709551615, 18446744073709551615), '1', 'the largest words');
      is(Wraps::mul64(9223372036854775808, 2), '0', '2^63 doubled');
      is(Wraps::mul64(-1, 3), '18446744073709551613', 'a negative operand');
      is(Wraps::mul64(B('1180591620717411303427'), 5), '15', 'an operand beyond 64 bits');
      is(Wraps::sub64(0, 1), '18446744073709551615', 'a difference below zero');
      is(Wraps::add32(4294967295, 1), '0', 'a sum masked to 32 bits');
      is(Wraps::add32(18446744073709551615, 18446744073709551615), '4294967294', 'the largest words masked to 32 bits');
      is(Wraps::odd(3, 5), '6', 'a mask of other bits');
      is(Wraps::wide(18446744073709551615, 2), '36893488147419103230', 'a mask beyond 64 bits');
      is(Wraps::by_mask(3, 4294967295), '9', 'a mask that is a variable');
      is(Wraps::others(7, 2), '47', 'the calls that stay');
      is(Wraps::low(255, 3), '508', 'a wrapper with a constant');
      is(Wraps::zero(255, 3), '0', 'a mask of no bits');
      is(Wraps::rest(6, 3), '7', 'functions of other forms');
      is(Wraps::words(1, 5), '2147483653', 'a shift and a wrapping sum of integers');
      is(Wraps::words(3, -1), '2147483647', 'a sum that wraps');
      is(Wraps::kept(3, 4, 0.25), '10.75', 'calls that stay');
      """);
  }

  /// <summary>A test file declares the BigInt constants its tests use, which the module's lexicals do not reach.</summary>
  [Test]
  public void BigIntConstantsOfATest_AreDeclaredInTheTestFile() {
    var a = L("a", IrType.BigInt);
    var module = new IrModule("Bigs", [
      Function("twice", IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.Multiply, R(a), new IrBigConst(2)))),
      Function("TestTwice", IrType.Void, [], new IrExprStmt(new IrCall("twice", IrType.BigInt, [new IrBigConst(BigInteger.Pow(2, 64))])), new IrReturn(null))
    ]);
    var files = EmitAll(module, options: new PerlEmitOptions { TestFunctions = new HashSet<string> { "TestTwice" } });
    Assert.That(files[0].Content, Does.Not.Contain("$_ply_big_"), "a constant that fits 64 bits is a plain integer");
    Assert.That(files[1].Content, Does.Contain("use Math::BigInt ();\nmy $_ply_big_0 = Math::BigInt->new('18446744073709551616');\n"), files[1].Content);
  }

  /// <summary>
  /// Fields whose names have the same snake case - <c>KeySize</c> and <c>_keySize</c> - and one a
  /// subclass adds keep keys of their own in the hash of the object.
  /// </summary>
  [Test]
  public void FieldsWithTheSameSnakeCase_KeepKeysOfTheirOwn() {
    var box = new IrClassType("Box");
    var size = new IrField("KeySize", IrType.I32, false);
    var hidden = new IrField("_keySize", IrType.I32, false);
    box.Define([size, hidden]);
    var boxCtor = new IrConstructor("Box__ctor");
    box.DefineMembers([boxCtor], [], [], []);
    var crate = new IrClassType("Crate");
    crate.Inherit(box, []);
    var own = new IrField("keySize", IrType.I32, false);
    crate.Define([own]);
    var crateCtor = new IrConstructor("Crate__ctor");
    crate.DefineMembers([crateCtor], [], [], []);
    var boxSelf = L("self", IrType.Object(box));
    var crateSelf = L("self", IrType.Object(crate));
    var c = L("c", IrType.Object(crate));
    var module = new IrModule("Boxes", [
      Function("Box__ctor", false, IrType.Void, [boxSelf],
        new IrFieldStore(R(boxSelf), size, I(1)),
        new IrFieldStore(R(boxSelf), hidden, I(20)),
        new IrReturn(null)),
      Function("Crate__ctor", false, IrType.Void, [crateSelf],
        new IrExprStmt(new IrCall("Box__ctor", IrType.Void, [R(crateSelf)])),
        new IrFieldStore(R(crateSelf), own, I(300)),
        new IrReturn(null)),
      Function("total", IrType.I32, [],
        new IrDeclare(c, new IrNew(IrType.Object(crate), crateCtor, [])),
        new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, new IrFieldLoad(R(c), size), new IrFieldLoad(R(c), hidden)), new IrFieldLoad(R(c), own))))
    ]) { Types = [box, crate] };
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("$self->{key_size} = 1;"), "the receiver of a constructor is never undefined");
    Assert.That(source, Does.Contain("die \"NullReference: null object\\n\" unless defined $_o; $_o->{key_size}"), "a variable may be");
    RunPerl(source, "Boxes", """
      die "total\n" unless Boxes::total() == 321;
      """);
  }

  /// <summary>
  /// The operands of an integer operation are computed before its <c>use integer</c>: a comparison of
  /// unsigned 64-bit integers, a shift of one to the right and a comparison of floats read their values
  /// as they are, not as signed integers.
  /// </summary>
  [Test]
  public void IntegerOperations_ComputeUnsignedAndFloatOperandsOutsideUseInteger() {
    var a = L("a", IrType.U64);
    var b = L("b", IrType.U64);
    var x = L("x", IrType.F64);
    var y = L("y", IrType.F64);
    var n = L("n", IrType.I32);
    var module = new IrModule("Mixed", [
      Function("carry", IrType.U64, [a, b], new IrReturn(Bin(IrBinaryOp.Add, R(a),
        new IrConditional(Bin(IrBinaryOp.Less, R(b), R(a)), C(IrType.U64, 1), C(IrType.U64, 0))))),
      Function("high", IrType.U64, [a, b], new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.ShiftRight, R(a), I(32)), R(b)))),
      Function("count", IrType.I32, [x, y, n], new IrReturn(Bin(IrBinaryOp.Add, R(n),
        new IrConditional(Bin(IrBinaryOp.Less, R(x), R(y)), I(1), I(0)))))
    ]);
    var source = Emit(module);
    Assert.That(source, Does.Contain("my ($_l, $_r) = ("));
    RunPerl(source, "Mixed", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      is(Mixed::carry(18446744073709551614, 1), '18446744073709551615', 'an unsigned comparison beyond 2^63');
      is(Mixed::carry(1, 18446744073709551614), '1', 'and the other way');
      is(Mixed::high(18446744073709551615, 1), '4294967296', 'an unsigned shift to the right beyond 2^63');
      is(Mixed::count(1.2, 1.7, 1), '2', 'a comparison of floats in the same integer');
      is(Mixed::count(1.7, 1.2, 1), '1', 'and the other way');
      """);
  }

  /// <summary>
  /// A BigInt masked with <c>2^k - 1</c> keeps the low bits of its operands only: a 64-bit rotation, a
  /// shift to the left and an or under a mask a variable holds, is computed with perl's 64-bit integers,
  /// and a sum, a bitwise operator and a value beyond 64 bits under a constant mask give the same bits.
  /// A variable assigned again is no mask.
  /// </summary>
  [Test]
  public void BigInts_MaskedWithLowBits_ComputeTheLowBitsNatively() {
    var v = L("v", IrType.BigInt);
    var w = L("w", IrType.BigInt);
    var n = L("n", IrType.I32);
    var mask = L("mask", IrType.U64);
    var other = L("other", IrType.U64);
    var all = new IrConvert(IrType.BigInt, R(mask), IrConversion.Wrap);
    var module = new IrModule("Low", [
      Function("rotate", IrType.BigInt, [v, n],
        new IrDeclare(mask, C(IrType.U64, -1)),
        new IrReturn(Bin(IrBinaryOp.And, Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftLeft, R(v), R(n)),
          Bin(IrBinaryOp.ShiftRight, R(v), Bin(IrBinaryOp.Subtract, I(64), R(n)))), all))),
      Function("mixed", IrType.BigInt, [v, w],
        new IrReturn(Bin(IrBinaryOp.And, new IrBigConst(0xFFFF), Bin(IrBinaryOp.Xor, Bin(IrBinaryOp.Add, R(v), R(w)),
          Bin(IrBinaryOp.And, R(v), Bin(IrBinaryOp.ShiftLeft, R(w), I(70))))))),
      Function("reassigned", IrType.BigInt, [v, n],
        new IrDeclare(other, C(IrType.U64, 255)),
        new IrAssign(other, C(IrType.U64, 15)),
        new IrReturn(Bin(IrBinaryOp.And, Bin(IrBinaryOp.ShiftLeft, R(v), R(n)), new IrConvert(IrType.BigInt, R(other), IrConversion.Wrap))))
    ]);
    var source = Emit(module);
    Assert.That(source, Does.Contain("_ply_big_shift_low($v, $n, 18446744073709551615) | _ply_big_shift_low($v, -("));
    Assert.That(source, Does.Contain("_ply_bi_wrap_add($v, $w, 65535)"));
    Assert.That(source, Does.Contain("_ply_bi_and(_ply_big_shift($v, $n), $other)"), "a variable assigned again is no mask");
    RunPerl(source, "Low", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; die "$what: a Math::BigInt\n" if ref $got; }
      is(Low::rotate(9223372036854775809, 1), '3', 'a rotation of the top bit');
      is(Low::rotate(18446744073709551615, 13), '18446744073709551615', 'all bits');
      is(Low::rotate(81985529216486895, 64 - 8), '17222085231038278605', 'a rotation by 56');
      is(Low::rotate(Math::BigInt->new('18446744073709551617'), 4), '16', 'a Math::BigInt beyond 64 bits');
      is(Low::rotate(-1, 7), '18446744073709551615', 'a negative value is its two complement');
      is(Low::rotate(5, 65), '10', 'a count of 64 or more shifts exactly');
      is(Low::rotate(5, 0), '5', 'a shift to the right by 64');
      is(Low::rotate(18446744073709551615, 1), '18446744073709551615', 'a shift to the right by 63');
      is(Low::mixed(65535, 3), '2', 'a sum, an and and a shift beyond 64 bits under a constant mask');
      is(Low::reassigned(1, 4), '0', 'the value the variable holds');
      """);
  }

  /// <summary>
  /// BigInts are compared and normalised by their digits rather than through the overloaded operators of
  /// <c>Math::BigInt</c>, which make a <c>Math::BigInt</c> of every plain operand.
  /// </summary>
  [Test]
  public void BigInts_AreComparedAndNormalisedByTheirDigits() {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var module = new IrModule("Digits", [
      Function("less", IrType.Bool, [a, b], new IrReturn(Bin(IrBinaryOp.Less, R(a), R(b)))),
      Function("sign", IrType.I32, [a],
        new IrIf(Bin(IrBinaryOp.Less, R(a), new IrBigConst(0)), Block(new IrReturn(I(-1))), null),
        new IrIf(Bin(IrBinaryOp.Greater, R(a), new IrBigConst(0)), Block(new IrReturn(I(1))), null),
        new IrReturn(I(0))),
      Function("plus", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Add, R(a), R(b)))),
      Function("rem", IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Remainder, R(a), R(b))))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("return -1 if _ply_bi_cmp($a_, 0) < 0;"), "a condition");
    Assert.That(source, Does.Contain("((_ply_bi_cmp($a_, $b_) < 0) ? 1 : 0)"), "a value");
    RunPerl(source, "Digits", """
      sub B { Math::BigInt->new($_[0]) }
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      sub dies { my ($code, $want, $what) = @_; eval { $code->(); 1 } and die "$what: no error\n"; die "$what: $@" unless $@ =~ /$want/; }
      sub plain { my ($got, $want, $what) = @_; is($got, $want, $what); die "$what: a Math::BigInt\n" if ref $got; }
      sub big { my ($got, $want, $what) = @_; is($got, $want, $what); die "$what: no Math::BigInt\n" unless ref $got; }
      is(Digits::less(18446744073709551615, -1), '0', 'plain integers, unsigned and signed');
      is(Digits::less(B('-100000000000000000000'), 18446744073709551615), '1', 'a long negative Math::BigInt by its sign');
      is(Digits::less(B('100000000000000000000'), -1), '0', 'a long positive Math::BigInt by its sign');
      is(Digits::less(5, B('-100000000000000000000')), '0', 'a plain integer and a long negative one');
      is(Digits::less(5, B('100000000000000000000')), '1', 'a plain integer and a long positive one');
      is(Digits::less(B('99999999999999999999'), 18446744073709551615), '0', 'a Math::BigInt of 20 digits by its value');
      is(Digits::less(3, B(4)), '1', 'a short Math::BigInt made outside');
      is(Digits::less(B('100000000000000000001'), B('100000000000000000000')), '0', 'two Math::BigInts');
      is(Digits::sign(B('-100000000000000000000')), '-1', 'a condition on a negative Math::BigInt');
      is(Digits::sign(B('100000000000000000000')), '1', 'on a positive one');
      is(Digits::sign(0), '0', 'on zero');
      plain(Digits::plus(B('18446744073709551614'), 1), '18446744073709551615', '2^64 - 1 is plain');
      big(Digits::plus(B('18446744073709551615'), 1), '18446744073709551616', '2^64 is not');
      big(Digits::plus(B('99999999999999999999'), 0), '99999999999999999999', 'nor a larger number of 20 digits');
      plain(Digits::plus(B('-9223372036854775806'), -1), '-9223372036854775807', '-(2^63 - 1) is plain');
      big(Digits::plus(B('-9223372036854775807'), -1), '-9223372036854775808', '-2^63 is not');
      big(Digits::plus(B('-9999999999999999999'), 0), '-9999999999999999999', 'nor a smaller number of 19 digits');
      big(Digits::plus(B('-10000000000000000000'), 0), '-10000000000000000000', 'nor one of 20');
      plain(Digits::plus(B('-1000000000000000000'), 0), '-1000000000000000000', 'a negative number of 19 digits that fits');
      plain(Digits::rem(B('100000000000000000007'), B('100000000000000000000')), '7', 'a remainder of Math::BigInts');
      is(Digits::rem(B('-100000000000000000007'), B('100000000000000000000')), '-7', 'truncated towards zero');
      dies(sub { Digits::rem(5, B(0)) }, 'DivideByZero', 'by a Math::BigInt of zero');
      """);
  }

  /// <summary>
  /// A BigInt masked with <c>2^k - 1</c> that an integer type holds is already its conversion to the type,
  /// and a float made a BigInt only to be made an integer of at most 32 bits is checked as the float it is.
  /// </summary>
  [Test]
  public void BigInts_MaskedOrMadeOfAFloat_ConvertWithoutAMathBigInt() {
    var a = L("a", IrType.BigInt);
    var d = L("d", IrType.F64);
    var module = new IrModule("Masks", [
      Function("fromF64", IrType.BigInt, [d], new IrReturn(new IrConvert(IrType.BigInt, R(d), IrConversion.Trap))),
      Function("toI32", IrType.I32, [d], new IrReturn(new IrConvert(IrType.I32, R(d), IrConversion.Trap))),
      Function("lowU16", IrType.U16, [a], new IrReturn(new IrConvert(IrType.U16, Bin(IrBinaryOp.And, R(a), new IrBigConst(0xFFFF)), IrConversion.Wrap))),
      Function("lowI16", IrType.I16, [a], new IrReturn(new IrConvert(IrType.I16, Bin(IrBinaryOp.And, new IrBigConst(0xFFFF), R(a)), IrConversion.Wrap))),
      Function("lowU64", IrType.U64, [a], new IrReturn(new IrConvert(IrType.U64, Bin(IrBinaryOp.And, R(a), new IrBigConst(ulong.MaxValue)), IrConversion.Wrap))),
      Function("count", IrType.I32, [d], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.BigInt, R(d), IrConversion.Trap), IrConversion.Trap))),
      Function("wrapped", IrType.I32, [d], new IrReturn(new IrConvert(IrType.I32, new IrConvert(IrType.BigInt, R(d), IrConversion.Trap), IrConversion.Wrap))),
      Function("wide", IrType.I64, [d], new IrReturn(new IrConvert(IrType.I64, new IrConvert(IrType.BigInt, R(d), IrConversion.Trap), IrConversion.Trap))),
      Function("lowF64", IrType.F64, [a], new IrReturn(new IrConvert(IrType.F64, Bin(IrBinaryOp.And, R(a), new IrBigConst(0xFF)), IrConversion.Wrap)))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("return _ply_bi_and($a_, 65535);"), "a mask that u16 holds converts as it is");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_bi_and(65535, $a_), 16, 1, 0, 'i16');"), "one that i16 does not hold is converted");
    Assert.That(source, Does.Contain("return do { no integer; my $_v = int($d);"), "a float through a BigInt to i32 makes no BigInt");
    Assert.That(source, Does.Contain("return ($d > -2147483649 && $d < 2147483648 ? int($d) : die(\"Overflow: conversion outside i32\\n\"));"), "a plain float is checked without a do block");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_float_to_big($d), 32, 1, 0, 'i32');"), "unless the conversion wraps");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_float_to_big($d), 64, 1, 1, 'i64');"), "or the target is 64 bits wide");
    Assert.That(source, Does.Contain("return _ply_bi_to_f64(_ply_bi_and($a_, 255));"), "a masked BigInt made a float is converted");
    RunPerl(source, "Masks", """
      sub B { Math::BigInt->new($_[0]) }
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; }
      sub dies { my ($code, $want, $what) = @_; eval { $code->(); 1 } and die "$what: no error\n"; die "$what: $@" unless $@ =~ /$want/; }
      sub plain { my ($got, $want, $what) = @_; is($got, $want, $what); die "$what: a Math::BigInt\n" if ref $got; }
      sub big { my ($got, $want, $what) = @_; is($got, $want, $what); die "$what: no Math::BigInt\n" unless ref $got; }
      plain(Masks::from_f64(9007199254740991), '9007199254740991', 'the largest float below 2^53');
      plain(Masks::from_f64(-9007199254740991), '-9007199254740991', 'the smallest above -2^53');
      plain(Masks::from_f64(9007199254740992), '9007199254740992', '2^53 itself');
      plain(Masks::from_f64(-3.7), '-3', 'truncated towards zero');
      plain(Masks::from_f64(-0.0), '0', 'negative zero');
      dies(sub { Masks::from_f64(9**9**9 / 9**9**9) }, 'Overflow', 'NaN');
      is(Masks::to_i32(2147483647.9), '2147483647', 'just below 2^31');
      is(Masks::to_i32(-2147483648.5), '-2147483648', 'just above -2^31 - 1');
      dies(sub { Masks::to_i32(2147483648.0) }, 'Overflow', '2^31');
      dies(sub { Masks::to_i32(-2147483649.0) }, 'Overflow', '-2^31 - 1');
      dies(sub { Masks::to_i32(9**9**9) }, 'Overflow', 'infinity');
      dies(sub { Masks::to_i32(9**9**9 / 9**9**9) }, 'Overflow', 'NaN');
      is(Masks::to_i32(-0.5), '0', 'a fraction above zero');
      plain(Masks::low_u16(B('100000000000000065535')), '65535', 'the low bits of a Math::BigInt');
      is(Masks::low_u16(-1), '65535', 'of a negative number');
      is(Masks::low_i16(65535), '-1', 'a mask i16 does not hold wraps');
      is(Masks::low_u64(-1), '18446744073709551615', 'all 64 bits');
      is(Masks::count(44.0), '44', 'a count');
      is(Masks::count(-2147483648.9), '-2147483648', 'truncated just above -2^31 - 1');
      is(Masks::count(2147483647.9), '2147483647', 'truncated just below 2^31');
      dies(sub { Masks::count(2147483648.0) }, 'Overflow: conversion outside i32', '2^31 is outside i32');
      dies(sub { Masks::count(-2147483649.0) }, 'Overflow: conversion outside i32', 'as is -2^31 - 1');
      dies(sub { Masks::count(9**9**9) }, 'Overflow: conversion outside bigint', 'infinity is no BigInt');
      dies(sub { Masks::count(-9**9**9) }, 'Overflow: conversion outside bigint', 'nor its negation');
      dies(sub { Masks::count(9**9**9 / 9**9**9) }, 'Overflow: conversion outside bigint', 'nor NaN');
      is(Masks::wrapped(4294967297.0), '1', 'a wrapping conversion');
      is(Masks::wide(4294967297.0), '4294967297', 'a conversion to 64 bits');
      is(Masks::low_f64(B('100000000000000000255')), '255', 'the low bits as a float');
      """);
  }

  /// <summary>
  /// A BigInt operation converted with wrapping to an unsigned type, and the operands of a masked sum, are only
  /// wanted to their low bits: a 64-bit rotation and a chain of additions make no <c>Math::BigInt</c>.
  /// </summary>
  [Test]
  public void BigInts_WrappedToAnUnsignedType_ComputeTheirLowBitsNatively() {
    var a = L("a", IrType.BigInt);
    var b = L("b", IrType.BigInt);
    var c = L("c", IrType.BigInt);
    var n = L("n", IrType.I32);
    var all = new IrBigConst(ulong.MaxValue);
    var module = new IrModule("Wraps", [
      Function("rotr", IrType.U64, [a, n], new IrReturn(new IrConvert(IrType.U64,
        Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftRight, R(a), R(n)), Bin(IrBinaryOp.ShiftLeft, R(a), Bin(IrBinaryOp.Subtract, I(64), R(n)))), IrConversion.Wrap))),
      Function("sum", IrType.BigInt, [a, b, c], new IrReturn(Bin(IrBinaryOp.And,
        Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, R(a), R(b)), Bin(IrBinaryOp.Xor, R(a), R(c))), R(c)), all))),
      Function("product", IrType.U32, [a, b], new IrReturn(new IrConvert(IrType.U32, Bin(IrBinaryOp.Multiply, R(a), R(b)), IrConversion.Wrap))),
      Function("signed", IrType.I32, [a, b], new IrReturn(new IrConvert(IrType.I32, Bin(IrBinaryOp.Add, R(a), R(b)), IrConversion.Wrap))),
      Function("trapped", IrType.U32, [a, b], new IrReturn(new IrConvert(IrType.U32, Bin(IrBinaryOp.Add, R(a), R(b)), IrConversion.Trap))),
      Function("negated", IrType.U32, [a], new IrReturn(new IrConvert(IrType.U32, new IrUnary(IrUnaryOp.Negate, R(a)), IrConversion.Wrap))),
      Function("divided", IrType.U32, [a, b], new IrReturn(new IrConvert(IrType.U32, Bin(IrBinaryOp.Divide, R(a), R(b)), IrConversion.Wrap)))
    ]);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    var source = Emit(module);
    Assert.That(source, Does.Contain("return (_ply_big_shift_low($a_, -($n), 18446744073709551615) | _ply_big_shift_low($a_, "), "a rotation");
    Assert.That(source, Does.Contain("_ply_bi_wrap_add(_ply_bi_wrap_add(_ply_bi_wrap_add($a_, $b_, 18446744073709551615), (_ply_bi_and($a_, 18446744073709551615) ^ _ply_bi_and($c, 18446744073709551615)), 18446744073709551615), $c, 18446744073709551615)"), "a chain of additions");
    Assert.That(source, Does.Contain("return _ply_bi_wrap_mul($a_, $b_, 4294967295);"), "a product to u32");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_bi_add($a_, $b_), 32, 1, 0, 'i32');"), "not to a signed type");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_bi_add($a_, $b_), 32, 0, 1, 'u32');"), "nor a trapping conversion");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_bi_neg($a_), 32, 0, 0, 'u32');"), "nor of another operation");
    Assert.That(source, Does.Contain("return _ply_big_to_integer(_ply_big_divide($a_, $b_, 0), 32, 0, 0, 'u32');"), "nor of a division");
    RunPerl(source, "Wraps", """
      sub B { Math::BigInt->new($_[0]) }
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless "$got" eq "$want"; die "$what: a Math::BigInt\n" if ref $got; }
      is(Wraps::rotr(1, 1), '9223372036854775808', 'the low bit to the top');
      is(Wraps::rotr(81985529216486895, 8), '17222085231038278605', 'a rotation by 8');
      is(Wraps::rotr(18446744073709551615, 63), '18446744073709551615', 'all bits');
      is(Wraps::rotr(B('18446744073709551617'), 1), '9223372036854775808', 'a Math::BigInt beyond 64 bits');
      is(Wraps::sum(18446744073709551615, 18446744073709551615, 18446744073709551615), '18446744073709551613', 'sums beyond 2^64 wrap');
      is(Wraps::sum(1, 2, 3), '8', 'small sums');
      is(Wraps::sum(B('-1'), 1, B('36893488147419103232')), '18446744073709551615', 'negative and long operands');
      is(Wraps::product(4294967296 + 3, 5), '15', 'a product to u32');
      is(Wraps::signed(2147483647, 1), '-2147483648', 'a sum to i32 wraps signed');
      is(Wraps::negated(1), '4294967295', 'a negation to u32');
      is(Wraps::divided(B('42949672970'), 2), '5', 'a quotient to u32');
      """);
  }

  private static void RunPerl(string moduleSource, string packageName, string driverBody) {
    var dir = Path.Combine(Path.GetTempPath(), "polypiler-perl-ecma-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try {
      File.WriteAllText(Path.Combine(dir, packageName + ".pm"), moduleSource);
      var script = Path.Combine(dir, "run.pl");
      File.WriteAllText(script, $"use strict;\nuse warnings;\nuse lib '.';\nuse {packageName};\n{driverBody}\nprint \"ok\\n\";\n");
      var psi = new ProcessStartInfo(PerlTool.Executable) {
        WorkingDirectory = dir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
      };
      psi.ArgumentList.Add(script);
      using var process = Process.Start(psi)!;
      var stdout = process.StandardOutput.ReadToEnd();
      var stderr = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, stdout.Trim(), stderr), Is.EqualTo((0, "ok", "")), $"{stderr}\n--- pm ---\n{moduleSource}");
    } finally {
      Directory.Delete(dir, true);
    }
  }

}
