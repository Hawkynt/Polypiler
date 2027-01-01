using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>BigInt</c> of a string (#2489), StringToBigInt of ECMA-262 §7.1.14: the text without the white space and line terminators
/// around it, empty for <c>0n</c>; a decimal integer with an optional sign, or <c>0x</c>, <c>0o</c> or <c>0b</c> and the digits of
/// that radix, without a sign; anything else is the <c>SyntaxError</c> JavaScript throws, the IR's
/// <see cref="IrExceptionClass.FormatException"/>. A literal is parsed here, any other text by a function of the module. The way
/// back, <c>toString(radix)</c> of a <c>BigInt</c> of no bound, is a function of the module as well.
/// </summary>
internal sealed partial class Lowering {

  private string? _bigIntOfText;
  private string? _bigIntRadix;

  /// <summary>
  /// <c>toString(radix)</c> of a <c>BigInt</c> of no bound (§21.2.3.3, BigInt::toString): <c>0</c> for zero, else the digits of
  /// the magnitude from the last, 0-9 then a-z, after a minus sign for a negative value; made the first time.
  /// </summary>
  private IrCall BigIntRadix(IrExpr value, int radix) {
    if (this._bigIntRadix is null) {
      this._bigIntRadix = "$bigIntRadix";
      var (number, @base, negative, text, digit) = (new IrLocal("v", IrType.BigInt), new IrLocal("r", IrType.I32), new IrLocal("m", IrType.Bool),
        new IrLocal("s", IrType.String), new IrLocal("d", IrType.I32));
      IrExpr Ref(IrLocal local) => new IrLocalRef(local);
      IrExpr Big(IrExpr word) => new IrConvert(IrType.BigInt, word, IrConversion.Wrap);
      var character = Str(IrIntrinsicOp.StrFromCodeUnit, IrType.String, new IrConvert(IrType.U16,
        new IrConditional(new IrBinary(IrBinaryOp.Less, Ref(digit), I32(10)), new IrBinary(IrBinaryOp.Add, Ref(digit), I32('0')), new IrBinary(IrBinaryOp.Add, Ref(digit), I32('a' - 10))), IrConversion.Wrap));
      this.Callbacks.Add(new IrFunction(this._bigIntRadix, false, IrType.String, [number, @base], [negative, text, digit], new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(number), new IrBigConst(0)), new IrBlock([new IrReturn(new IrStrConst("0"))]), null),
        new IrDeclare(negative, new IrBinary(IrBinaryOp.Less, Ref(number), new IrBigConst(0))),
        new IrIf(Ref(negative), new IrBlock([new IrAssign(number, new IrBinary(IrBinaryOp.Subtract, new IrBigConst(0), Ref(number)))]), null),
        new IrDeclare(text, new IrStrConst("")),
        new IrDeclare(digit, I32(0)),
        new IrWhile(new IrBinary(IrBinaryOp.Greater, Ref(number), new IrBigConst(0)), new IrBlock([
          new IrAssign(digit, new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.Remainder, Ref(number), Big(Ref(@base))), IrConversion.Wrap)),
          new IrAssign(text, Str(IrIntrinsicOp.StrConcat, IrType.String, character, Ref(text))),
          new IrAssign(number, new IrBinary(IrBinaryOp.Divide, Ref(number), Big(Ref(@base))))
        ])),
        new IrReturn(new IrConditional(Ref(negative), Str(IrIntrinsicOp.StrConcat, IrType.String, new IrStrConst("-"), Ref(text)), Ref(text)))
      ])));
    }

    return new IrCall(this._bigIntRadix, IrType.String, [value, I32(radix)]);
  }

  /// <summary>The integer a text is to <c>BigInt</c>, or <see langword="null"/> where JavaScript throws a <c>SyntaxError</c>.</summary>
  public static BigInteger? BigIntOf(string text) {
    var (start, end) = (0, text.Length);
    while (start < end && IsSpace(text[start]))
      ++start;
    while (end > start && IsSpace(text[end - 1]))
      --end;

    if (start == end)
      return BigInteger.Zero;

    var (radix, negative) = (10, false);
    if (end - start > 2 && text[start] == '0' && (text[start + 1] | 32) is 'x' or 'o' or 'b') {
      radix = (text[start + 1] | 32) switch { 'x' => 16, 'o' => 8, _ => 2 };
      start += 2;
    } else if (text[start] is '+' or '-') {
      negative = text[start] == '-';
      ++start;
    }

    if (start == end)
      return null;

    var value = BigInteger.Zero;
    for (var at = start; at < end; ++at) {
      var digit = DigitOf(text[at]);
      if (digit >= radix)
        return null;

      value = value * radix + digit;
    }

    return negative ? -value : value;
  }

  /// <summary>The value of a digit of radix 36 at most, 36 for any other character.</summary>
  private static int DigitOf(char unit) => unit switch {
    >= '0' and <= '9' => unit - '0',
    _ when (unit | 32) is >= 'a' and <= 'z' => (unit | 32) - 'a' + 10,
    _ => 36
  };

  /// <summary>WhiteSpace and LineTerminator of ECMA-262 §12.2 and §12.3: the code units StrWhiteSpaceChar trims.</summary>
  private static bool IsSpace(char unit) => unit is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00A0' or '\u1680' or (>= '\u2000' and <= '\u200A')
    or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF';

  /// <summary>The code units <see cref="IsSpace"/> takes, for the function of the module, which tests them one by one.</summary>
  internal static readonly (int Low, int High)[] Spaces = [(9, 13), (32, 32), (0xA0, 0xA0), (0x1680, 0x1680), (0x2000, 0x200A), (0x2028, 0x2029), (0x202F, 0x202F), (0x205F, 0x205F), (0x3000, 0x3000), (0xFEFF, 0xFEFF)];

  /// <summary>
  /// <c>BigInt</c> of a text that is no literal: a call of the function of the module that parses it as <see cref="BigIntOf"/> does,
  /// made the first time.
  /// </summary>
  private IrCall BigIntOfText(IrExpr text) {
    if (this._bigIntOfText is null) {
      this._bigIntOfText = "$bigIntOf";
      var (source, start, end, radix, negative, value, digit) = (new IrLocal("s", IrType.String), new IrLocal("i", IrType.I32), new IrLocal("e", IrType.I32),
        new IrLocal("r", IrType.I32), new IrLocal("m", IrType.Bool), new IrLocal("v", IrType.BigInt), new IrLocal("d", IrType.I32));
      IrExpr Ref(IrLocal local) => new IrLocalRef(local);
      IrExpr Unit(IrExpr at) => new IrConvert(IrType.I32, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(source), at), IrConversion.Wrap);
      IrExpr Is(IrExpr unit, int code) => new IrBinary(IrBinaryOp.Equal, unit, I32(code));
      IrExpr Any(params IrExpr[] tests) => tests.Aggregate((first, second) => new IrBinary(IrBinaryOp.LogicalOr, first, second));
      IrExpr All(params IrExpr[] tests) => tests.Aggregate((first, second) => new IrBinary(IrBinaryOp.LogicalAnd, first, second));
      IrExpr Space(IrExpr at) => Any([.. Spaces.Select(range => range.Low == range.High ? Is(Unit(at), range.Low)
        : All(new IrBinary(IrBinaryOp.GreaterOrEqual, Unit(at), I32(range.Low)), new IrBinary(IrBinaryOp.LessOrEqual, Unit(at), I32(range.High))))]);
      IrExpr Lower(IrExpr at) => new IrBinary(IrBinaryOp.Or, Unit(at), I32(32));
      IrExpr Plus(IrExpr at, int by) => new IrBinary(IrBinaryOp.Add, at, I32(by));
      IrStmt Step(IrLocal local, int by) => new IrAssign(local, Plus(Ref(local), by));
      var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.FormatException), IrExceptionClass.Constructor(IrExceptionClass.FormatException, 1),
        [Str(IrIntrinsicOp.StrConcat, IrType.String, Str(IrIntrinsicOp.StrConcat, IrType.String, new IrStrConst("Cannot convert "), Ref(source)), new IrStrConst(" to a BigInt"))]));
      // A digit of radix 36 at most, 36 for any other code unit.
      var digitOf = new IrConditional(All(new IrBinary(IrBinaryOp.GreaterOrEqual, Unit(Ref(start)), I32('0')), new IrBinary(IrBinaryOp.LessOrEqual, Unit(Ref(start)), I32('9'))),
        new IrBinary(IrBinaryOp.Subtract, Unit(Ref(start)), I32('0')),
        new IrConditional(All(new IrBinary(IrBinaryOp.GreaterOrEqual, Lower(Ref(start)), I32('a')), new IrBinary(IrBinaryOp.LessOrEqual, Lower(Ref(start)), I32('z'))),
          new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Subtract, Lower(Ref(start)), I32('a')), I32(10)), I32(36)));
      var prefixed = All(new IrBinary(IrBinaryOp.Greater, new IrBinary(IrBinaryOp.Subtract, Ref(end), Ref(start)), I32(2)), Is(Unit(Ref(start)), '0'),
        Any(Is(Lower(Plus(Ref(start), 1)), 'x'), Is(Lower(Plus(Ref(start), 1)), 'o'), Is(Lower(Plus(Ref(start), 1)), 'b')));
      this.Callbacks.Add(new IrFunction(this._bigIntOfText, false, IrType.BigInt, [source], [start, end, radix, negative, value, digit], new IrBlock([
        new IrDeclare(start, I32(0)),
        new IrDeclare(end, Str(IrIntrinsicOp.StrLength, IrType.I32, Ref(source))),
        new IrWhile(All(new IrBinary(IrBinaryOp.Less, Ref(start), Ref(end)), Space(Ref(start))), new IrBlock([Step(start, 1)])),
        new IrWhile(All(new IrBinary(IrBinaryOp.Greater, Ref(end), Ref(start)), Space(Plus(Ref(end), -1))), new IrBlock([Step(end, -1)])),
        new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(start), Ref(end)), new IrBlock([new IrReturn(new IrBigConst(0))]), null),
        new IrDeclare(radix, I32(10)),
        new IrDeclare(negative, new IrConst(IrType.Bool, 0)),
        new IrIf(prefixed, new IrBlock([
          new IrAssign(radix, new IrConditional(Is(Lower(Plus(Ref(start), 1)), 'x'), I32(16), new IrConditional(Is(Lower(Plus(Ref(start), 1)), 'o'), I32(8), I32(2)))),
          Step(start, 2)
        ]), new IrBlock([
          new IrIf(Any(Is(Unit(Ref(start)), '+'), Is(Unit(Ref(start)), '-')), new IrBlock([
            new IrAssign(negative, Is(Unit(Ref(start)), '-')),
            Step(start, 1)
          ]), null)
        ])),
        new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(start), Ref(end)), new IrBlock([thrown]), null),
        new IrDeclare(value, new IrBigConst(0)),
        new IrDeclare(digit, I32(0)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(start), Ref(end)), new IrBlock([
          new IrAssign(digit, digitOf),
          new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, Ref(digit), Ref(radix)), new IrBlock([thrown]), null),
          new IrAssign(value, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, Ref(value), new IrConvert(IrType.BigInt, Ref(radix), IrConversion.Wrap)),
            new IrConvert(IrType.BigInt, Ref(digit), IrConversion.Wrap))),
          Step(start, 1)
        ])),
        new IrReturn(new IrConditional(Ref(negative), new IrBinary(IrBinaryOp.Subtract, new IrBigConst(0), Ref(value)), Ref(value)))
      ])));
    }

    return new IrCall(this._bigIntOfText, IrType.BigInt, [text]);
  }

}
