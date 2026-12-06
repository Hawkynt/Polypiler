using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Frontends.Python.Lowering;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Semantics;

/// <summary>
/// The format-spec mini-language (#1750): <c>format(x, spec)</c> of an <c>int</c>, a <c>bool</c>, a
/// <c>float</c>, a <c>str</c> and a value of several types, as CPython 3.14 writes it. The helpers carry
/// <c>Python/formatter_unicode.c</c> (the parser of a spec, the widths and the grouping of a number),
/// <c>Python/pystrtod.c</c> (<c>format_float_short</c>, the layout of a float's digits) and
/// <c>Objects/unicodeobject.c</c> (<c>_PyUnicode_InsertThousandsGrouping</c>) across into IR; their
/// messages are CPython's. The digits of a float at a precision are those of <c>_Py_dg_dtoa</c>: the
/// exact binary value scaled by a power of ten and rounded half to even, computed with integers.
/// </summary>
public static partial class PyHelpers {

  /// <summary><c>(bigint, str spec, str type name) → str</c>: <c>format(n, spec)</c> of an <c>int</c>; the type name is <c>int</c> or <c>bool</c>, as the messages name it.</summary>
  public const string FormatInt = "PlyPyFormatInt";

  /// <summary><c>(bool, str spec) → str</c>: <c>format(b, spec)</c>, <c>True</c> or <c>False</c> for the empty spec and the int otherwise.</summary>
  public const string FormatBool = "PlyPyFormatBool";

  /// <summary><c>(f64, str spec) → str</c>: <c>format(x, spec)</c> of a <c>float</c>.</summary>
  public const string FormatFloat = "PlyPyFormatFloat";

  /// <summary><c>(str, str spec) → str</c>: <c>format(s, spec)</c> of a <c>str</c>.</summary>
  public const string FormatStr = "PlyPyFormatStr";

  /// <summary><c>(variant, str spec) → str</c>: <c>format(v, spec)</c> of a value of several types.</summary>
  public const string FormatValue = "PlyPyFormatValue";

  private const string Spec = "PlyPySpec";
  private const string FloatSpec = "PlyPyFormatFloatSpec";
  private const string Layout = "PlyPyLayout";
  private const string Group = "PlyPyGroup";
  private const string Radix = "PlyPyRadix";
  private const string Points = "PlyPyPoints";
  private const string UnknownCode = "PlyPyUnknownCode";

  // The fields of a parsed spec, the indices of the i32[] PlyPySpec gives.
  private const int FieldFill = 0, FieldAlign = 1, FieldSign = 2, FieldZ = 3, FieldAlternate = 4, FieldWidth = 5, FieldThousands = 6;
  private const int FieldPrecision = 7, FieldFraction = 8, FieldType = 9, FieldFillLength = 10;

  /// <summary>The thousands separator <c>_</c> every four digits, of <c>b o x X</c> (<c>LT_UNDER_FOUR_LOCALE</c>).</summary>
  private const int UnderFour = 4;

  private static readonly IrType _fields = IrType.Array(IrType.I32);

  /// <summary>The text of a double at a precision, shared with the other frontends (<see cref="FloatTextFunctions"/>).</summary>
  private static readonly string DoubleText = FloatTextFunctions.DoubleText(Prefix), Repeated = FloatTextFunctions.Repeated(Prefix);

  private static IrFunction[] BuildFormatting(PythonHelpers numbers)
    => [BuildSpec(), BuildFormatStr(), BuildFormatInt(numbers), BuildFormatBool(), BuildFormatFloat(), BuildFloatSpec(), BuildLayout(),
      BuildGroup(), BuildRadix(), BuildPoints(), BuildUnknownCode(), BuildFormatValue(), .. FloatTextFunctions.Build(Prefix)];

  private static IrExpr Field(IrLocal fields, int index) => new IrArrayLoad(Ref(fields), Int32(index));

  private static IrExpr IsUnit(IrExpr unit, char expected) => Equal(unit, Unit(expected));

  private static IrExpr AtLeast(IrExpr left, IrExpr right) => Binary(IrBinaryOp.GreaterOrEqual, left, right);

  private static IrExpr Max(IrExpr left, IrExpr right) => Choose(Binary(IrBinaryOp.Greater, left, right), left, right);

  private static IrExpr Digit(IrExpr unit) => All2(AtLeast(unit, Unit('0')), Binary(IrBinaryOp.LessOrEqual, unit, Unit('9')));

  private static IrExpr Zeros(IrExpr count) => Call(Repeated, _str, Text("0"), count);

  private static IrStmt Raise(string message) => ValueError(Text(message));

  /// <summary>The fill of a parsed spec: the code point written before the alignment, else a space or the <c>0</c> of zero padding.</summary>
  private static IrExpr FillOf(IrLocal spec, IrLocal fields)
    => Choose(Binary(IrBinaryOp.Greater, Field(fields, FieldFillLength), Int32(0)), Substring(Ref(spec), Int32(0), Field(fields, FieldFillLength)), FromUnit(Field(fields, FieldFill)));

  #region The spec

  /// <summary>
  /// <c>(str spec, str type name, i32 default type, i32 default alignment) → i32[]</c>: the fields of a
  /// spec as <c>parse_internal_render_format_spec</c> reads it, and its <c>ValueError</c>. A width or a
  /// precision beyond an <c>i32</c> is "Too many decimal digits", where CPython takes up to an
  /// <c>ssize_t</c>; only the ASCII digits are digits.
  /// </summary>
  private static IrFunction BuildSpec() {
    var (spec, name, defaultType, defaultAlign) = (Local("spec", _str), Local("name", _str), Local("defaultType", _i32), Local("defaultAlign", _i32));
    var (pos, end, fill, fillLength, align, sign, z, alternate, width, thousands, precision, fraction, type) = (Local("pos", _i32), Local("end", _i32),
      Local("fill", _i32), Local("fillLength", _i32), Local("align", _i32), Local("sign", _i32), Local("z", _i32), Local("alternate", _i32), Local("width", _i32),
      Local("thousands", _i32), Local("precision", _i32), Local("fraction", _i32), Local("type", _i32));
    var (alignSet, first, consumed, accumulator, digit, rest) = (Local("alignSet", _bool), Local("first", _i32), Local("consumed", _i32), Local("accumulator", _i32),
      Local("digit", _i32), Local("rest", _i32));
    IrExpr At(IrExpr index) => UnitAt(Ref(spec), index);
    IrExpr Here() => At(Ref(pos));
    IrExpr Left() => Less(Ref(pos), Ref(end));
    IrExpr Align(IrExpr unit) => Any(IsUnit(unit, '<'), IsUnit(unit, '>'), IsUnit(unit, '='), IsUnit(unit, '^'));
    // get_integer: the digits at pos, their count in consumed and their value in accumulator.
    IrStmt[] Integer() => [
      Assign(consumed, Int32(0)),
      Assign(accumulator, Int32(0)),
      While(All2(Left(), Digit(Here())),
        Assign(digit, Minus(Here(), Unit('0'))),
        If(Binary(IrBinaryOp.Greater, Ref(accumulator), Binary(IrBinaryOp.Divide, Minus(Int32(int.MaxValue), Ref(digit)), Int32(10))), Raise("Too many decimal digits in format string")),
        Assign(accumulator, Plus(Binary(IrBinaryOp.Multiply, Ref(accumulator), Int32(10)), Ref(digit))),
        Increment(pos),
        Increment(consumed))
    ];
    IrStmt Both() => Raise("Cannot specify both ',' and '_'.");
    return Function(Spec, _fields, [spec, name, defaultType, defaultAlign],
      Declare(pos, Int32(0)),
      Declare(end, Length(Ref(spec))),
      Declare(fill, Unit(' ')),
      Declare(fillLength, Int32(0)),
      Declare(align, Ref(defaultAlign)),
      Declare(alignSet, Bool(false)),
      Declare(sign, Int32(0)),
      Declare(z, Int32(0)),
      Declare(alternate, Int32(0)),
      Declare(width, Int32(-1)),
      Declare(thousands, Int32(0)),
      Declare(precision, Int32(-1)),
      Declare(fraction, Int32(0)),
      Declare(type, Ref(defaultType)),
      Declare(consumed, Int32(0)),
      Declare(accumulator, Int32(0)),
      Declare(digit, Int32(0)),
      // A fill is one code point, a pair of surrogates included, before an alignment.
      Declare(first, Choose(Binary(IrBinaryOp.Greater, Ref(end), Int32(0)), Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(spec), Int32(0)), Int32(1))),
      IfElse(All2(Binary(IrBinaryOp.Greater, Ref(end), Ref(first)), Align(At(Ref(first)))), [
        Assign(align, At(Ref(first))),
        Assign(fill, Intrinsic(IrIntrinsicOp.StrCodePointAt, _i32, Ref(spec), Int32(0))),
        Assign(fillLength, Ref(first)),
        Assign(alignSet, Bool(true)),
        Assign(pos, Plus(Ref(first), Int32(1)))
      ], [
        If(All2(Left(), Align(Here())), Assign(align, Here()), Assign(alignSet, Bool(true)), Increment(pos))
      ]),
      If(All2(Left(), Any(IsUnit(Here(), ' '), IsUnit(Here(), '+'), IsUnit(Here(), '-'))), Assign(sign, Here()), Increment(pos)),
      If(All2(Left(), IsUnit(Here(), 'z')), Assign(z, Int32(1)), Increment(pos)),
      If(All2(Left(), IsUnit(Here(), '#')), Assign(alternate, Int32(1)), Increment(pos)),
      If(All2(All2(Equal(Ref(fillLength), Int32(0)), Left()), IsUnit(Here(), '0')),
        Assign(fill, Unit('0')),
        If(All2(Not(Ref(alignSet)), Equal(Ref(defaultAlign), Unit('>'))), Assign(align, Unit('='))),
        Increment(pos)),
      Block(Integer()),
      If(Binary(IrBinaryOp.Greater, Ref(consumed), Int32(0)), Assign(width, Ref(accumulator))),
      If(All2(Left(), IsUnit(Here(), ',')), Assign(thousands, Unit(',')), Increment(pos)),
      If(All2(Left(), IsUnit(Here(), '_')),
        If(Unequal(Ref(thousands), Int32(0)), Both()),
        Assign(thousands, Unit('_')),
        Increment(pos)),
      If(All2(All2(Left(), IsUnit(Here(), ',')), Equal(Ref(thousands), Unit('_'))), Both()),
      If(All2(Left(), IsUnit(Here(), '.')),
        Increment(pos),
        Block(Integer()),
        Assign(precision, Ref(accumulator)),
        If(All2(Left(), IsUnit(Here(), ',')),
          If(Equal(Ref(consumed), Int32(0)), Assign(precision, Int32(-1))),
          Assign(fraction, Unit(',')),
          Increment(pos),
          Increment(consumed)),
        If(All2(Left(), IsUnit(Here(), '_')),
          If(Unequal(Ref(fraction), Int32(0)), Both()),
          If(Equal(Ref(consumed), Int32(0)), Assign(precision, Int32(-1))),
          Assign(fraction, Unit('_')),
          Increment(pos),
          Increment(consumed)),
        If(All2(All2(Left(), IsUnit(Here(), ',')), Equal(Ref(fraction), Unit('_'))), Both()),
        If(Equal(Ref(consumed), Int32(0)), Raise("Format specifier missing precision"))),
      // What is left is the type: one code point, or the spec is invalid.
      Declare(rest, Minus(Ref(end), Ref(pos))),
      If(All2(Binary(IrBinaryOp.Greater, Ref(rest), Int32(0)), Unequal(Ref(rest), Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(spec), Ref(pos)))),
        ValueError(Text("Invalid format specifier '"), Ref(spec), Text("' for object of type '"), Ref(name), Text("'"))),
      If(Binary(IrBinaryOp.Greater, Ref(rest), Int32(0)), Assign(type, Intrinsic(IrIntrinsicOp.StrCodePointAt, _i32, Ref(spec), Ref(pos)))),
      If(Unequal(Ref(thousands), Int32(0)),
        IfElse(Any([.. "defgEG%F\0".Select(code => Equal(Ref(type), Unit(code)))]), [], [
          IfElse(All2(Any([.. "boxX".Select(code => Equal(Ref(type), Unit(code)))]), Equal(Ref(thousands), Unit('_'))), [Assign(thousands, Int32(UnderFour))], [
            ValueError(Text("Cannot specify '"), FromUnit(Ref(thousands)), Text("' with "), Call(UnknownCode, _str, Ref(type)), Text("."))
          ])
        ])),
      If(All2(Equal(Ref(type), Unit('n')), Unequal(Ref(fraction), Int32(0))),
        ValueError(Text("Cannot specify '"), FromUnit(Ref(fraction)), Text("' with 'n'."))),
      Return(Intrinsic(IrIntrinsicOp.ArrayOf, _fields, Ref(fill), Ref(align), Ref(sign), Ref(z), Ref(alternate), Ref(width), Ref(thousands), Ref(precision),
        Ref(fraction), Ref(type), Ref(fillLength))));
  }

  /// <summary><c>i32 → str</c>: a presentation type as CPython's messages quote it, <c>'c'</c> when printable ASCII and <c>'\x..'</c> otherwise.</summary>
  private static IrFunction BuildUnknownCode() {
    var code = Local("code", _i32);
    return Function(UnknownCode, _str, [code],
      If(All2(Binary(IrBinaryOp.Greater, Ref(code), Int32(32)), Less(Ref(code), Int32(128))), Return(Cat(Text("'"), FromUnit(Ref(code)), Text("'")))),
      Return(Cat(Text("'\\x"), Intrinsic(IrIntrinsicOp.FormatRadix, _str, Ref(code), Int32(16), Int32(0), Bool(false), Int32((int)RadixMode.SignMagnitude)), Text("'"))));
  }

  /// <summary><c>(i32 type, str type name)</c>: CPython's <c>ValueError</c> for a presentation type the value does not take.</summary>
  private static IrStmt Unknown(IrExpr type, IrExpr name)
    => ValueError(Text("Unknown format code "), Call(UnknownCode, _str, type), Text(" for object of type '"), name, Text("'"));

  /// <summary><c>str → i32</c>: the count of code points of a text, a pair of surrogates one of them.</summary>
  private static IrFunction BuildPoints() {
    var (text, i, n) = (Local("text", _str), Local("i", _i32), Local("n", _i32));
    return Function(Points, _i32, [text],
      Declare(i, Int32(0)),
      Declare(n, Int32(0)),
      While(Less(Ref(i), Length(Ref(text))),
        Assign(i, Plus(Ref(i), Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(text), Ref(i)))),
        Increment(n)),
      Return(Ref(n)));
  }

  #endregion

  #region str, int and bool

  /// <summary><c>format(s, spec)</c>: <c>format_string_internal</c>, the precision cutting the text to as many code points.</summary>
  private static IrFunction BuildFormatStr() {
    var (s, spec) = (Local("s", _str), Local("spec", _str));
    var (fields, length, cut, padding, left) = (Local("fields", _fields), Local("length", _i32), Local("cut", _i32), Local("padding", _i32), Local("left", _i32));
    var fill = FillOf(spec, fields);
    return Function(FormatStr, _str, [s, spec],
      If(Equal(Length(Ref(spec)), Int32(0)), Return(Ref(s))),
      Declare(fields, Call(Spec, _fields, Ref(spec), Text("str"), Unit('s'), Unit('<'))),
      If(Unequal(Field(fields, FieldType), Unit('s')), Unknown(Field(fields, FieldType), Text("str"))),
      If(IsUnit(Field(fields, FieldSign), ' '), Raise("Space not allowed in string format specifier")),
      If(Unequal(Field(fields, FieldSign), Int32(0)), Raise("Sign not allowed in string format specifier")),
      If(Unequal(Field(fields, FieldZ), Int32(0)), Raise("Negative zero coercion (z) not allowed in string format specifier")),
      If(Unequal(Field(fields, FieldAlternate), Int32(0)), Raise("Alternate form (#) not allowed in string format specifier")),
      If(IsUnit(Field(fields, FieldAlign), '='), Raise("'=' alignment not allowed in string format specifier")),
      Declare(length, Call(Points, _i32, Ref(s))),
      If(All2(AtLeast(Field(fields, FieldPrecision), Int32(0)), AtLeast(Ref(length), Field(fields, FieldPrecision))),
        // The first code points of the precision, a pair of surrogates two units of one.
        Declare(cut, Int32(0)),
        Assign(length, Int32(0)),
        While(Less(Ref(length), Field(fields, FieldPrecision)),
          Assign(cut, Plus(Ref(cut), Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(s), Ref(cut)))),
          Increment(length)),
        Assign(s, Substring(Ref(s), Int32(0), Ref(cut)))),
      Declare(padding, Minus(Max(Field(fields, FieldWidth), Ref(length)), Ref(length))),
      Declare(left, Choose(IsUnit(Field(fields, FieldAlign), '>'), Ref(padding), Choose(IsUnit(Field(fields, FieldAlign), '^'), Binary(IrBinaryOp.Divide, Ref(padding), Int32(2)), Int32(0)))),
      Return(Cat(Call(Repeated, _str, fill, Ref(left)), Ref(s), Call(Repeated, _str, fill, Minus(Ref(padding), Ref(left))))));
  }

  /// <summary>
  /// <c>format(n, spec)</c> of an <c>int</c>: <c>b c d o x X</c> by <c>format_long_internal</c>, <c>e E f F g G %</c>
  /// and none of the float the int converts to, any other type a <c>ValueError</c>.
  /// </summary>
  private static IrFunction BuildFormatInt(PythonHelpers numbers) {
    var (n, spec, name) = (Local("n", _big), Local("spec", _str), Local("name", _str));
    var (fields, type, digits, prefix, remainder, signChar, magnitude, @base) = (Local("fields", _fields), Local("type", _i32), Local("digits", _str), Local("prefix", _str),
      Local("remainder", _str), Local("signChar", _i32), Local("magnitude", _big), Local("base", _i32));
    IrExpr TypeIs(string codes) => Any([.. codes.Select(code => Equal(Ref(type), Unit(code)))]);
    return Function(FormatInt, _str, [n, spec, name],
      If(Equal(Length(Ref(spec)), Int32(0)), Return(Call(IntText, _str, Ref(n)))),
      Declare(fields, Call(Spec, _fields, Ref(spec), Ref(name), Unit('d'), Unit('>'))),
      Declare(type, Field(fields, FieldType)),
      If(TypeIs("eEfFgG%"), Return(Call(FloatSpec, _str, numbers.FloatOfInt(Ref(n)), Ref(fields), FillOf(spec, fields)))),
      If(Not(TypeIs("bcdoxXn")), Unknown(Ref(type), Ref(name))),
      If(Unequal(Field(fields, FieldPrecision), Int32(-1)), Raise("Precision not allowed in integer format specifier")),
      If(Unequal(Field(fields, FieldZ), Int32(0)), Raise("Negative zero coercion (z) not allowed in integer format specifier")),
      If(Equal(Ref(type), Unit('n')), Throw(IrExceptionClass.InvalidOperationException, Text("the format type 'n', which depends on the locale, is not supported by the translation"))),
      Declare(digits, Text("")),
      Declare(prefix, Text("")),
      Declare(remainder, Text("")),
      Declare(signChar, Int32(0)),
      IfElse(Equal(Ref(type), Unit('c')), [
        If(Unequal(Field(fields, FieldSign), Int32(0)), Raise("Sign not allowed with integer format specifier 'c'")),
        If(Unequal(Field(fields, FieldAlternate), Int32(0)), Raise("Alternate form (#) not allowed with integer format specifier 'c'")),
        If(Any(Less(Ref(n), Big(long.MinValue)), Binary(IrBinaryOp.Greater, Ref(n), Big(long.MaxValue))),
          Throw(IrExceptionClass.OverflowException, Text("Python int too large to convert to C long"))),
        If(Any(Less(Ref(n), Big(0)), Binary(IrBinaryOp.Greater, Ref(n), Big(0x10FFFF))), Throw(IrExceptionClass.OverflowException, Text("%c arg not in range(0x110000)"))),
        Assign(remainder, numbers.Chr(Convert(IrType.I64, Ref(n))))
      ], [
        Declare(@base, Choose(Equal(Ref(type), Unit('b')), Int32(2), Choose(Equal(Ref(type), Unit('o')), Int32(8), Choose(TypeIs("xX"), Int32(16), Int32(10))))),
        Declare(magnitude, Ref(n)),
        If(Less(Ref(n), Big(0)), Assign(signChar, Unit('-')), Assign(magnitude, new IrUnary(IrUnaryOp.Negate, Ref(n)))),
        Assign(digits, Choose(Equal(Ref(@base), Int32(10)), Call(IntText, _str, Ref(magnitude)), Call(Radix, _str, Ref(magnitude), Ref(@base), Equal(Ref(type), Unit('X'))))),
        If(All2(Unequal(Field(fields, FieldAlternate), Int32(0)), Unequal(Ref(@base), Int32(10))),
          Assign(prefix, Choose(Equal(Ref(type), Unit('b')), Text("0b"), Choose(Equal(Ref(type), Unit('o')), Text("0o"), Choose(Equal(Ref(type), Unit('X')), Text("0X"), Text("0x"))))))
      ]),
      Return(Call(Layout, _str, Ref(fields), FillOf(spec, fields), Ref(signChar), Ref(prefix), Ref(digits), Bool(false), Text(""), Ref(remainder))));
  }

  /// <summary><c>format(b, spec)</c>: <c>str(b)</c> for the empty spec, as <c>format_obj</c> takes it, and the int it is otherwise.</summary>
  private static IrFunction BuildFormatBool() {
    var (b, spec) = (Local("b", _bool), Local("spec", _str));
    return Function(FormatBool, _str, [b, spec],
      If(Equal(Length(Ref(spec)), Int32(0)), Return(Choose(Ref(b), Text("True"), Text("False")))),
      Return(Call(FormatInt, _str, Choose(Ref(b), Big(1), Big(0)), Ref(spec), Text("bool"))));
  }

  /// <summary><c>(bigint ≥ 0, i32 base, bool upper) → str</c>: the digits of an int in base 2, 8 or 16, sixty bits at a time.</summary>
  private static IrFunction BuildRadix() {
    var (n, @base, upper, chunk) = (Local("n", _big), Local("base", _i32), Local("upper", _bool), Local("chunk", _big));
    // FormatRadix takes a constant radix and padding: one call for each base, the last chunk unpadded.
    IrExpr Digits(IrExpr value, bool padded)
      => Choose(Equal(Ref(@base), Int32(2)), Chunk(value, 2, padded ? 60 : 0, false), Choose(Equal(Ref(@base), Int32(8)), Chunk(value, 8, padded ? 20 : 0, false),
        Choose(Ref(upper), Chunk(value, 16, padded ? 15 : 0, true), Chunk(value, 16, padded ? 15 : 0, false))));
    IrExpr Chunk(IrExpr value, int radix, int padding, bool capitals)
      => Intrinsic(IrIntrinsicOp.FormatRadix, _str, new IrConvert(IrType.I64, value, IrConversion.Wrap), Int32(radix), Int32(padding), Bool(capitals), Int32((int)RadixMode.SignMagnitude));
    return Function(Radix, _str, [n, @base, upper],
      Declare(chunk, Big(BigInteger.One << 60)),
      If(Less(Ref(n), Ref(chunk)), Return(Digits(Ref(n), false))),
      Return(Cat(Call(Radix, _str, Binary(IrBinaryOp.Divide, Ref(n), Ref(chunk)), Ref(@base), Ref(upper)),
        Digits(Binary(IrBinaryOp.Remainder, Ref(n), Ref(chunk)), true))));
  }

  #endregion

  #region float

  /// <summary><c>format(x, spec)</c> of a <c>float</c>: <c>str(x)</c> for the empty spec, otherwise the spec parsed with no default type.</summary>
  private static IrFunction BuildFormatFloat() {
    var (x, spec, fields) = (Local("x", _f64), Local("spec", _str), Local("fields", _fields));
    return Function(FormatFloat, _str, [x, spec],
      If(Equal(Length(Ref(spec)), Int32(0)), Return(Call(FloatRepr, _str, Ref(x)))),
      Declare(fields, Call(Spec, _fields, Ref(spec), Text("float"), Int32(0), Unit('>'))),
      If(Not(Any([.. "\0eEfFgGn%".Select(code => Equal(Field(fields, FieldType), Unit(code)))])), Unknown(Field(fields, FieldType), Text("float"))),
      Return(Call(FloatSpec, _str, Ref(x), Ref(fields), FillOf(spec, fields))));
  }

  /// <summary><c>(f64, i32[] fields, str fill) → str</c>: <c>format_float_internal</c> of a parsed spec.</summary>
  private static IrFunction BuildFloatSpec() {
    var (x, fields, fill) = (Local("x", _f64), Local("fields", _fields), Local("fill", _str));
    var (type, precision, addDot0, percent, body, signChar, i, digits, hasDecimal, start, frac) = (Local("type", _i32), Local("precision", _i32), Local("addDot0", _bool),
      Local("percent", _bool), Local("body", _str), Local("signChar", _i32), Local("i", _i32), Local("digits", _str), Local("hasDecimal", _bool), Local("start", _i32),
      Local("frac", _str));
    IrExpr Within() => Less(Ref(i), Length(Ref(body)));
    return Function(FloatSpec, _str, [x, fields, fill],
      Declare(type, Field(fields, FieldType)),
      If(Equal(Ref(type), Unit('n')), Throw(IrExceptionClass.InvalidOperationException, Text("the format type 'n', which depends on the locale, is not supported by the translation"))),
      Declare(precision, Field(fields, FieldPrecision)),
      Declare(addDot0, Bool(false)),
      Declare(percent, Bool(false)),
      If(Equal(Ref(type), Int32(0)), Assign(addDot0, Bool(true)), Assign(type, Unit('r'))),
      If(Equal(Ref(type), Unit('%')), Assign(type, Unit('f')), Assign(x, Binary(IrBinaryOp.Multiply, Ref(x), Float(100))), Assign(percent, Bool(true))),
      IfElse(Less(Ref(precision), Int32(0)), [Assign(precision, Choose(Equal(Ref(type), Unit('r')), Int32(0), Int32(6)))], [
        If(Equal(Ref(type), Unit('r')), Assign(type, Unit('g')))
      ]),
      Declare(body, Call(DoubleText, _str, Ref(x), Ref(type), Ref(precision), Unequal(Field(fields, FieldAlternate), Int32(0)), Ref(addDot0),
        Unequal(Field(fields, FieldZ), Int32(0)))),
      If(Ref(percent), Append(body, Text("%"))),
      Declare(signChar, Int32(0)),
      If(Intrinsic(IrIntrinsicOp.StrStartsWith, _bool, Ref(body), Text("-")), Assign(signChar, Unit('-')), Assign(body, Substring(Ref(body), Int32(1)))),
      // parse_number: the digits, a decimal point, the digits after it and the rest.
      Declare(i, Int32(0)),
      While(All2(Within(), Digit(UnitAt(Ref(body), Ref(i)))), Increment(i)),
      Declare(digits, Substring(Ref(body), Int32(0), Ref(i))),
      Declare(hasDecimal, All2(Within(), IsUnit(UnitAt(Ref(body), Ref(i)), '.'))),
      If(Ref(hasDecimal), Increment(i)),
      Declare(start, Ref(i)),
      While(All2(Within(), Digit(UnitAt(Ref(body), Ref(i)))), Increment(i)),
      Declare(frac, Substring(Ref(body), Ref(start), Minus(Ref(i), Ref(start)))),
      Return(Call(Layout, _str, Ref(fields), Ref(fill), Ref(signChar), Text(""), Ref(digits), Ref(hasDecimal), Ref(frac), Substring(Ref(body), Ref(i)))));
  }

  #endregion

  #region The layout of a number

  /// <summary>
  /// <c>(i32[] fields, str fill, i32 sign, str prefix, str digits, bool decimal, str frac, str remainder) → str</c>:
  /// <c>calc_number_widths</c> and <c>fill_number</c>, the sign, the prefix, the padding and the grouped digits.
  /// </summary>
  private static IrFunction BuildLayout() {
    var (fields, fill, signChar, prefix, digits, hasDecimal, frac, remainder) = (Local("fields", _fields), Local("fill", _str), Local("signChar", _i32), Local("prefix", _str),
      Local("digits", _str), Local("hasDecimal", _bool), Local("frac", _str), Local("remainder", _str));
    var (sign, thousands, separator, size, fracSeparator, groupedFrac, nonDigit, minWidth, grouped, padding, left, middle, right, align) = (Local("sign", _str),
      Local("thousands", _i32), Local("separator", _str), Local("size", _i32), Local("fracSeparator", _str), Local("groupedFrac", _str), Local("nonDigit", _i32),
      Local("minWidth", _i32), Local("grouped", _str), Local("padding", _i32), Local("left", _i32), Local("middle", _i32), Local("right", _i32), Local("align", _i32));
    var signField = Field(fields, FieldSign);
    return Function(Layout, _str, [fields, fill, signChar, prefix, digits, hasDecimal, frac, remainder],
      Declare(sign, Choose(Equal(Ref(signChar), Unit('-')), Text("-"), Choose(IsUnit(signField, '+'), Text("+"), Choose(IsUnit(signField, ' '), Text(" "), Text(""))))),
      Declare(thousands, Field(fields, FieldThousands)),
      Declare(separator, Choose(Equal(Ref(thousands), Int32(0)), Text(""), Choose(Equal(Ref(thousands), Unit(',')), Text(","), Text("_")))),
      Declare(size, Choose(Equal(Ref(thousands), Int32(0)), Int32(0), Choose(Equal(Ref(thousands), Int32(UnderFour)), Int32(4), Int32(3)))),
      Declare(fracSeparator, Choose(Equal(Field(fields, FieldFraction), Int32(0)), Text(""), Choose(IsUnit(Field(fields, FieldFraction), ','), Text(","), Text("_")))),
      Declare(groupedFrac, Choose(Equal(Length(Ref(frac)), Int32(0)), Text(""),
        Call(Group, _str, Ref(frac), Ref(fracSeparator), Choose(Equal(Field(fields, FieldFraction), Int32(0)), Int32(0), Int32(3)), Length(Ref(frac)), Bool(true)))),
      Declare(nonDigit, Plus(Plus(Plus(Length(Ref(sign)), Length(Ref(prefix))), Choose(Ref(hasDecimal), Int32(1), Int32(0))), Plus(Length(Ref(frac)), Call(Points, _i32, Ref(remainder))))),
      Declare(align, Field(fields, FieldAlign)),
      Declare(minWidth, Choose(All2(Intrinsic(IrIntrinsicOp.StrEquals, _bool, Ref(fill), Text("0")), IsUnit(Ref(align), '=')),
        Plus(Minus(Field(fields, FieldWidth), Ref(nonDigit)), Minus(Length(Ref(frac)), Length(Ref(groupedFrac)))), Int32(0))),
      Declare(grouped, Choose(Equal(Length(Ref(digits)), Int32(0)), Text(""), Call(Group, _str, Ref(digits), Ref(separator), Ref(size), Ref(minWidth), Bool(false)))),
      Declare(padding, Minus(Field(fields, FieldWidth), Plus(Ref(nonDigit), Minus(Plus(Length(Ref(grouped)), Length(Ref(groupedFrac))), Length(Ref(frac)))))),
      Declare(left, Int32(0)),
      Declare(middle, Int32(0)),
      Declare(right, Int32(0)),
      If(Binary(IrBinaryOp.Greater, Ref(padding), Int32(0)),
        If(IsUnit(Ref(align), '<'), Assign(right, Ref(padding))),
        If(IsUnit(Ref(align), '^'), Assign(left, Binary(IrBinaryOp.Divide, Ref(padding), Int32(2))), Assign(right, Minus(Ref(padding), Ref(left)))),
        If(IsUnit(Ref(align), '='), Assign(middle, Ref(padding))),
        If(IsUnit(Ref(align), '>'), Assign(left, Ref(padding)))),
      Return(Cat(Call(Repeated, _str, Ref(fill), Ref(left)), Ref(sign), Ref(prefix), Call(Repeated, _str, Ref(fill), Ref(middle)), Ref(grouped),
        Choose(Ref(hasDecimal), Text("."), Text("")), Ref(groupedFrac), Ref(remainder), Call(Repeated, _str, Ref(fill), Ref(right)))));
  }

  /// <summary>
  /// <c>(str digits, str separator, i32 size, i32 minWidth, bool forward) → str</c>:
  /// <c>_PyUnicode_InsertThousandsGrouping</c>, the digits in groups of the size (none for 0) from the
  /// right, or from the left after a decimal point, padded with zeros on the left to the minimum width.
  /// </summary>
  private static IrFunction BuildGroup() {
    var (digits, separator, size, minWidth, forward) = (Local("digits", _str), Local("separator", _str), Local("size", _i32), Local("minWidth", _i32), Local("forward", _bool));
    var (remaining, r, useSeparator, length, zeros, chars, done) = (Local("remaining", _i32), Local("r", _str), Local("useSeparator", _bool), Local("length", _i32),
      Local("zeros", _i32), Local("chars", _i32), Local("done", _bool));
    IrExpr Min(IrExpr left, IrExpr right) => Choose(Less(left, right), left, right);
    IrStmt[] Piece() => [
      Assign(zeros, Max(Int32(0), Minus(Ref(length), Ref(remaining)))),
      Assign(chars, Max(Int32(0), Min(Ref(remaining), Ref(length)))),
      IfElse(Ref(forward), [
        Assign(r, Cat(Ref(r), Choose(Ref(useSeparator), Ref(separator), Text("")),
          Substring(Ref(digits), Minus(Length(Ref(digits)), Ref(remaining)), Ref(chars)), Zeros(Ref(zeros))))
      ], [
        Assign(r, Cat(Zeros(Ref(zeros)), Substring(Ref(digits), Minus(Ref(remaining), Ref(chars)), Ref(chars)), Choose(Ref(useSeparator), Ref(separator), Text("")), Ref(r)))
      ])
    ];
    return Function(Group, _str, [digits, separator, size, minWidth, forward],
      Assign(minWidth, Max(Int32(0), Ref(minWidth))),
      Declare(remaining, Length(Ref(digits))),
      Declare(r, Text("")),
      Declare(useSeparator, Bool(false)),
      Declare(length, Int32(0)),
      Declare(zeros, Int32(0)),
      Declare(chars, Int32(0)),
      Declare(done, Bool(false)),
      If(Binary(IrBinaryOp.Greater, Ref(size), Int32(0)),
        While(Not(Ref(done)),
          Assign(length, Min(Ref(size), Max(Max(Ref(remaining), Ref(minWidth)), Int32(1)))),
          Block(Piece()),
          Assign(useSeparator, Bool(true)),
          Assign(remaining, Minus(Ref(remaining), Ref(chars))),
          Assign(minWidth, Minus(Ref(minWidth), Ref(length))),
          IfElse(All2(Binary(IrBinaryOp.LessOrEqual, Ref(remaining), Int32(0)), Binary(IrBinaryOp.LessOrEqual, Ref(minWidth), Int32(0))), [Assign(done, Bool(true))], [
            Assign(minWidth, Minus(Ref(minWidth), Length(Ref(separator))))
          ]))),
      If(Not(Ref(done)),
        Assign(length, Max(Max(Ref(remaining), Ref(minWidth)), Int32(1))),
        Block(Piece())),
      Return(Ref(r)));
  }

  #endregion

  /// <summary><c>format(v, spec)</c> of a value of several types: by its kind; <c>None</c> and a sequence take the empty spec alone, as <c>object.__format__</c> does.</summary>
  private static IrFunction BuildFormatValue() {
    var (v, spec, k) = (Local("v", _variant), Local("spec", _str), Local("k", _i32));
    return Function(FormatValue, _str, [v, spec],
      Declare(k, KindOf(v)),
      If(Ir.Equal(Ref(k), Int32(KindBool)), Return(Call(FormatBool, _str, Payload(v, IrVariantTag.Bool), Ref(spec)))),
      If(Ir.Equal(Ref(k), Int32(KindInt)), Return(Call(FormatInt, _str, IntOfValue(v), Ref(spec), Text("int")))),
      If(Ir.Equal(Ref(k), Int32(KindFloat)), Return(Call(FormatFloat, _str, Payload(v, IrVariantTag.F64), Ref(spec)))),
      If(Ir.Equal(Ref(k), Int32(KindStr)), Return(Call(FormatStr, _str, Payload(v, IrVariantTag.String), Ref(spec)))),
      If(Unequal(Length(Ref(spec)), Int32(0)), TypeError(Text("unsupported format string passed to "), NameOf(v), Text(".__format__"))),
      Return(Call(Str, _str, Ref(v))));
  }

}
