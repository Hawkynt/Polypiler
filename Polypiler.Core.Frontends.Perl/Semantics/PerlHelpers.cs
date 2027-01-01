using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Semantics;

/// <summary>
/// The runtime of Perl's scalars (#1595): Perl's operators as functions of the IR over <c>variant</c>,
/// written in the IR's three operations on it (the tag, the payload of a tag, a value of a tag). A
/// scalar is <c>undef</c> (<see cref="IrVariantTag.Undefined"/>), an integer, perl's IV
/// (<see cref="IrVariantTag.I64"/>, an <see cref="IrVariantTag.I32"/> read as one), a binary64, perl's
/// NV (<see cref="IrVariantTag.F64"/>), a string (<see cref="IrVariantTag.String"/>), the result of a
/// comparison (<see cref="IrVariantTag.Bool"/>: <c>1</c> or the empty string, 1 or 0) or a reference: to
/// an array (<see cref="IrVariantTag.Sequence"/>), a hash (<see cref="IrVariantTag.Map"/>) or code
/// (<see cref="IrVariantTag.Function"/>).
/// <para>
/// What the helpers follow: perlop and perldata, and perl 5.42 as the oracle where they leave a rule
/// open (rung 2: perl's <c>sv.c</c>, <c>numeric.c</c> and <c>pp.c</c> are read for the rules only).
/// A string's number is its longest numeric prefix after white space: an integer of decimal digits
/// is an IV (a UV, the variant's unsigned 64-bit integer, above the IVs), any other number an NV, an exponent's integer below 2^53 an IV again; <c>inf</c>,
/// <c>infinity</c> and <c>nan</c> in any case are the infinities and the NaN. An operator tries the
/// integers first wherever perl's <c>PERL_PRESERVE_IVUV</c> does: an operand is an integer when it is
/// an IV, a comparison's result, a string of an integer or an NV that is integral and below 2^53 in
/// magnitude, or a UV; the result is an IV where it fits, a UV where it is positive and fits 64 bits,
/// and an NV where it does not. An NV is written with
/// 15 significant digits (<c>%.15g</c>), <c>Inf</c>, <c>-Inf</c>, <c>NaN</c>, and both zeros as
/// <c>0</c>. Warnings are not modelled.
/// </para>
/// <para>
/// One value has no element of the table and is refused with an <c>InvalidCastException</c>: a
/// reference converted to a number or a string, whose text is its address. A division and a remainder by zero
/// die with perl's messages.
/// </para>
/// </summary>
public static partial class PerlHelpers {

  /// <summary>The prefix of every helper's name.</summary>
  public const string Prefix = "PlyPl";

  /// <summary><c>(i32 code, variant, variant) → variant</c>: <c>+ - * / % **</c> by the codes 0 to 5.</summary>
  public const string Arithmetic = "PlyPlArith";

  /// <summary><c>variant → variant</c>: the unary <c>-</c>, a string's sign turned where it is no number.</summary>
  public const string Negate = "PlyPlNeg";

  /// <summary><c>(variant, variant) → str</c>: <c>.</c>.</summary>
  public const string Concatenate = "PlyPlConcat";

  /// <summary><c>(i32 code, variant, variant) → bool</c>: <c>== != &lt; &lt;= &gt; &gt;=</c> by the codes 0 to 5.</summary>
  public const string NumericCompare = "PlyPlNumCmp";

  /// <summary><c>(variant, variant) → variant</c>: <c>&lt;=&gt;</c>, an IV of -1, 0 or 1, or <c>undef</c> for a NaN.</summary>
  public const string Spaceship = "PlyPlNcmp";

  /// <summary><c>(i32 code, variant, variant) → bool</c>: <c>eq ne lt le gt ge</c> by the codes 0 to 5.</summary>
  public const string StringCompare = "PlyPlStrCmp";

  /// <summary><c>(variant, variant) → i64</c>: <c>cmp</c>.</summary>
  public const string Cmp = "PlyPlCmp";

  /// <summary><c>variant → bool</c>: a value as a condition.</summary>
  public const string Truthy = "PlyPlTruthy";

  /// <summary><c>variant → bool</c>: <c>defined</c>.</summary>
  public const string Defined = "PlyPlDefined";

  /// <summary><c>variant → str</c>: <c>ref</c>.</summary>
  public const string Ref = "PlyPlRef";

  /// <summary><c>variant → variant</c>: a value's number, an IV where perl takes the integer and an NV otherwise.</summary>
  public const string ToNumber = "PlyPlNum";

  /// <summary><c>variant → str</c>: a value's text.</summary>
  public new const string ToString = "PlyPlStr";

  /// <summary><c>str → variant</c>: a string's number.</summary>
  public const string Numify = "PlyPlNumify";

  /// <summary><c>str → bool</c>: perl's <c>looks_like_number</c>.</summary>
  public const string LooksLikeNumber = "PlyPlLooksNum";

  /// <summary><c>f64 → str</c>: an NV's text.</summary>
  public const string NumberText = "PlyPlNvText";

  /// <summary><c>variant → f64</c>: the NV of an IV or an NV.</summary>
  public const string NumberValue = "PlyPlNv";

  /// <summary><c>variant → variant</c>: <c>++</c>, perl's magic increment of a string of letters then digits, one added to anything else.</summary>
  public const string AutoIncrement = "PlyPlInc";

  /// <summary><c>variant → i64</c>: a value's IV, as perl's <c>SvIV</c> takes it where an integer is wanted.</summary>
  public const string IntegerValue = "PlyPlIv";

  /// <summary><c>(variant, variant) → variant</c>: <c>+</c> of two numbers.</summary>
  public const string Add = "PlyPlAdd";

  /// <summary><c>(variant, variant) → variant</c>: <c>-</c> of two numbers.</summary>
  public const string Subtract = "PlyPlSub";

  /// <summary><c>(variant, variant) → variant</c>: <c>*</c> of two numbers.</summary>
  public const string Multiply = "PlyPlMul";

  /// <summary><c>(variant, variant) → variant</c>: <c>/</c> of two numbers.</summary>
  public const string Divide = "PlyPlDiv";

  /// <summary><c>(variant, variant) → variant</c>: <c>%</c> of two numbers.</summary>
  public const string Modulo = "PlyPlMod";

  /// <summary><c>(variant, variant) → variant</c>: <c>**</c> of two numbers.</summary>
  public const string Power = "PlyPlPow";

  /// <summary>The message of the <c>InvalidCastException</c> a value of no element of the table raises.</summary>
  public const string RefusedMessage = "the value has no element of Perl's semantics table (a reference converted)";

  /// <summary>The message perl dies with on a division by zero.</summary>
  public const string DivisionByZero = "Illegal division by zero";

  /// <summary>The message perl dies with on a remainder by zero.</summary>
  public const string ModulusByZero = "Illegal modulus zero";

  private static readonly Lazy<IReadOnlyDictionary<string, IrFunction>> _all = new(Build);

  /// <summary>Every helper by its name.</summary>
  public static IReadOnlyDictionary<string, IrFunction> All => _all.Value;

  /// <summary>Whether a function is one of the helpers.</summary>
  /// <param name="function">The name of the function.</param>
  public static bool IsHelper(string function) {
    ArgumentNullException.ThrowIfNull(function);
    return All.ContainsKey(function);
  }

  /// <summary>The helpers a module needs for the ones it calls: those and every helper they call, in the order of their names.</summary>
  /// <param name="called">The names of the helpers called; other names are ignored.</param>
  /// <returns>The functions.</returns>
  public static IReadOnlyList<IrFunction> Closure(IEnumerable<string> called) {
    ArgumentNullException.ThrowIfNull(called);
    var needed = new SortedSet<string>(StringComparer.Ordinal);
    var work = new Stack<string>(called.Where(All.ContainsKey));
    while (work.Count > 0) {
      var name = work.Pop();
      if (!needed.Add(name))
        continue;
      foreach (var call in IrTree.Nodes(All[name].Body).OfType<IrCall>())
        if (All.ContainsKey(call.Function))
          work.Push(call.Function);
    }

    return [.. needed.Select(name => All[name])];
  }

  #region The vocabulary

  private const double Exact = 9007199254740992.0;

  private static IrLocal Local(string name, IrType type) => new(name, type);

  private static IrLocalRef Use(IrLocal local) => new(local);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrConst I64(long value) => new(IrType.I64, value);

  private static IrConst U64(ulong value) => new(IrType.U64, unchecked((long)value));

  private static IrConst F64(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrConst Bool(bool value) => new(IrType.Bool, value ? 1 : 0);

  private static IrStrConst Text(string value) => new(value);

  private static IrExpr TagOf(IrExpr value) => new IrVariantTagOf(value);

  private static IrExpr Is(IrLocal tag, IrVariantTag expected) => Eq(Use(tag), I32((int)expected));

  private static IrExpr Any(params IrExpr[] terms) => terms.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));

  private static IrExpr Both(params IrExpr[] terms) => terms.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right));

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  private static IrExpr Eq(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Equal, left, right);

  private static IrExpr Ne(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.NotEqual, left, right);

  private static IrExpr Lt(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Less, left, right);

  private static IrExpr Le(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.LessOrEqual, left, right);

  private static IrExpr Gt(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Greater, left, right);

  private static IrExpr Ge(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.GreaterOrEqual, left, right);

  private static IrExpr Plus(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);

  private static IrExpr Minus(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Subtract, left, right);

  private static IrExpr Times(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Multiply, left, right);

  private static IrExpr Over(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Divide, left, right);

  private static IrExpr Rem(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Remainder, left, right);

  private static IrExpr BitAnd(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.And, left, right);

  private static IrExpr Neg(IrExpr value) => new IrUnary(IrUnaryOp.Negate, value);

  private static IrExpr Payload(IrLocal value, IrVariantTag tag) => new IrVariantValue(Use(value), tag) { IsTested = true };

  private static IrExpr Box(IrVariantTag tag, IrExpr? payload) => new IrVariantOf(tag, payload);

  private static IrExpr Iv(IrExpr value) => Box(IrVariantTag.I64, value);

  private static IrExpr Nv(IrExpr value) => Box(IrVariantTag.F64, value);

  private static IrExpr Call(string function, IrType type, params IrExpr[] arguments) => new IrCall(function, type, arguments);

  private static IrExpr Real(IrExpr value) => new IrConvert(IrType.F64, value, IrConversion.Wrap);

  private static IrExpr Unsigned(IrExpr value) => new IrConvert(IrType.U64, value, IrConversion.Wrap);

  private static IrExpr Signed(IrExpr value) => new IrConvert(IrType.I64, value, IrConversion.Wrap);

  /// <summary>An integral <c>f64</c> as an integer type, the value truncated towards zero.</summary>
  private static IrExpr Truncated(IrType type, IrExpr value) => new IrConvert(type, value, IrConversion.Saturate);

  private static IrExpr Intrinsic(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new IrIntrinsic(op, type, arguments);

  private static IrExpr CodeUnit(IrLocal text, IrExpr index) => new IrConvert(IrType.I32, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Use(text), index), IrConversion.Wrap);

  private static IrExpr Length(IrExpr text) => Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, text);

  private static IrExpr Concat(IrExpr left, IrExpr right) => Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, left, right);

  private static IrExpr Substring(IrExpr text, IrExpr start, IrExpr length) => Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, text, start, length);

  private static IrStmt If(IrExpr condition, params IrStmt[] then) => new IrIf(condition, new IrBlock(then), null);

  private static IrStmt While(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, new IrBlock(body));

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrStmt Declare(IrLocal local, IrExpr value) => new IrDeclare(local, value);

  private static IrStmt Assign(IrLocal local, IrExpr value) => new IrAssign(local, value);

  private static IrStmt Increment(IrLocal local) => Assign(local, Plus(Use(local), I32(1)));

  private static IrStmt Throw(IrClassType type, string message)
    => new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 1), [Text(message)]));

  /// <summary>Refuses a value of no element of the table: an <c>InvalidCastException</c>.</summary>
  private static IrStmt Refuse() => Throw(IrExceptionClass.InvalidCastException, RefusedMessage);

  /// <summary>Whether a tag is a reference's.</summary>
  private static IrExpr IsReference(IrLocal tag) => Any(Is(tag, IrVariantTag.Sequence), Is(tag, IrVariantTag.Map), Is(tag, IrVariantTag.Function), Is(tag, IrVariantTag.Object));

  /// <summary>Whether a code unit is perl's white space: space, tab, line feed, vertical tab, form feed, carriage return.</summary>
  private static IrExpr IsSpace(IrExpr unit) => Any(Eq(unit, I32(' ')), Both(Ge(unit, I32('\t')), Le(unit, I32('\r'))));

  private static IrExpr IsDigit(IrExpr unit) => Both(Ge(unit, I32('0')), Le(unit, I32('9')));

  /// <summary>The magnitude of an <c>i64</c> as a <c>u64</c>, of the smallest value 2^63.</summary>
  private static IrExpr Magnitude(IrExpr value) => new IrConditional(Lt(value, I64(0)), Minus(U64(0), Unsigned(value)), Unsigned(value));

  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) {
    var locals = new List<IrLocal>();
    foreach (var statement in Statements(body))
      if (statement is IrDeclare declare && !locals.Contains(declare.Local))
        locals.Add(declare.Local);
    return new(name, false, result, parameters, locals, new IrBlock(body));
  }

  /// <summary>The statements of a body, those of nested blocks included, in pre-order.</summary>
  private static IEnumerable<IrStmt> Statements(IEnumerable<IrStmt> statements)
    => statements.SelectMany(statement => Statements(IrTree.Blocks(statement).SelectMany(block => block.Statements)).Prepend(statement));

  #endregion

  private static IReadOnlyDictionary<string, IrFunction> Build() {
    IrFunction[] functions = [
      BuildLooksLikeNumber(), BuildNumify(), BuildToNumber(), BuildNumberValue(), BuildIntegerValue(), BuildNumberText(), BuildToString(),
      BuildTruthy(), BuildDefined(), BuildRef(), BuildAdd(), BuildSubtract(), BuildMultiply(), BuildDivide(), BuildModulo(),
      BuildPower(), BuildArithmetic(), BuildIncrement(), BuildNegate(), BuildConcatenate(), BuildNumericCompare(), BuildSpaceship(),
      BuildStringCompare(), BuildCmp(), .. BuildFormatting(), .. BuildNumberTheory()
    ];
    return functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
  }

  /// <summary>
  /// The scan of a string's number (perl's <c>grok_number</c>): white space, a sign, then <c>inf</c>,
  /// <c>nan</c> or decimal digits with a fraction and an exponent, then white space. Leaves the
  /// position after the number in <paramref name="at"/>, the start of the sign in <paramref name="start"/>,
  /// the end of the number's text in <paramref name="end"/> and, for a helper that reads them, whether a
  /// point and an exponent stood in it in <paramref name="point"/> and <paramref name="exponent"/> (a local
  /// that is set and never read is a warning in C#, #1921); returns at once with the statements of
  /// <paramref name="infinite"/> for an infinity or a NaN.
  /// </summary>
  private static IEnumerable<IrStmt> Scan(IrLocal s, IrLocal n, IrLocal at, IrLocal start, IrLocal end, IrLocal digits, (IrLocal Point, IrLocal Exponent)? flags, Func<IrExpr, IrExpr, IrStmt[]> infinite) {
    var negative = Local("negative", IrType.Bool);
    var mark = Local("mark", IrType.I32);
    var j = Local("j", IrType.I32);
    IrExpr Unit(IrExpr index) => CodeUnit(s, index);
    IrExpr Folded(IrExpr index) => new IrBinary(IrBinaryOp.Or, Unit(index), I32(0x20));
    yield return Declare(n, Length(Use(s)));
    yield return Declare(at, I32(0));
    yield return While(Both(Lt(Use(at), Use(n)), IsSpace(Unit(Use(at)))), Increment(at));
    yield return Declare(start, Use(at));
    yield return Declare(negative, Bool(false));
    yield return If(Both(Lt(Use(at), Use(n)), Any(Eq(Unit(Use(at)), I32('-')), Eq(Unit(Use(at)), I32('+')))),
      Assign(negative, Eq(Unit(Use(at)), I32('-'))), Increment(at));
    yield return If(Word(s, n, at, "inf"), [.. infinite(Use(negative), F64(double.PositiveInfinity))]);
    yield return If(Word(s, n, at, "nan"), [.. infinite(Use(negative), F64(double.NaN))]);
    yield return Declare(mark, Use(at));
    yield return While(Both(Lt(Use(at), Use(n)), IsDigit(Unit(Use(at)))), Increment(at));
    yield return Declare(digits, Minus(Use(at), Use(mark)));
    IrStmt[] Set(Func<(IrLocal Point, IrLocal Exponent), IrLocal> flag) => flags is { } both ? [Assign(flag(both), Bool(true))] : [];
    if (flags is { } declared)
      yield return Declare(declared.Point, Bool(false));
    yield return If(Both(Lt(Use(at), Use(n)), Eq(Unit(Use(at)), I32('.'))), [
      .. Set(both => both.Point), Increment(at), Assign(mark, Use(at)),
      While(Both(Lt(Use(at), Use(n)), IsDigit(Unit(Use(at)))), Increment(at)),
      Assign(digits, Plus(Use(digits), Minus(Use(at), Use(mark))))]);
    if (flags is { } declaredToo)
      yield return Declare(declaredToo.Exponent, Bool(false));
    yield return Declare(j, Plus(Use(at), I32(1)));
    yield return If(Both(Gt(Use(digits), I32(0)), Lt(Use(at), Use(n)), Eq(Folded(Use(at)), I32('e'))),
      If(Both(Lt(Use(j), Use(n)), Any(Eq(Unit(Use(j)), I32('-')), Eq(Unit(Use(j)), I32('+')))), Increment(j)),
      If(Both(Lt(Use(j), Use(n)), IsDigit(Unit(Use(j)))), [
        .. Set(both => both.Exponent),
        While(Both(Lt(Use(j), Use(n)), IsDigit(Unit(Use(j)))), Increment(j)),
        Assign(at, Use(j))]));
    yield return Declare(end, Use(at));
    yield return While(Both(Lt(Use(at), Use(n)), IsSpace(Unit(Use(at)))), Increment(at));
  }

  /// <summary>Whether a word stands at a position of a string, its letters in either case.</summary>
  private static IrExpr Word(IrLocal s, IrLocal n, IrLocal at, string word)
    => Both([Le(Plus(Use(at), I32(word.Length)), Use(n)), .. word.Select((c, k) => Eq(new IrBinary(IrBinaryOp.Or, CodeUnit(s, Plus(Use(at), I32(k))), I32(0x20)), I32(c)))]);

  /// <summary>
  /// <c>looks_like_number</c>: the whole string a number between white space - an infinity or a NaN
  /// followed by nothing else, or decimal digits.
  /// </summary>
  private static IrFunction BuildLooksLikeNumber() {
    var s = Local("s", IrType.String);
    var (n, at, start, end, digits) = (Local("n", IrType.I32), Local("at", IrType.I32), Local("start", IrType.I32), Local("end", IrType.I32), Local("digits", IrType.I32));
    var k = Local("k", IrType.I32);
    IrStmt[] Infinite(IrExpr negative, IrExpr value) => [
      // The word's letters, then white space only: "inf", "infinity", "nan".
      Assign(at, Plus(Use(at), I32(3))),
      If(Word(s, n, at, "inity"), Assign(at, Plus(Use(at), I32(5)))),
      Declare(k, Use(at)),
      While(Both(Lt(Use(k), Use(n)), IsSpace(CodeUnit(s, Use(k)))), Increment(k)),
      Return(Eq(Use(k), Use(n)))
    ];
    return Function(LooksLikeNumber, IrType.Bool, [s], [
      .. Scan(s, n, at, start, end, digits, null, Infinite),
      Return(Both(Gt(Use(digits), I32(0)), Eq(Use(at), Use(n))))
    ]);
  }

  /// <summary>
  /// A string's number: an infinity or a NaN for <c>inf</c> or <c>nan</c> after the sign, whatever
  /// follows; an IV for a whole string of decimal digits that fits, a UV above the IVs; an NV of the longest
  /// numeric prefix otherwise, 0 without one - an IV again for a whole string with an exponent whose
  /// value is an integer below 2^53, as perl takes it.
  /// </summary>
  private static IrFunction BuildNumify() {
    var s = Local("s", IrType.String);
    var (n, at, start, end, digits, point, exponent) = (Local("n", IrType.I32), Local("at", IrType.I32), Local("start", IrType.I32), Local("end", IrType.I32), Local("digits", IrType.I32), Local("point", IrType.Bool), Local("exponent", IrType.Bool));
    var value = Local("value", IrType.U64);
    var overflow = Local("overflow", IrType.Bool);
    var unit = Local("d", IrType.U64);
    var i = Local("i", IrType.I32);
    var x = Local("x", IrType.F64);
    var whole = Local("whole", IrType.Bool);
    IrStmt[] Infinite(IrExpr negative, IrExpr infinity) => [Return(Nv(new IrConditional(negative, Neg(infinity), infinity)))];
    return Function(Numify, IrType.Variant, [s], [
      .. Scan(s, n, at, start, end, digits, (point, exponent), Infinite),
      If(Eq(Use(digits), I32(0)), Return(Nv(F64(0)))),
      Declare(whole, Eq(Use(at), Use(n))),
      If(Both(Use(whole), Not(Use(point)), Not(Use(exponent))), [
        // An integer: the digits, with perl's UV overflow at 2^64.
        Declare(value, U64(0)),
        Declare(overflow, Bool(false)),
        Declare(i, new IrConditional(Eq(Use(end), Plus(Use(start), Use(digits))), Use(start), Plus(Use(start), I32(1)))),
        While(Lt(Use(i), Use(end)),
          Declare(unit, new IrConvert(IrType.U64, Minus(CodeUnit(s, Use(i)), I32('0')), IrConversion.Wrap)),
          If(Gt(Use(value), Over(Minus(U64(ulong.MaxValue), Use(unit)), U64(10))), Assign(overflow, Bool(true))),
          Assign(value, Plus(Times(Use(value), U64(10)), Use(unit))),
          Increment(i)),
        If(Not(Use(overflow)), [
          If(Ne(Use(end), Plus(Use(start), Use(digits))), [
            If(Eq(CodeUnit(s, Use(start)), I32('-')), [
              If(Le(Use(value), U64(1UL << 63)), Return(Iv(Signed(Minus(U64(0), Use(value)))))),
              Return(Nv(Neg(Real(Use(value)))))
            ])
          ]),
          .. Positive(value)
        ])
      ]),
      Declare(x, Intrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, Substring(Use(s), Use(start), Minus(Use(end), Use(start))))),
      If(Both(Use(whole), Use(exponent), Intrinsic(IrIntrinsicOp.IsInteger, IrType.Bool, Use(x)), Lt(Intrinsic(IrIntrinsicOp.Abs, IrType.F64, Use(x)), F64(Exact))),
        Return(Iv(Truncated(IrType.I64, Use(x))))),
      Return(Nv(Use(x)))
    ]);
  }

  /// <summary>
  /// A value's number as perl's arithmetic takes it: <c>undef</c> an NV 0, a comparison's result an
  /// IV 1 or 0, an IV or a UV itself, an NV an IV where it is integral and below 2^53 in magnitude, a string
  /// its number; a reference refused.
  /// </summary>
  private static IrFunction BuildToNumber() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    var x = Local("x", IrType.F64);
    return Function(ToNumber, IrType.Variant, [v],
      Declare(t, TagOf(Use(v))),
      If(Any(Is(t, IrVariantTag.I64), Is(t, IrVariantTag.U64)), Return(Use(v))),
      If(Is(t, IrVariantTag.I32), Return(Iv(new IrConvert(IrType.I64, Payload(v, IrVariantTag.I32), IrConversion.Wrap)))),
      If(Is(t, IrVariantTag.F64),
        Declare(x, Payload(v, IrVariantTag.F64)),
        If(Both(Intrinsic(IrIntrinsicOp.IsInteger, IrType.Bool, Use(x)), Lt(Intrinsic(IrIntrinsicOp.Abs, IrType.F64, Use(x)), F64(Exact))), Return(Iv(Truncated(IrType.I64, Use(x))))),
        Return(Use(v))),
      If(Is(t, IrVariantTag.String), Return(Call(Numify, IrType.Variant, Payload(v, IrVariantTag.String)))),
      If(Is(t, IrVariantTag.Bool), Return(Iv(new IrConditional(Payload(v, IrVariantTag.Bool), I64(1), I64(0))))),
      If(Is(t, IrVariantTag.Undefined), Return(Nv(F64(0)))),
      Refuse());
  }

  /// <summary>
  /// A value's NV: an NV itself - a negative zero too, which the IV it is taken as loses - an IV or a
  /// UV converted, any other value's number converted.
  /// </summary>
  private static IrFunction BuildNumberValue() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(NumberValue, IrType.F64, [v],
      Declare(t, TagOf(Use(v))),
      If(Is(t, IrVariantTag.F64), Return(Payload(v, IrVariantTag.F64))),
      If(Is(t, IrVariantTag.I64), Return(Real(Payload(v, IrVariantTag.I64)))),
      If(Is(t, IrVariantTag.U64), Return(Real(Payload(v, IrVariantTag.U64)))),
      Return(Call(NumberValue, IrType.F64, Call(ToNumber, IrType.Variant, Use(v)))));
  }

  /// <summary>
  /// A value's IV, where perl wants an integer (an index, a count, a code point, a typed parameter), as
  /// sv.c's <c>sv_2iv_flags</c> takes it: the IV of its number, a UV's bits, an NV truncated towards zero
  /// - one below the IVs <c>IV_MIN</c>, one above them the bits of its UV, held at <c>UV_MAX</c>, so
  /// <c>1e30</c> is -1 - and a NaN 0.
  /// </summary>
  private static IrFunction BuildIntegerValue() {
    var v = Local("v", IrType.Variant);
    var number = Local("number", IrType.Variant);
    var t = Local("t", IrType.I32);
    var x = Local("x", IrType.F64);
    return Function(IntegerValue, IrType.I64, [v],
      Declare(number, Call(ToNumber, IrType.Variant, Use(v))),
      Declare(t, TagOf(Use(number))),
      If(Is(t, IrVariantTag.I64), Return(Payload(number, IrVariantTag.I64))),
      If(Is(t, IrVariantTag.U64), Return(Signed(Payload(number, IrVariantTag.U64)))),
      Declare(x, Payload(number, IrVariantTag.F64)),
      If(Ne(Use(x), Use(x)), Return(I64(0))),
      If(Ge(Use(x), F64(9223372036854775808.0)), Return(Signed(Truncated(IrType.U64, Use(x))))),
      Return(Truncated(IrType.I64, Use(x))));
  }

  /// <summary>
  /// An NV's text: <c>%.15g</c>, <c>Inf</c>, <c>-Inf</c> and <c>NaN</c>, both zeros <c>0</c>.
  /// <c>FormatVisualBasic</c> gives the same 15 digits, rounded alike, but lays them out by oleaut32's
  /// rule, so the two forms are turned around where C's <c>%g</c> differs: an exponent from -1 to -4
  /// is written fixed, and a fixed form below 1E-04 in the exponent form.
  /// </summary>
  private static IrFunction BuildNumberText() {
    var x = Local("x", IrType.F64);
    var magnitude = Local("magnitude", IrType.F64);
    var sign = Local("sign", IrType.String);
    var s = Local("s", IrType.String);
    var at = Local("at", IrType.I32);
    var k = Local("k", IrType.I32);
    var d = Local("d", IrType.String);
    IrExpr Sub(IrLocal text, IrExpr start) => Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, Use(text), start);
    IrExpr Digit(IrExpr value) => Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, new IrConvert(IrType.U16, new IrBinary(IrBinaryOp.Add, value, I32('0')), IrConversion.Wrap));
    IrExpr Plus(IrExpr left, int right) => new IrBinary(IrBinaryOp.Add, left, I32(right));
    return Function(NumberText, IrType.String, [x],
      If(Ne(Use(x), Use(x)), Return(Text("NaN"))),
      If(Eq(Use(x), F64(double.PositiveInfinity)), Return(Text("Inf"))),
      If(Eq(Use(x), F64(double.NegativeInfinity)), Return(Text("-Inf"))),
      If(Eq(Use(x), F64(0)), Return(Text("0"))),
      Declare(sign, Text("")),
      Declare(magnitude, Use(x)),
      If(Lt(Use(x), F64(0)), Assign(sign, Text("-")), Assign(magnitude, Neg(Use(x)))),
      Declare(s, NumberTextOperations.VisualBasic(Use(magnitude), '.')),
      Declare(at, Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Use(s), Text("E"))),
      If(Ge(Use(at), I32(0)),
        If(Intrinsic(IrIntrinsicOp.StrStartsWith, IrType.Bool, Sub(s, Plus(Use(at), 1)), Text("-0")),
          Declare(k, new IrBinary(IrBinaryOp.Subtract, CodeUnit(s, Plus(Use(at), 3)), I32('0'))),
          If(Le(Use(k), I32(4)),
            Return(Concat(Use(sign), Concat(Text("0."), Concat(Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, Text("0"), Plus(Use(k), -1)),
              Intrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, Use(s), I32(0), Use(at)), Text("."), Text("")))))))),
        Return(Concat(Use(sign), Intrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, Use(s), Text("E"), Text("e"))))),
      If(Intrinsic(IrIntrinsicOp.StrStartsWith, IrType.Bool, Use(s), Text("0.0000")),
        Declare(k, I32(6)),
        While(Eq(CodeUnit(s, Use(k)), I32('0')), Assign(k, Plus(Use(k), 1))),
        Declare(d, Sub(s, Use(k))),
        If(Gt(Length(Use(d)), I32(1)), Assign(d, Concat(Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, Use(d), I32(0), I32(1)), Concat(Text("."), Sub(d, I32(1)))))),
        If(Lt(Use(k), I32(11)), Return(Concat(Use(sign), Concat(Use(d), Concat(Text("e-0"), Digit(Plus(Use(k), -1))))))),
        Return(Concat(Use(sign), Concat(Use(d), Concat(Text("e-1"), Digit(Plus(Use(k), -11))))))),
      Return(Concat(Use(sign), Use(s))));
  }

  /// <summary>A value's text: <c>undef</c> and a false comparison empty, a true one <c>1</c>, an IV's or a UV's decimal digits, an NV's text, a string itself; a reference refused.</summary>
  private static IrFunction BuildToString() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(ToString, IrType.String, [v],
      Declare(t, TagOf(Use(v))),
      If(Is(t, IrVariantTag.String), Return(Payload(v, IrVariantTag.String))),
      If(Is(t, IrVariantTag.I64), Return(Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Payload(v, IrVariantTag.I64)))),
      If(Is(t, IrVariantTag.U64), Return(Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Payload(v, IrVariantTag.U64)))),
      If(Is(t, IrVariantTag.I32), Return(Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Payload(v, IrVariantTag.I32)))),
      If(Is(t, IrVariantTag.F64), Return(Call(NumberText, IrType.String, Payload(v, IrVariantTag.F64)))),
      If(Is(t, IrVariantTag.Bool), Return(new IrConditional(Payload(v, IrVariantTag.Bool), Text("1"), Text("")))),
      If(Is(t, IrVariantTag.Undefined), Return(Text(""))),
      Refuse());
  }

  /// <summary>A value as a condition: <c>undef</c>, 0, the empty string and <c>"0"</c> false, a NaN and every reference true.</summary>
  private static IrFunction BuildTruthy() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    var s = Local("s", IrType.String);
    return Function(Truthy, IrType.Bool, [v],
      Declare(t, TagOf(Use(v))),
      If(Is(t, IrVariantTag.Bool), Return(Payload(v, IrVariantTag.Bool))),
      If(Is(t, IrVariantTag.I64), Return(Ne(Payload(v, IrVariantTag.I64), I64(0)))),
      If(Is(t, IrVariantTag.U64), Return(Ne(Payload(v, IrVariantTag.U64), U64(0)))),
      If(Is(t, IrVariantTag.I32), Return(Ne(Payload(v, IrVariantTag.I32), I32(0)))),
      If(Is(t, IrVariantTag.F64), Return(Ne(Payload(v, IrVariantTag.F64), F64(0)))),
      If(Is(t, IrVariantTag.String),
        Declare(s, Payload(v, IrVariantTag.String)),
        Return(Not(Any(Eq(Length(Use(s)), I32(0)), Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, Use(s), Text("0")))))),
      Return(Not(Is(t, IrVariantTag.Undefined))));
  }

  /// <summary><c>defined</c>: every value but <c>undef</c>.</summary>
  private static IrFunction BuildDefined() {
    var v = Local("v", IrType.Variant);
    return Function(Defined, IrType.Bool, [v], Return(Ne(TagOf(Use(v)), I32((int)IrVariantTag.Undefined))));
  }

  /// <summary><c>ref</c>: <c>ARRAY</c>, <c>HASH</c> or <c>CODE</c> of a reference, the empty string of any other value; an object, whose class it would name, refused.</summary>
  private static IrFunction BuildRef() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(Ref, IrType.String, [v],
      Declare(t, TagOf(Use(v))),
      If(Is(t, IrVariantTag.Sequence), Return(Text("ARRAY"))),
      If(Is(t, IrVariantTag.Map), Return(Text("HASH"))),
      If(Is(t, IrVariantTag.Function), Return(Text("CODE"))),
      If(Is(t, IrVariantTag.Object), Refuse()),
      Return(Text("")));
  }

  /// <summary>The numbers of two operands, right first as perl takes them, and whether both are integers, IVs or UVs.</summary>
  private static IEnumerable<IrStmt> Numbers(IrLocal a, IrLocal b, IrLocal x, IrLocal y, IrLocal integers) {
    yield return Declare(y, Call(ToNumber, IrType.Variant, Use(b)));
    yield return Declare(x, Call(ToNumber, IrType.Variant, Use(a)));
    yield return Declare(integers, Both(IsInteger(x), IsInteger(y)));
  }

  /// <summary>Whether a number is an integer: an IV or a UV.</summary>
  private static IrExpr IsInteger(IrLocal number) => Any(Eq(TagOf(Use(number)), I32((int)IrVariantTag.I64)), Eq(TagOf(Use(number)), I32((int)IrVariantTag.U64)));

  /// <summary>Whether an integer is below zero: a negative IV.</summary>
  private static IrExpr Below(IrLocal number) => Both(Eq(TagOf(Use(number)), I32((int)IrVariantTag.I64)), Lt(Payload(number, IrVariantTag.I64), I64(0)));

  /// <summary>The magnitude of an integer as a <c>u64</c>: of an IV its absolute value, of the smallest 2^63; of a UV itself.</summary>
  private static IrExpr MagnitudeOf(IrLocal number)
    => new IrConditional(Eq(TagOf(Use(number)), I32((int)IrVariantTag.I64)), Magnitude(Payload(number, IrVariantTag.I64)), Payload(number, IrVariantTag.U64));

  /// <summary>Declares the sign and the magnitude of two integers.</summary>
  private static IEnumerable<IrStmt> Signs(IrLocal x, IrLocal y, IrLocal na, IrLocal ma, IrLocal nb, IrLocal mb) {
    yield return Declare(na, Below(x));
    yield return Declare(ma, MagnitudeOf(x));
    yield return Declare(nb, Below(y));
    yield return Declare(mb, MagnitudeOf(y));
  }

  private static IrExpr NumberOf(IrLocal number) => Call(NumberValue, IrType.F64, Use(number));

  /// <summary>A negative result of the magnitude of a <c>u64</c>: an IV down to the smallest, an NV below it.</summary>
  private static IrStmt[] Negative(IrLocal magnitude) => [
    If(Le(Use(magnitude), U64(1UL << 63)), Return(Iv(Signed(Minus(U64(0), Use(magnitude)))))),
    Return(Nv(Neg(Real(Use(magnitude)))))
  ];

  /// <summary>A result that is not negative, a <c>u64</c>: an IV up to the largest, a UV above it.</summary>
  private static IrStmt[] Positive(IrLocal magnitude) => [
    If(Le(Use(magnitude), U64(long.MaxValue)), Return(Iv(Signed(Use(magnitude))))),
    Return(Box(IrVariantTag.U64, Use(magnitude)))
  ];

  /// <summary>A result of a sign and a magnitude: positive or zero as <see cref="Positive"/>, negative as <see cref="Negative"/>.</summary>
  private static IrStmt[] Result(IrExpr negative, IrLocal magnitude) => [
    If(Both(negative, Ne(Use(magnitude), U64(0))), Negative(magnitude)),
    .. Positive(magnitude)
  ];

  /// <summary>
  /// <c>+</c> and <c>-</c>: the exact sum of two integers of the same sign where its magnitude fits 64
  /// bits, the exact difference of two of opposite signs, as an IV, a UV or an NV below the IVs; an NV
  /// sum of the NVs otherwise. The right operand's sign is turned for <c>-</c>.
  /// </summary>
  private static IrFunction BuildSum(string name, bool subtract) {
    var (a, b, x, y, integers) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("x", IrType.Variant), Local("y", IrType.Variant), Local("integers", IrType.Bool));
    var (na, ma, nb, mb, m) = (Local("na", IrType.Bool), Local("ma", IrType.U64), Local("nb", IrType.Bool), Local("mb", IrType.U64), Local("m", IrType.U64));
    var nv = subtract ? Minus(NumberOf(a), NumberOf(b)) : Plus(NumberOf(a), NumberOf(b));
    return Function(name, IrType.Variant, [a, b], [
      .. Numbers(a, b, x, y, integers),
      If(Use(integers), [
        .. Signs(x, y, na, ma, nb, mb),
        .. subtract ? [Assign(nb, Not(Use(nb)))] : Array.Empty<IrStmt>(),
        Declare(m, Plus(Use(ma), Use(mb))),
        If(Eq(Use(na), Use(nb)), If(Ge(Use(m), Use(ma)), Result(Use(na), m))),
        If(Ne(Use(na), Use(nb)), [
          If(Ge(Use(ma), Use(mb)), [Assign(m, Minus(Use(ma), Use(mb))), .. Result(Use(na), m)]),
          Assign(m, Minus(Use(mb), Use(ma))),
          .. Result(Use(nb), m)
        ])
      ]),
      Return(Nv(nv))
    ]);
  }

  private static IrFunction BuildAdd() => BuildSum(Add, false);

  private static IrFunction BuildSubtract() => BuildSum(Subtract, true);

  /// <summary><c>*</c>: the exact product of two integers where its magnitude fits 64 bits, as an IV, a UV or an NV below the IVs; an NV product of the NVs otherwise.</summary>
  private static IrFunction BuildMultiply() {
    var (a, b, x, y, integers) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("x", IrType.Variant), Local("y", IrType.Variant), Local("integers", IrType.Bool));
    var (na, ma, nb, mb, m) = (Local("na", IrType.Bool), Local("ma", IrType.U64), Local("nb", IrType.Bool), Local("mb", IrType.U64), Local("m", IrType.U64));
    return Function(Multiply, IrType.Variant, [a, b], [
      .. Numbers(a, b, x, y, integers),
      If(Use(integers), [
        .. Signs(x, y, na, ma, nb, mb),
        If(Any(Eq(Use(ma), U64(0)), Le(Use(mb), Over(U64(ulong.MaxValue), Use(ma)))), [
          Declare(m, Times(Use(ma), Use(mb))),
          .. Result(Ne(Use(na), Use(nb)), m)
        ])
      ]),
      Return(Nv(Times(NumberOf(a), NumberOf(b))))
    ]);
  }

  /// <summary>
  /// <c>/</c>: an NV quotient, but the exact quotient of two integers when the dividend is beyond 2^53
  /// and the divisor divides it; a zero divisor dies.
  /// </summary>
  private static IrFunction BuildDivide() {
    var (a, b, x, y, integers) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("x", IrType.Variant), Local("y", IrType.Variant), Local("integers", IrType.Bool));
    var (na, ma, nb, mb, r) = (Local("na", IrType.Bool), Local("ma", IrType.U64), Local("nb", IrType.Bool), Local("mb", IrType.U64), Local("r", IrType.U64));
    var divisor = Local("divisor", IrType.F64);
    return Function(Divide, IrType.Variant, [a, b], [
      .. Numbers(a, b, x, y, integers),
      If(Use(integers), [
        .. Signs(x, y, na, ma, nb, mb),
        If(Eq(Use(mb), U64(0)), Throw(IrExceptionClass.DivideByZeroException, DivisionByZero)),
        If(Both(Ge(Use(ma), Use(mb)), Gt(Use(ma), U64(1UL << 53)), Eq(Rem(Use(ma), Use(mb)), U64(0))), [
          Declare(r, Over(Use(ma), Use(mb))),
          .. Result(Ne(Use(na), Use(nb)), r)
        ])
      ]),
      Declare(divisor, NumberOf(b)),
      If(Eq(Use(divisor), F64(0)), Throw(IrExceptionClass.DivideByZeroException, DivisionByZero)),
      Return(Nv(Over(NumberOf(a), Use(divisor))))
    ]);
  }

  /// <summary>
  /// <c>%</c>: of the integers of both operands, an NV truncated, the sign of the right operand; of NVs
  /// by <c>fmod</c> where an operand is beyond 2^64 or a NaN, rounded then. A zero right operand dies.
  /// </summary>
  private static IrFunction BuildModulo() {
    var (a, b) = (Local("a", IrType.Variant), Local("b", IrType.Variant));
    var (x, y) = (Local("x", IrType.Variant), Local("y", IrType.Variant));
    var (left, right, answer) = (Local("left", IrType.U64), Local("right", IrType.U64), Local("ans", IrType.U64));
    var (dleft, dright, dans) = (Local("dleft", IrType.F64), Local("dright", IrType.F64), Local("dans", IrType.F64));
    var (leftNeg, rightNeg, useDouble, rightValid) = (Local("leftNeg", IrType.Bool), Local("rightNeg", IrType.Bool), Local("useDouble", IrType.Bool), Local("rightValid", IrType.Bool));
    var limit = F64(18446744073709551616.0);
    IrExpr Floor(IrExpr value) => Intrinsic(IrIntrinsicOp.Floor, IrType.F64, value);
    return Function(Modulo, IrType.Variant, [a, b], [
      Declare(y, Call(ToNumber, IrType.Variant, Use(b))),
      Declare(x, Call(ToNumber, IrType.Variant, Use(a))),
      Declare(useDouble, Bool(false)),
      Declare(rightValid, Bool(false)),
      Declare(right, U64(0)),
      Declare(dright, F64(0)),
      Declare(rightNeg, Bool(false)),
      new IrIf(IsInteger(y), new IrBlock([
        Assign(rightNeg, Below(y)),
        Assign(right, MagnitudeOf(y))
      ]), new IrBlock([
        Assign(dright, NumberOf(b)),
        Assign(rightNeg, Lt(Use(dright), F64(0))),
        If(Use(rightNeg), Assign(dright, Neg(Use(dright)))),
        new IrIf(Lt(Use(dright), limit), new IrBlock([Assign(right, Truncated(IrType.U64, Use(dright))), Assign(rightValid, Bool(true))]), new IrBlock([Assign(useDouble, Bool(true))]))
      ])),
      Declare(left, U64(0)),
      Declare(dleft, F64(0)),
      Declare(leftNeg, Bool(false)),
      new IrIf(Both(Not(Use(useDouble)), IsInteger(x)), new IrBlock([
        Assign(leftNeg, Below(x)),
        Assign(left, MagnitudeOf(x))
      ]), new IrBlock([
        Assign(dleft, NumberOf(a)),
        Assign(leftNeg, Lt(Use(dleft), F64(0))),
        If(Use(leftNeg), Assign(dleft, Neg(Use(dleft)))),
        If(Not(Use(useDouble)),
          new IrIf(Lt(Use(dleft), limit), new IrBlock([Assign(left, Truncated(IrType.U64, Use(dleft)))]), new IrBlock([
            Assign(dleft, Floor(Plus(Use(dleft), F64(0.5)))),
            Assign(useDouble, Bool(true)),
            new IrIf(Use(rightValid), new IrBlock([Assign(dright, Floor(Plus(Use(dright), F64(0.5))))]), new IrBlock([Assign(dright, Real(Use(right)))]))
          ])))
      ])),
      If(Use(useDouble),
        If(Eq(Use(dright), F64(0)), Throw(IrExceptionClass.DivideByZeroException, ModulusByZero)),
        Declare(dans, Rem(Use(dleft), Use(dright))),
        If(Both(Ne(Use(leftNeg), Use(rightNeg)), Ne(Use(dans), F64(0))), Assign(dans, Minus(Use(dright), Use(dans)))),
        If(Use(rightNeg), Assign(dans, Neg(Use(dans)))),
        Return(Nv(Use(dans)))),
      If(Eq(Use(right), U64(0)), Throw(IrExceptionClass.DivideByZeroException, ModulusByZero)),
      Declare(answer, Rem(Use(left), Use(right))),
      If(Both(Ne(Use(leftNeg), Use(rightNeg)), Ne(Use(answer), U64(0))), Assign(answer, Minus(Use(right), Use(answer)))),
      .. Result(Use(rightNeg), answer)
    ]);
  }

  /// <summary>
  /// <c>**</c>: of an integer base and an integer power not below zero, an NV by squaring for a base
  /// whose magnitude is a power of two, the integer for any other where its bit length times the power,
  /// multiplied in 64 bits as perl does, is at most 64 (the product wrapping too);
  /// <c>pow</c> of the NVs otherwise.
  /// </summary>
  private static IrFunction BuildPower() {
    var (a, b, x, y, integers) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("x", IrType.Variant), Local("y", IrType.Variant), Local("integers", IrType.Bool));
    var (negative, baseUv, power, bits, rest, result, factor, exponent) = (Local("negative", IrType.Bool), Local("base", IrType.U64), Local("power", IrType.U64), Local("bits", IrType.U64), Local("rest", IrType.U64), Local("result", IrType.U64), Local("factor", IrType.U64), Local("exponent", IrType.U64));
    var (real, square) = (Local("real", IrType.F64), Local("square", IrType.F64));
    var pow = Intrinsic(IrIntrinsicOp.Pow, IrType.F64, NumberOf(a), NumberOf(b));
    IrExpr Half(IrLocal value) => new IrBinary(IrBinaryOp.ShiftRight, Use(value), I32(1));
    IrExpr Odd(IrLocal value) => Ne(BitAnd(Use(value), U64(1)), U64(0));
    return Function(Power, IrType.Variant, [a, b], [
      .. Numbers(a, b, x, y, integers),
      If(Both(Use(integers), Not(Below(y))), [
        Declare(negative, Below(x)),
        Declare(baseUv, MagnitudeOf(x)),
        Declare(power, MagnitudeOf(y)),
        // A power of two, by squaring the NV: exact up to the infinities, and of the sign of the integer power.
        If(Eq(BitAnd(Use(baseUv), Minus(Use(baseUv), U64(1))), U64(0)),
          Declare(real, F64(1)),
          Declare(square, new IrConditional(Use(negative), Neg(Real(Use(baseUv))), Real(Use(baseUv)))),
          Declare(exponent, Use(power)),
          While(Ne(Use(exponent), U64(0)),
            If(Odd(exponent), Assign(real, Times(Use(real), Use(square)))),
            Assign(exponent, Half(exponent)),
            If(Ne(Use(exponent), U64(0)), Assign(square, Times(Use(square), Use(square))))),
          Return(Nv(Use(real)))),
        Declare(bits, U64(0)),
        Declare(rest, Use(baseUv)),
        While(Ne(Use(rest), U64(0)), Assign(rest, Half(rest)), Assign(bits, Plus(Use(bits), U64(1)))),
        // perl's bound multiplies in 64 bits and wraps, as does the product: 3 ** 2**63 is 1.
        If(Le(Times(Use(power), Use(bits)), U64(64)), [
          Declare(result, U64(1)),
          Declare(factor, Use(baseUv)),
          Declare(exponent, Use(power)),
          While(Ne(Use(exponent), U64(0)),
            If(Odd(exponent), Assign(result, Times(Use(result), Use(factor)))),
            Assign(exponent, Half(exponent)),
            If(Ne(Use(exponent), U64(0)), Assign(factor, Times(Use(factor), Use(factor))))),
          .. Result(Both(Use(negative), Odd(power)), result)
        ])
      ]),
      Return(Nv(pow))
    ]);
  }

  /// <summary><c>+ - * / % **</c> by their codes 0 to 5.</summary>
  private static IrFunction BuildArithmetic() {
    var code = Local("op", IrType.I32);
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    string[] helpers = [Add, Subtract, Multiply, Divide, Modulo];
    return Function(Arithmetic, IrType.Variant, [code, a, b], [
      .. helpers.Select((helper, index) => If(Eq(Use(code), I32(index)), Return(Call(helper, IrType.Variant, Use(a), Use(b))))),
      Return(Call(Power, IrType.Variant, Use(a), Use(b)))
    ]);
  }

  /// <summary>
  /// <c>++</c> (perlop's auto-increment): a string that is not empty, is letters then digits
  /// (<c>/^[a-zA-Z]*[0-9]*\z/</c>) and no number counts up in its own alphabet - <c>"az"</c> to
  /// <c>"ba"</c>, <c>"Zz"</c> to <c>"AAa"</c>, <c>"a9"</c> to <c>"b0"</c> - and every other value
  /// is added one to.
  /// </summary>
  private static IrFunction BuildIncrement() {
    var v = Local("v", IrType.Variant);
    var s = Local("s", IrType.String);
    var (n, i, c) = (Local("n", IrType.I32), Local("i", IrType.I32), Local("c", IrType.I32));
    var (carry, magic) = (Local("carry", IrType.Bool), Local("magic", IrType.Bool));
    var tail = Local("tail", IrType.String);
    IrExpr Letter(IrExpr unit) => Any(Both(Ge(unit, I32('a')), Le(unit, I32('z'))), Both(Ge(unit, I32('A')), Le(unit, I32('Z'))));
    IrExpr Char(IrExpr unit) => Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, new IrConvert(IrType.U16, unit, IrConversion.Wrap));
    var one = Iv(I64(1));
    return Function(AutoIncrement, IrType.Variant, [v],
      If(Ne(TagOf(Use(v)), I32((int)IrVariantTag.String)), Return(Call(Add, IrType.Variant, Use(v), one))),
      Declare(s, Payload(v, IrVariantTag.String)),
      Declare(n, Length(Use(s))),
      Declare(magic, Both(Gt(Use(n), I32(0)), Not(Call(LooksLikeNumber, IrType.Bool, Use(s))))),
      // The letters, then the digits, then nothing.
      Declare(i, I32(0)),
      While(Both(Lt(Use(i), Use(n)), Letter(CodeUnit(s, Use(i)))), Increment(i)),
      While(Both(Lt(Use(i), Use(n)), IsDigit(CodeUnit(s, Use(i)))), Increment(i)),
      If(Not(Both(Use(magic), Eq(Use(i), Use(n)))), Return(Call(Add, IrType.Variant, Use(v), one))),
      Declare(tail, Text("")),
      Declare(carry, Bool(true)),
      Assign(i, Minus(Use(n), I32(1))),
      Declare(c, I32(0)),
      While(Both(Use(carry), Ge(Use(i), I32(0))),
        Assign(c, CodeUnit(s, Use(i))),
        new IrIf(Eq(Use(c), I32('z')), new IrBlock([Assign(c, I32('a'))]), new IrBlock([
          new IrIf(Eq(Use(c), I32('Z')), new IrBlock([Assign(c, I32('A'))]), new IrBlock([
            new IrIf(Eq(Use(c), I32('9')), new IrBlock([Assign(c, I32('0'))]), new IrBlock([
              Assign(c, Plus(Use(c), I32(1))), Assign(carry, Bool(false))]))]))])),
        Assign(tail, Concat(Char(Use(c)), Use(tail))),
        Assign(i, Minus(Use(i), I32(1)))),
      // A carry out of the first character puts one more of its kind in front.
      If(Use(carry),
        Assign(c, CodeUnit(s, I32(0))),
        Assign(tail, Concat(new IrConditional(IsDigit(Use(c)), Text("1"), new IrConditional(Le(Use(c), I32('Z')), Text("A"), Text("a"))), Use(tail)))),
      Return(Box(IrVariantTag.String, Concat(Substring(Use(s), I32(0), Plus(Use(i), I32(1))), Use(tail)))));
  }

  /// <summary>
  /// The unary <c>-</c>: of a string that starts with a letter or an underscore that string after a
  /// minus, of one that starts with a plus or with a minus and is no number the string with the other
  /// sign; of an IV, a comparison's result and a string of an integer the negated IV - of the
  /// smallest IV the UV 2^63, of the UV 2^63 the smallest IV, of a larger UV an NV - of an NV and
  /// <c>undef</c> the negated NV.
  /// </summary>
  private static IrFunction BuildNegate() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    var s = Local("s", IrType.String);
    var c = Local("c", IrType.I32);
    var (text, number) = (Local("text", IrType.Variant), Local("number", IrType.Variant));
    IrStmt[] NegateNumber(IrLocal value, IrLocal iv, IrLocal uv) => [
      If(Eq(TagOf(Use(value)), I32((int)IrVariantTag.I64)),
        Declare(iv, Payload(value, IrVariantTag.I64)),
        If(Eq(Use(iv), I64(long.MinValue)), Return(Box(IrVariantTag.U64, U64(1UL << 63)))),
        Return(Iv(Neg(Use(iv))))),
      If(Eq(TagOf(Use(value)), I32((int)IrVariantTag.U64)),
        Declare(uv, Payload(value, IrVariantTag.U64)),
        If(Eq(Use(uv), U64(1UL << 63)), Return(Iv(I64(long.MinValue)))),
        Return(Nv(Neg(Real(Use(uv)))))),
      Return(Nv(Neg(Payload(value, IrVariantTag.F64))))
    ];
    return Function(Negate, IrType.Variant, [v],
      Declare(t, TagOf(Use(v))),
      If(Is(t, IrVariantTag.String),
        Declare(s, Payload(v, IrVariantTag.String)),
        If(Gt(Length(Use(s)), I32(0)),
          Declare(c, CodeUnit(s, I32(0))),
          If(Any(Both(Ge(new IrBinary(IrBinaryOp.Or, Use(c), I32(0x20)), I32('a')), Le(new IrBinary(IrBinaryOp.Or, Use(c), I32(0x20)), I32('z'))), Eq(Use(c), I32('_'))),
            Return(Box(IrVariantTag.String, Concat(Text("-"), Use(s))))),
          If(Eq(Use(c), I32('+')), Return(Box(IrVariantTag.String, Concat(Text("-"), Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, Use(s), I32(1)))))),
          If(Both(Eq(Use(c), I32('-')), Not(Call(LooksLikeNumber, IrType.Bool, Use(s)))),
            Return(Box(IrVariantTag.String, Concat(Text("+"), Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, Use(s), I32(1))))))),
        Declare(text, Call(Numify, IrType.Variant, Use(s))),
        new IrBlock(NegateNumber(text, Local("textIv", IrType.I64), Local("textUv", IrType.U64)))),
      If(Is(t, IrVariantTag.F64), Return(Nv(Neg(Payload(v, IrVariantTag.F64))))),
      If(Is(t, IrVariantTag.Undefined), Return(Nv(F64(-0.0)))),
      Declare(number, Call(ToNumber, IrType.Variant, Use(v))),
      new IrBlock(NegateNumber(number, Local("iv", IrType.I64), Local("uv", IrType.U64))));
  }

  /// <summary><c>.</c>: the texts of both operands, left first.</summary>
  private static IrFunction BuildConcatenate() {
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    return Function(Concatenate, IrType.String, [a, b], Return(Concat(Call(ToString, IrType.String, Use(a)), Call(ToString, IrType.String, Use(b)))));
  }

  private static IrBinaryOp Comparison(int code) => code switch {
    0 => IrBinaryOp.Equal,
    1 => IrBinaryOp.NotEqual,
    2 => IrBinaryOp.Less,
    3 => IrBinaryOp.LessOrEqual,
    4 => IrBinaryOp.Greater,
    _ => IrBinaryOp.GreaterOrEqual
  };

  /// <summary>The order of two integers, IVs or UVs, as -1, 0 or 1: by their signs, then by their magnitudes.</summary>
  private static IEnumerable<IrStmt> Order(IrLocal x, IrLocal y, IrLocal order) {
    var (na, ma, nb, mb) = (Local("na", IrType.Bool), Local("ma", IrType.U64), Local("nb", IrType.Bool), Local("mb", IrType.U64));
    foreach (var statement in Signs(x, y, na, ma, nb, mb))
      yield return statement;
    yield return Declare(order, new IrConditional(Ne(Use(na), Use(nb)), new IrConditional(Use(na), I32(-1), I32(1)),
      new IrConditional(Eq(Use(ma), Use(mb)), I32(0), new IrConditional(Ne(Lt(Use(ma), Use(mb)), Use(na)), I32(-1), I32(1)))));
  }

  /// <summary><c>== != &lt; &lt;= &gt; &gt;=</c>: of two integers exactly, of the NVs otherwise, where a NaN is unequal to everything.</summary>
  private static IrFunction BuildNumericCompare() {
    var code = Local("op", IrType.I32);
    var (a, b, x, y, integers) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("x", IrType.Variant), Local("y", IrType.Variant), Local("integers", IrType.Bool));
    var (p, q) = (Local("p", IrType.F64), Local("q", IrType.F64));
    var order = Local("order", IrType.I32);
    return Function(NumericCompare, IrType.Bool, [code, a, b], [
      .. Numbers(a, b, x, y, integers),
      If(Use(integers), [
        .. Order(x, y, order),
        .. Enumerable.Range(0, 5).Select(index => If(Eq(Use(code), I32(index)), Return(new IrBinary(Comparison(index), Use(order), I32(0))))),
        Return(new IrBinary(Comparison(5), Use(order), I32(0)))
      ]),
      Declare(p, NumberOf(a)),
      Declare(q, NumberOf(b)),
      .. Enumerable.Range(0, 5).Select(index => If(Eq(Use(code), I32(index)), Return(new IrBinary(Comparison(index), Use(p), Use(q))))),
      Return(new IrBinary(Comparison(5), Use(p), Use(q)))
    ]);
  }

  /// <summary><c>&lt;=&gt;</c>: -1, 0 or 1, <c>undef</c> where a NaN makes the numbers unordered.</summary>
  private static IrFunction BuildSpaceship() {
    var (a, b, x, y, integers) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("x", IrType.Variant), Local("y", IrType.Variant), Local("integers", IrType.Bool));
    var (p, q) = (Local("p", IrType.F64), Local("q", IrType.F64));
    var order = Local("order", IrType.I32);
    return Function(Spaceship, IrType.Variant, [a, b], [
      .. Numbers(a, b, x, y, integers),
      If(Use(integers), [
        .. Order(x, y, order),
        Return(Iv(new IrConvert(IrType.I64, Use(order), IrConversion.Wrap)))
      ]),
      Declare(p, NumberOf(a)),
      Declare(q, NumberOf(b)),
      If(Lt(Use(p), Use(q)), Return(Iv(I64(-1)))),
      If(Gt(Use(p), Use(q)), Return(Iv(I64(1)))),
      If(Eq(Use(p), Use(q)), Return(Iv(I64(0)))),
      Return(Box(IrVariantTag.Undefined, null))
    ]);
  }

  /// <summary><c>eq ne lt le gt ge</c>: the texts by their code units.</summary>
  private static IrFunction BuildStringCompare() {
    var code = Local("op", IrType.I32);
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var order = Local("order", IrType.I32);
    return Function(StringCompare, IrType.Bool, [code, a, b], [
      Declare(order, Intrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, Call(ToString, IrType.String, Use(a)), Call(ToString, IrType.String, Use(b)))),
      .. Enumerable.Range(0, 5).Select(index => If(Eq(Use(code), I32(index)), Return(new IrBinary(Comparison(index), Use(order), I32(0))))),
      Return(new IrBinary(Comparison(5), Use(order), I32(0)))
    ]);
  }

  /// <summary><c>cmp</c>: -1, 0 or 1 by the texts' code units.</summary>
  private static IrFunction BuildCmp() {
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    return Function(Cmp, IrType.I64, [a, b],
      Return(new IrConvert(IrType.I64, Intrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, Call(ToString, IrType.String, Use(a)), Call(ToString, IrType.String, Use(b))), IrConversion.Wrap)));
  }

}
