using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Semantics;

/// <summary>
/// The runtime of JavaScript's dynamic values (#1639): the operators of ECMA-262 as functions of the
/// IR over <c>variant</c>, written in the IR's three operations on it (the tag, the payload of a tag,
/// a value of a tag). A Number is the tag <see cref="IrVariantTag.F64"/> (an <see cref="IrVariantTag.I32"/>
/// is read as one too), <c>undefined</c> and <c>null</c> are the two missing values, and an array, a
/// plain object, an instance of a class and a function are <see cref="IrVariantTag.Sequence"/>,
/// <see cref="IrVariantTag.Map"/>, <see cref="IrVariantTag.Object"/> and <see cref="IrVariantTag.Function"/>.
/// <para>
/// What the helpers follow: ECMA-262 §7.1 (ToPrimitive, ToNumber, ToString, ToInt32, ToUint32),
/// §7.2.14 and §7.2.15 (Abstract and Strict Equality), §7.2.13 (Abstract Relational Comparison) and
/// §13 (the operators). Objects have no getters, proxies or own <c>valueOf</c> here: ToPrimitive of an
/// array is its elements joined by commas, of any other object <c>"[object Object]"</c>. Two values have
/// no element of the table and are refused with a <c>TypeError</c>: a function wherever it would be
/// converted (its source text is not kept), and a BigInt where ToNumber converts it, as JavaScript
/// refuses it there too. Otherwise a BigInt (#4184) is the tag <see cref="IrVariantTag.BigInt"/>, whose
/// operators are those of JsHelpers.BigInt.cs.
/// </para>
/// </summary>
public static partial class JsHelpers {

  /// <summary>The prefix of every helper's name.</summary>
  public const string Prefix = "PlyJs";

  /// <summary><c>(variant, variant) → variant</c>: <c>+</c>, a concatenation when either primitive is a string, else the sum of the numbers.</summary>
  public const string Add = "PlyJsAdd";

  /// <summary><c>(i32 code, variant, variant) → f64</c>: <c>- * / % **</c> by the codes 0 to 4.</summary>
  public const string Arithmetic = "PlyJsArith";

  /// <summary><c>(i32 code, variant, variant) → f64</c>: <c>&amp; | ^ &lt;&lt; &gt;&gt; &gt;&gt;&gt;</c> by the codes 0 to 5.</summary>
  public const string Bits = "PlyJsBits";

  /// <summary><c>variant → f64</c>: the unary <c>-</c>.</summary>
  public const string Negate = "PlyJsNeg";

  /// <summary><c>variant → f64</c>: <c>~</c>.</summary>
  public const string BitNot = "PlyJsBitNot";

  /// <summary><c>(i32 code, variant, variant) → bool</c>: <c>&lt; &lt;= &gt; &gt;=</c> by the codes 0 to 3.</summary>
  public const string Compare = "PlyJsCompare";

  /// <summary><c>(i32 code, variant, variant) → bool</c>: <c>== != === !==</c> by the codes 0 to 3.</summary>
  public const string Equality = "PlyJsEquality";

  /// <summary><c>(variant, variant) → bool</c>: Abstract Equality, <c>==</c>.</summary>
  public const string LooseEqual = "PlyJsLooseEq";

  /// <summary><c>(variant, variant) → bool</c>: Strict Equality, <c>===</c>.</summary>
  public const string StrictEqual = "PlyJsStrictEq";

  /// <summary><c>variant → bool</c>: ToBoolean, a value as a condition.</summary>
  public const string Truthy = "PlyJsTruthy";

  /// <summary><c>variant → f64</c>: ToNumber, <c>Number(x)</c> and the unary <c>+</c>.</summary>
  public const string ToNumber = "PlyJsToNumber";

  /// <summary><c>variant → str</c>: ToString, <c>String(x)</c>.</summary>
  public new const string ToString = "PlyJsToString";

  /// <summary><c>variant → variant</c>: ToPrimitive with no hint.</summary>
  public const string ToPrimitive = "PlyJsToPrimitive";

  /// <summary><c>variant → str</c>: the text of an array, a plain object or an instance.</summary>
  public const string ObjectText = "PlyJsObjectText";

  /// <summary><c>variant → str</c>: <c>typeof</c>.</summary>
  public const string TypeOf = "PlyJsTypeof";

  /// <summary>
  /// <c>f64 → f64</c>: a Number where an integer is required - a length of <c>new Array</c>, a place JSDoc
  /// states an integer type of - as it is when it has no fraction; any other, a NaN included, raises a
  /// <c>RangeError</c>, the IR's <see cref="IrExceptionClass.ArithmeticException"/> as the frontend models it.
  /// </summary>
  public const string Integer = "PlyJsInteger";

  /// <summary>
  /// <c>(str, str) → i32</c>: <c>a.localeCompare(b)</c> with no locales or options (#3007), -1, 0 or 1 as V8 returns it: the
  /// weights of both strings under CLDR's root collation, alternate non-ignorable (<see cref="JsCollation"/>), the primary ones
  /// over the whole strings first, then the secondary, then the tertiary.
  /// </summary>
  public const string LocaleCompare = "PlyJsLocaleCompare";

  /// <summary>
  /// <c>str → i32</c>: the length of a string <see cref="LocaleCompare"/> can order. A code unit beyond U+007F raises a
  /// <c>NotSupportedException</c> with <see cref="CollationMessage"/>.
  /// </summary>
  public const string CollationLength = "PlyJsCollationLength";

  /// <summary>
  /// <c>(str, i32, i32, i32) → i32</c>: the position of the first code unit of a string of the given length, from the given
  /// position on, whose weight at the given level is not 0; the length where none follows.
  /// </summary>
  public const string CollationNext = "PlyJsCollationNext";

  /// <summary>The message of the error <see cref="CollationLength"/> raises for a string beyond ASCII.</summary>
  public const string CollationMessage = "localeCompare of a string beyond ASCII, whose collation is not built in";

  /// <summary>The message of the <c>RangeError</c> <see cref="Integer"/> raises.</summary>
  public const string FractionMessage = "a number that is no integer where an integer is required";

  /// <summary>The message of the <c>TypeError</c> a function or a BigInt raises where it would be converted.</summary>
  public const string RefusedMessage = "the value has no element of JavaScript's semantics table (a function or a BigInt converted)";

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

  /// <summary>The tables some helpers read: the weights of the collation where <see cref="LocaleCompare"/> is among them.</summary>
  /// <param name="names">The names of the functions a module holds.</param>
  /// <returns>The tables.</returns>
  public static IReadOnlyList<IrModuleConst> Constants(IEnumerable<string> names) {
    ArgumentNullException.ThrowIfNull(names);
    return names.Contains(LocaleCompare, StringComparer.Ordinal) ? [JsCollation.Weights] : [];
  }

  #region The vocabulary

  private static IrLocal Local(string name, IrType type) => new(name, type);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrConst F64(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrConst Bool(bool value) => new(IrType.Bool, value ? 1 : 0);

  private static IrExpr TagOf(IrExpr value) => new IrVariantTagOf(value);

  private static IrExpr Is(IrLocal tag, IrVariantTag expected) => new IrBinary(IrBinaryOp.Equal, Ref(tag), I32((int)expected));

  private static IrExpr Any(params IrExpr[] terms) => terms.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));

  private static IrExpr All2(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right);

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  private static IrExpr Payload(IrLocal value, IrVariantTag tag) => new IrVariantValue(Ref(value), tag) { IsTested = true };

  private static IrExpr Box(IrVariantTag tag, IrExpr payload) => new IrVariantOf(tag, payload);

  private static IrExpr Call(string function, IrType type, params IrExpr[] arguments) => new IrCall(function, type, arguments);

  private static IrExpr Real(IrExpr value) => new IrConvert(IrType.F64, value, IrConversion.Wrap);

  private static IrExpr Concat(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right]);

  private static IrExpr Intrinsic(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new IrIntrinsic(op, type, arguments);

  private static IrStmt If(IrExpr condition, params IrStmt[] then) => new IrIf(condition, new IrBlock(then), null);

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrStmt Declare(IrLocal local, IrExpr value) => new IrDeclare(local, value);

  private static IrStmt Assign(IrLocal local, IrExpr value) => new IrAssign(local, value);

  /// <summary>Throws JavaScript's <c>TypeError</c>, the IR's <see cref="IrExceptionClass.NullReferenceException"/> as the frontend models it.</summary>
  private static IrStmt Refuse()
    => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1), [new IrStrConst(RefusedMessage)]));

  /// <summary>Whether a tag is a Number's.</summary>
  private static IrExpr IsNumber(IrLocal tag) => Any(Is(tag, IrVariantTag.F64), Is(tag, IrVariantTag.I32));

  /// <summary>Whether a tag is <c>undefined</c>'s or <c>null</c>'s.</summary>
  private static IrExpr IsMissing(IrLocal tag) => Any(Is(tag, IrVariantTag.Undefined), Is(tag, IrVariantTag.Null));

  /// <summary>Whether a tag is an object's: an array, a plain object, an instance or a function.</summary>
  private static IrExpr IsObject(IrLocal tag) => Any(Is(tag, IrVariantTag.Sequence), Is(tag, IrVariantTag.Map), Is(tag, IrVariantTag.Object), Is(tag, IrVariantTag.Function));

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
      BuildToPrimitive(), BuildObjectText(), BuildToNumber(), BuildToString(), BuildTruthy(), BuildTypeOf(),
      BuildAdd(), BuildArithmetic(), BuildBits(), BuildNegate(), BuildBitNot(), BuildCompare(),
      BuildStrictEqual(), BuildLooseEqual(), BuildEquality(), BuildInteger(), BuildCollationLength(), BuildCollationNext(), BuildLocaleCompare(),
      BuildBigArithmetic(), BuildBigBits(), BuildBigNegate(), BuildBigBitNot(), BuildBigText(), BuildBigOfText(), BuildBigOrder(), BuildBigCompare(), BuildBigTextOrder()
    ];
    return functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
  }

  /// <summary>ToPrimitive (§7.1.1) with no hint: an array or another object as its text, a function refused, a primitive as it is.</summary>
  private static IrFunction BuildToPrimitive() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(ToPrimitive, IrType.Variant, [v],
      Declare(t, TagOf(Ref(v))),
      If(Is(t, IrVariantTag.Function), Refuse()),
      If(Any(Is(t, IrVariantTag.Sequence), Is(t, IrVariantTag.Map), Is(t, IrVariantTag.Object)), Return(Box(IrVariantTag.String, Call(ObjectText, IrType.String, Ref(v))))),
      Return(Ref(v)));
  }

  /// <summary>
  /// The text of an object: of an array, <c>Array.prototype.join</c> with commas, <c>undefined</c> and
  /// <c>null</c> elements empty (§23.1.3.18); of every other object <c>Object.prototype.toString</c>'s
  /// <c>"[object Object]"</c>.
  /// </summary>
  private static IrFunction BuildObjectText() {
    var v = Local("v", IrType.Variant);
    var items = Local("items", IrType.Array(IrType.Variant));
    var text = Local("text", IrType.String);
    var index = Local("i", IrType.I32);
    var item = Local("item", IrType.Variant);
    var tag = Local("t", IrType.I32);
    return Function(ObjectText, IrType.String, [v],
      Declare(tag, TagOf(Ref(v))),
      If(Not(Is(tag, IrVariantTag.Sequence)), Return(new IrStrConst("[object Object]"))),
      Declare(items, Payload(v, IrVariantTag.Sequence)),
      Declare(text, new IrStrConst("")),
      Declare(index, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(index), new IrArrayLength(Ref(items))), new IrBlock([
        If(new IrBinary(IrBinaryOp.Greater, Ref(index), I32(0)), Assign(text, Concat(Ref(text), new IrStrConst(",")))),
        Declare(item, new IrArrayLoad(Ref(items), Ref(index))),
        Assign(tag, TagOf(Ref(item))),
        If(Not(IsMissing(tag)), Assign(text, Concat(Ref(text), Call(ToString, IrType.String, Ref(item))))),
        Assign(index, new IrBinary(IrBinaryOp.Add, Ref(index), I32(1)))
      ])),
      Return(Ref(text)));
  }

  /// <summary>ToNumber (§7.1.4): <c>undefined</c> NaN, <c>null</c> 0, a Boolean 0 or 1, a string by StringToNumber, an object through ToPrimitive; a BigInt the TypeError JavaScript throws.</summary>
  private static IrFunction BuildToNumber() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(ToNumber, IrType.F64, [v],
      Declare(t, TagOf(Ref(v))),
      If(Is(t, IrVariantTag.F64), Return(Payload(v, IrVariantTag.F64))),
      If(Is(t, IrVariantTag.I32), Return(Real(Payload(v, IrVariantTag.I32)))),
      If(Is(t, IrVariantTag.Undefined), Return(F64(double.NaN))),
      If(Is(t, IrVariantTag.Null), Return(F64(0))),
      If(Is(t, IrVariantTag.Bool), Return(new IrConditional(Payload(v, IrVariantTag.Bool), F64(1), F64(0)))),
      If(Is(t, IrVariantTag.String), Return(Intrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, Payload(v, IrVariantTag.String)))),
      If(Is(t, IrVariantTag.BigInt), TypeError(NumberOfBigMessage)),
      If(Not(IsObject(t)), Refuse()),
      Return(Call(ToNumber, IrType.F64, Call(ToPrimitive, IrType.Variant, Ref(v)))));
  }

  /// <summary>ToString (§7.1.17): the names of the missing values, <c>"true"</c> and <c>"false"</c>, Number::toString, BigInt::toString, an object's text; a function refused.</summary>
  private static IrFunction BuildToString() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(ToString, IrType.String, [v],
      Declare(t, TagOf(Ref(v))),
      If(Is(t, IrVariantTag.String), Return(Payload(v, IrVariantTag.String))),
      If(Is(t, IrVariantTag.F64), Return(Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, Payload(v, IrVariantTag.F64)))),
      If(Is(t, IrVariantTag.I32), Return(Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, Real(Payload(v, IrVariantTag.I32))))),
      If(Is(t, IrVariantTag.Undefined), Return(new IrStrConst("undefined"))),
      If(Is(t, IrVariantTag.Null), Return(new IrStrConst("null"))),
      If(Is(t, IrVariantTag.Bool), Return(Intrinsic(IrIntrinsicOp.FormatBoolEcma, IrType.String, Payload(v, IrVariantTag.Bool)))),
      If(Is(t, IrVariantTag.BigInt), Return(Call(BigText, IrType.String, Payload(v, IrVariantTag.BigInt)))),
      If(Any(Is(t, IrVariantTag.Sequence), Is(t, IrVariantTag.Map), Is(t, IrVariantTag.Object)), Return(Call(ObjectText, IrType.String, Ref(v)))),
      Refuse());
  }

  /// <summary>ToBoolean (§7.1.2): the missing values false, a Number unless 0 or NaN, a string unless empty, a BigInt unless 0, every object true.</summary>
  private static IrFunction BuildTruthy() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    var x = Local("x", IrType.F64);
    return Function(Truthy, IrType.Bool, [v],
      Declare(t, TagOf(Ref(v))),
      If(IsMissing(t), Return(Bool(false))),
      If(Is(t, IrVariantTag.Bool), Return(Payload(v, IrVariantTag.Bool))),
      If(IsNumber(t), Declare(x, Call(ToNumber, IrType.F64, Ref(v))), Return(All2(new IrBinary(IrBinaryOp.NotEqual, Ref(x), F64(0)), new IrBinary(IrBinaryOp.Equal, Ref(x), Ref(x))))),
      If(Is(t, IrVariantTag.String), Return(new IrBinary(IrBinaryOp.NotEqual, Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, Payload(v, IrVariantTag.String)), I32(0)))),
      If(Is(t, IrVariantTag.BigInt), Return(new IrBinary(IrBinaryOp.NotEqual, Payload(v, IrVariantTag.BigInt), new IrBigConst(0)))),
      If(Not(IsObject(t)), Refuse()),
      Return(Bool(true)));
  }

  /// <summary><c>typeof</c> (§13.5.3) as a test of the tag: <c>null</c> and every object but a function <c>"object"</c>.</summary>
  private static IrFunction BuildTypeOf() {
    var v = Local("v", IrType.Variant);
    var t = Local("t", IrType.I32);
    return Function(TypeOf, IrType.String, [v],
      Declare(t, TagOf(Ref(v))),
      If(Is(t, IrVariantTag.Undefined), Return(new IrStrConst("undefined"))),
      If(Is(t, IrVariantTag.Bool), Return(new IrStrConst("boolean"))),
      If(IsNumber(t), Return(new IrStrConst("number"))),
      If(Is(t, IrVariantTag.String), Return(new IrStrConst("string"))),
      If(Is(t, IrVariantTag.Function), Return(new IrStrConst("function"))),
      If(Is(t, IrVariantTag.BigInt), Return(new IrStrConst("bigint"))),
      Return(new IrStrConst("object")));
  }

  /// <summary><c>+</c> (§13.15.3, ApplyStringOrNumericBinaryOperator): both operands to primitives; a string on either side concatenates the strings, two BigInts add, a BigInt beside anything else is the TypeError, else the numbers add.</summary>
  private static IrFunction BuildAdd() {
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var pa = Local("pa", IrType.Variant);
    var pb = Local("pb", IrType.Variant);
    var ta = Local("ta", IrType.I32);
    var tb = Local("tb", IrType.I32);
    return Function(Add, IrType.Variant, [a, b],
      Declare(pa, Call(ToPrimitive, IrType.Variant, Ref(a))),
      Declare(pb, Call(ToPrimitive, IrType.Variant, Ref(b))),
      Declare(ta, TagOf(Ref(pa))),
      Declare(tb, TagOf(Ref(pb))),
      If(Any(Is(ta, IrVariantTag.String), Is(tb, IrVariantTag.String)),
        Return(Box(IrVariantTag.String, Concat(Call(ToString, IrType.String, Ref(pa)), Call(ToString, IrType.String, Ref(pb)))))),
      If(All2(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)),
        Return(Box(IrVariantTag.BigInt, new IrBinary(IrBinaryOp.Add, Payload(pa, IrVariantTag.BigInt), Payload(pb, IrVariantTag.BigInt))))),
      If(Any(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)), TypeError(MixedMessage)),
      Return(Box(IrVariantTag.F64, new IrBinary(IrBinaryOp.Add, Call(ToNumber, IrType.F64, Ref(pa)), Call(ToNumber, IrType.F64, Ref(pb))))));
  }

  /// <summary><c>- * / % **</c> (§13.15.3): both operands to numbers, left first, then the operation of binary64; <c>**</c> is ECMA-262's exponentiation.</summary>
  private static IrFunction BuildArithmetic() {
    var code = Local("op", IrType.I32);
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var x = Local("x", IrType.F64);
    var y = Local("y", IrType.F64);
    return Function(Arithmetic, IrType.F64, [code, a, b],
      Declare(x, Call(ToNumber, IrType.F64, Ref(a))),
      Declare(y, Call(ToNumber, IrType.F64, Ref(b))),
      If(new IrBinary(IrBinaryOp.Equal, Ref(code), I32(0)), Return(new IrBinary(IrBinaryOp.Subtract, Ref(x), Ref(y)))),
      If(new IrBinary(IrBinaryOp.Equal, Ref(code), I32(1)), Return(new IrBinary(IrBinaryOp.Multiply, Ref(x), Ref(y)))),
      If(new IrBinary(IrBinaryOp.Equal, Ref(code), I32(2)), Return(new IrBinary(IrBinaryOp.Divide, Ref(x), Ref(y)))),
      If(new IrBinary(IrBinaryOp.Equal, Ref(code), I32(3)), Return(new IrBinary(IrBinaryOp.Remainder, Ref(x), Ref(y)))),
      Return(Intrinsic(IrIntrinsicOp.PowEcma, IrType.F64, Ref(x), Ref(y))));
  }

  /// <summary>
  /// <c>&amp; | ^ &lt;&lt; &gt;&gt; &gt;&gt;&gt;</c> (§13.9, §13.12): both operands to numbers, then ToInt32 -
  /// ToUint32 for the left of <c>&gt;&gt;&gt;</c> - and the shift count's five low bits.
  /// </summary>
  private static IrFunction BuildBits() {
    var code = Local("op", IrType.I32);
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var x = Local("x", IrType.F64);
    var y = Local("y", IrType.F64);
    var left = Local("l", IrType.I32);
    var right = Local("r", IrType.I32);
    var count = Local("n", IrType.I32);
    IrExpr Code(int value) => new IrBinary(IrBinaryOp.Equal, Ref(code), I32(value));
    return Function(Bits, IrType.F64, [code, a, b],
      Declare(x, Call(ToNumber, IrType.F64, Ref(a))),
      Declare(y, Call(ToNumber, IrType.F64, Ref(b))),
      Declare(left, Intrinsic(IrIntrinsicOp.ToInt32, IrType.I32, Ref(x))),
      Declare(right, Intrinsic(IrIntrinsicOp.ToInt32, IrType.I32, Ref(y))),
      Declare(count, new IrBinary(IrBinaryOp.And, Ref(right), I32(31))),
      If(Code(0), Return(Real(new IrBinary(IrBinaryOp.And, Ref(left), Ref(right))))),
      If(Code(1), Return(Real(new IrBinary(IrBinaryOp.Or, Ref(left), Ref(right))))),
      If(Code(2), Return(Real(new IrBinary(IrBinaryOp.Xor, Ref(left), Ref(right))))),
      If(Code(3), Return(Real(new IrBinary(IrBinaryOp.ShiftLeft, Ref(left), Ref(count))))),
      If(Code(4), Return(Real(new IrBinary(IrBinaryOp.ShiftRight, Ref(left), Ref(count))))),
      Return(Real(new IrBinary(IrBinaryOp.ShiftRight, Intrinsic(IrIntrinsicOp.ToUint32, IrType.U32, Ref(x)), Ref(count)))));
  }

  /// <summary>A Number where an integer is required: itself without a fraction, else a <c>RangeError</c>; a NaN differs from itself and raises one too.</summary>
  private static IrFunction BuildInteger() {
    var v = Local("v", IrType.F64);
    return Function(Integer, IrType.F64, [v],
      If(new IrBinary(IrBinaryOp.NotEqual, Intrinsic(IrIntrinsicOp.Truncate, IrType.F64, Ref(v)), Ref(v)),
        new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst(FractionMessage)]))),
      Return(Ref(v)));
  }

  private static IrExpr CodeUnit(IrLocal text, IrLocal index)
    => new IrConvert(IrType.I32, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(text), Ref(index)));

  /// <summary>The weight of a code unit of an ASCII string at a level, 0 to 2.</summary>
  private static IrExpr Weight(IrLocal text, IrLocal index, IrLocal level)
    => new IrArrayLoad(new IrConstRef(JsCollation.Weights), new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, CodeUnit(text, index), I32(3)), Ref(level)));

  /// <summary><see cref="CollationLength"/>: every code unit is looked at, so no order comes from the ASCII start of a string.</summary>
  private static IrFunction BuildCollationLength() {
    var (s, length, i) = (Local("s", IrType.String), Local("length", IrType.I32), Local("i", IrType.I32));
    return Function(CollationLength, IrType.I32, [s],
      Declare(length, Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, Ref(s))),
      Declare(i, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(i), Ref(length)), new IrBlock([
        If(new IrBinary(IrBinaryOp.Greater, CodeUnit(s, i), I32(0x7F)),
          new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NotSupportedException), IrExceptionClass.Constructor(IrExceptionClass.NotSupportedException, 1), [new IrStrConst(CollationMessage)]))),
        Assign(i, new IrBinary(IrBinaryOp.Add, Ref(i), I32(1)))
      ])),
      Return(Ref(length)));
  }

  /// <summary><see cref="CollationNext"/>: a weight of 0 counts for nothing at its level (UTS #10 §7.3).</summary>
  private static IrFunction BuildCollationNext() {
    var (s, length, from, level) = (Local("s", IrType.String), Local("length", IrType.I32), Local("from", IrType.I32), Local("level", IrType.I32));
    var i = Local("i", IrType.I32);
    return Function(CollationNext, IrType.I32, [s, length, from, level],
      Declare(i, Ref(from)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(i), Ref(length)), new IrBlock([
        If(new IrBinary(IrBinaryOp.NotEqual, Weight(s, i, level), I32(0)), Return(Ref(i))),
        Assign(i, new IrBinary(IrBinaryOp.Add, Ref(i), I32(1)))
      ])),
      Return(Ref(length)));
  }

  /// <summary>
  /// <see cref="LocaleCompare"/>: level by level the weights that are not 0 side by side, the first difference decides and a
  /// string that ends first is the lesser (UTS #10 §8). The weights stay numbers: a target whose strings are bytes, C++ for one,
  /// cannot hold them in a sort key.
  /// </summary>
  private static IrFunction BuildLocaleCompare() {
    var (a, b) = (Local("a", IrType.String), Local("b", IrType.String));
    var (lengthA, lengthB, level) = (Local("lengthA", IrType.I32), Local("lengthB", IrType.I32), Local("level", IrType.I32));
    var (i, j, order) = (Local("i", IrType.I32), Local("j", IrType.I32), Local("order", IrType.I32));
    IrExpr Less(IrLocal left, IrExpr right) => new IrBinary(IrBinaryOp.Less, Ref(left), right);
    IrExpr Next(IrLocal text, IrLocal length, IrExpr from) => Call(CollationNext, IrType.I32, Ref(text), Ref(length), from, Ref(level));
    IrExpr After(IrLocal index) => new IrBinary(IrBinaryOp.Add, Ref(index), I32(1));
    return Function(LocaleCompare, IrType.I32, [a, b],
      Declare(lengthA, Call(CollationLength, IrType.I32, Ref(a))),
      Declare(lengthB, Call(CollationLength, IrType.I32, Ref(b))),
      Declare(level, I32(0)),
      new IrWhile(Less(level, I32(3)), new IrBlock([
        Declare(i, Next(a, lengthA, I32(0))),
        Declare(j, Next(b, lengthB, I32(0))),
        new IrWhile(new IrBinary(IrBinaryOp.LogicalAnd, Less(i, Ref(lengthA)), Less(j, Ref(lengthB))), new IrBlock([
          Declare(order, new IrBinary(IrBinaryOp.Subtract, Weight(a, i, level), Weight(b, j, level))),
          If(Less(order, I32(0)), Return(I32(-1))),
          If(new IrBinary(IrBinaryOp.Greater, Ref(order), I32(0)), Return(I32(1))),
          Assign(i, Next(a, lengthA, After(i))),
          Assign(j, Next(b, lengthB, After(j)))
        ])),
        If(Less(i, Ref(lengthA)), Return(I32(1))),
        If(Less(j, Ref(lengthB)), Return(I32(-1))),
        Assign(level, After(level))
      ])),
      Return(I32(0)));
  }

  /// <summary>The unary <c>-</c> (§13.5.5): the operand to a number, negated.</summary>
  private static IrFunction BuildNegate() {
    var a = Local("a", IrType.Variant);
    return Function(Negate, IrType.F64, [a], Return(new IrUnary(IrUnaryOp.Negate, Call(ToNumber, IrType.F64, Ref(a)))));
  }

  /// <summary><c>~</c> (§13.5.6): the operand to a number, ToInt32, its bits flipped.</summary>
  private static IrFunction BuildBitNot() {
    var a = Local("a", IrType.Variant);
    return Function(BitNot, IrType.F64, [a],
      Return(Real(new IrUnary(IrUnaryOp.BitNot, Intrinsic(IrIntrinsicOp.ToInt32, IrType.I32, Call(ToNumber, IrType.F64, Ref(a)))))));
  }

  /// <summary>
  /// <c>&lt; &lt;= &gt; &gt;=</c> (§7.2.13, §13.10): both operands to primitives; two strings compare by code
  /// units, a BigInt by the mathematical values (<see cref="BigOrder"/>, a string as StringToBigInt makes it),
  /// anything else as numbers, where a NaN, and a string that is no integer beside a BigInt, make every comparison false.
  /// </summary>
  private static IrFunction BuildCompare() {
    var code = Local("op", IrType.I32);
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var pa = Local("pa", IrType.Variant);
    var pb = Local("pb", IrType.Variant);
    var ta = Local("ta", IrType.I32);
    var tb = Local("tb", IrType.I32);
    var order = Local("c", IrType.I32);
    var big = Local("o", IrType.I32);
    var x = Local("x", IrType.F64);
    var y = Local("y", IrType.F64);
    IrExpr Code(int value) => new IrBinary(IrBinaryOp.Equal, Ref(code), I32(value));
    IrStmt[] By(IrExpr left, IrExpr right) => [
      If(Code(0), Return(new IrBinary(IrBinaryOp.Less, left, right))),
      If(Code(1), Return(new IrBinary(IrBinaryOp.LessOrEqual, left, right))),
      If(Code(2), Return(new IrBinary(IrBinaryOp.Greater, left, right))),
      Return(new IrBinary(IrBinaryOp.GreaterOrEqual, left, right))
    ];
    return Function(Compare, IrType.Bool, [code, a, b], [
      Declare(pa, Call(ToPrimitive, IrType.Variant, Ref(a))),
      Declare(pb, Call(ToPrimitive, IrType.Variant, Ref(b))),
      Declare(ta, TagOf(Ref(pa))),
      Declare(tb, TagOf(Ref(pb))),
      If(All2(Is(ta, IrVariantTag.String), Is(tb, IrVariantTag.String)),
        [Declare(order, Intrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, Payload(pa, IrVariantTag.String), Payload(pb, IrVariantTag.String))), .. By(Ref(order), I32(0))]),
      If(Any(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)),
        [Declare(big, Call(BigCompare, IrType.I32, Ref(pa), Ref(pb))), If(new IrBinary(IrBinaryOp.Equal, Ref(big), I32(2)), Return(Bool(false))), .. By(Ref(big), I32(0))]),
      Declare(x, Call(ToNumber, IrType.F64, Ref(pa))),
      Declare(y, Call(ToNumber, IrType.F64, Ref(pb))),
      .. By(Ref(x), Ref(y))
    ]);
  }

  /// <summary>
  /// Strict Equality (§7.2.15): two Numbers by value, <c>+0</c> equal to <c>-0</c> and NaN to nothing;
  /// otherwise values of the same tag - strings by their code units, BigInts by value, objects by identity.
  /// </summary>
  private static IrFunction BuildStrictEqual() {
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var ta = Local("ta", IrType.I32);
    var tb = Local("tb", IrType.I32);
    IrStmt Same(IrVariantTag tag, Func<IrExpr, IrExpr, IrExpr> equal) => If(Is(ta, tag), Return(equal(Payload(a, tag), Payload(b, tag))));
    return Function(StrictEqual, IrType.Bool, [a, b],
      Declare(ta, TagOf(Ref(a))),
      Declare(tb, TagOf(Ref(b))),
      If(All2(IsNumber(ta), IsNumber(tb)), Return(new IrBinary(IrBinaryOp.Equal, Call(ToNumber, IrType.F64, Ref(a)), Call(ToNumber, IrType.F64, Ref(b))))),
      If(new IrBinary(IrBinaryOp.NotEqual, Ref(ta), Ref(tb)), Return(Bool(false))),
      If(IsMissing(ta), Return(Bool(true))),
      Same(IrVariantTag.Bool, (x, y) => new IrBinary(IrBinaryOp.Equal, x, y)),
      Same(IrVariantTag.String, (x, y) => Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, x, y)),
      Same(IrVariantTag.Sequence, (x, y) => new IrReferenceEquals(x, y)),
      Same(IrVariantTag.Map, (x, y) => new IrReferenceEquals(x, y)),
      Same(IrVariantTag.Object, (x, y) => new IrReferenceEquals(x, y)),
      Same(IrVariantTag.Function, (x, y) => new IrReferenceEquals(x, y)),
      Same(IrVariantTag.BigInt, (x, y) => new IrBinary(IrBinaryOp.Equal, x, y)),
      Return(Bool(false)));
  }

  /// <summary>
  /// Abstract Equality (§7.2.14): values of one type strictly; <c>undefined</c> and <c>null</c> equal
  /// each other and nothing else; a Number and a string as numbers; a Boolean as its number; an object
  /// against a Number, a string or a BigInt as its primitive; a BigInt and a Number or a string by
  /// their mathematical values, a string that is no integer equal to no BigInt.
  /// </summary>
  private static IrFunction BuildLooseEqual() {
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var ta = Local("ta", IrType.I32);
    var tb = Local("tb", IrType.I32);
    IrExpr Loose(IrExpr left, IrExpr right) => Call(LooseEqual, IrType.Bool, left, right);
    IrExpr Number(IrLocal value) => Box(IrVariantTag.F64, Call(ToNumber, IrType.F64, Ref(value)));
    IrExpr Primitive(IrLocal value) => Call(ToPrimitive, IrType.Variant, Ref(value));
    IrExpr NumberOrString(IrLocal tag) => Any(IsNumber(tag), Is(tag, IrVariantTag.String), Is(tag, IrVariantTag.BigInt));
    IrExpr BigBeside(IrLocal big, IrLocal other) => All2(Is(big, IrVariantTag.BigInt), Any(IsNumber(other), Is(other, IrVariantTag.String)));
    return Function(LooseEqual, IrType.Bool, [a, b],
      Declare(ta, TagOf(Ref(a))),
      Declare(tb, TagOf(Ref(b))),
      If(Any(new IrBinary(IrBinaryOp.Equal, Ref(ta), Ref(tb)), All2(IsNumber(ta), IsNumber(tb))), Return(Call(StrictEqual, IrType.Bool, Ref(a), Ref(b)))),
      If(All2(IsMissing(ta), IsMissing(tb)), Return(Bool(true))),
      If(Any(IsMissing(ta), IsMissing(tb)), Return(Bool(false))),
      If(Any(BigBeside(ta, tb), BigBeside(tb, ta)), Return(new IrBinary(IrBinaryOp.Equal, Call(BigCompare, IrType.I32, Ref(a), Ref(b)), I32(0)))),
      If(Any(All2(IsNumber(ta), Is(tb, IrVariantTag.String)), All2(Is(ta, IrVariantTag.String), IsNumber(tb))),
        Return(new IrBinary(IrBinaryOp.Equal, Call(ToNumber, IrType.F64, Ref(a)), Call(ToNumber, IrType.F64, Ref(b))))),
      If(Is(ta, IrVariantTag.Bool), Return(Loose(Number(a), Ref(b)))),
      If(Is(tb, IrVariantTag.Bool), Return(Loose(Ref(a), Number(b)))),
      If(All2(NumberOrString(ta), IsObject(tb)), Return(Loose(Ref(a), Primitive(b)))),
      If(All2(IsObject(ta), NumberOrString(tb)), Return(Loose(Primitive(a), Ref(b)))),
      Return(Bool(false)));
  }

  /// <summary><c>== != === !==</c> by the codes 0 to 3.</summary>
  private static IrFunction BuildEquality() {
    var code = Local("op", IrType.I32);
    var a = Local("a", IrType.Variant);
    var b = Local("b", IrType.Variant);
    var equal = Local("e", IrType.Bool);
    return Function(Equality, IrType.Bool, [code, a, b],
      Declare(equal, new IrConditional(new IrBinary(IrBinaryOp.Less, Ref(code), I32(2)), Call(LooseEqual, IrType.Bool, Ref(a), Ref(b)), Call(StrictEqual, IrType.Bool, Ref(a), Ref(b)))),
      Return(new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrBinary(IrBinaryOp.And, Ref(code), I32(1)), I32(0)), Ref(equal), Not(Ref(equal)))));
  }

}
