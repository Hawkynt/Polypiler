using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Frontends.Python.Lowering;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Semantics;

/// <summary>
/// The runtime of Python's dynamic values (#1594): the operators, conversions and comparisons of the
/// Python Language Reference §6 as functions of the IR over <c>variant</c>, written in the IR's three
/// operations on it (the tag, the payload of a tag, a value of a tag). <c>None</c> is the tag
/// <see cref="IrVariantTag.Null"/>, a <c>bool</c> <see cref="IrVariantTag.Bool"/>, an <c>int</c>
/// <see cref="IrVariantTag.BigInt"/> (an <see cref="IrVariantTag.I32"/>, <see cref="IrVariantTag.I16"/>
/// or <see cref="IrVariantTag.U8"/> is read as one too; a 64-bit tag, which JavaScript cannot express
/// and no Python value carries, is not), a <c>float</c>
/// <see cref="IrVariantTag.F64"/>, a <c>str</c> <see cref="IrVariantTag.String"/>, a <c>list</c>
/// <see cref="IrVariantTag.Sequence"/>, and a <c>tuple</c> an <see cref="IrVariantTag.Object"/> of the
/// class <see cref="TupleClass"/>, which holds its items; a <c>dict</c> is a <see cref="IrVariantTag.Map"/>.
/// <para>
/// Python converts nothing implicitly: a <c>bool</c> is an <c>int</c>, an <c>int</c> meets a
/// <c>float</c> as a float, and every other mixture raises <c>TypeError</c> with CPython's message.
/// The numbers' own rules - the correctly rounded true division of two ints, floor division and
/// modulo with the sign of the divisor, powers, int() of a float - are those of the typed lowering
/// (<see cref="PythonHelpers"/>), which these functions call. Where they differ from CPython is stated
/// with each: a negative number to a fractional power raises <c>ArithmeticError</c> where CPython
/// gives a complex; <c>is</c> of two numbers, strings or tuples, which CPython leaves to its
/// implementation, is equality of the tag and the value; <c>str % x</c> knows the conversions
/// <c>%s %r %d %i %%</c> and raises <c>RuntimeError</c> for the rest; <c>repr</c> of a <c>str</c>
/// escapes as CPython does every code unit up to U+00FF.
/// </para>
/// </summary>
public static partial class PyHelpers {

  /// <summary>The prefix of every helper's name.</summary>
  public const string Prefix = "PlyPy";

  /// <summary><c>(variant, variant) → variant</c>: <c>+</c>.</summary>
  public const string Add = "PlyPyAdd";

  /// <summary><c>(variant, variant) → variant</c>: <c>-</c>.</summary>
  public const string Subtract = "PlyPySub";

  /// <summary><c>(variant, variant) → variant</c>: <c>*</c>, the repetition of a sequence among them.</summary>
  public const string Multiply = "PlyPyMul";

  /// <summary><c>(variant, variant) → variant</c>: <c>/</c>, always a float.</summary>
  public const string TrueDivide = "PlyPyTrueDiv";

  /// <summary><c>(variant, variant) → variant</c>: <c>//</c>, rounded towards negative infinity.</summary>
  public const string FloorDivide = "PlyPyFloorDiv";

  /// <summary><c>(variant, variant) → variant</c>: <c>%</c>, with the sign of the divisor, or the formatting of a <c>str</c>.</summary>
  public const string Modulo = "PlyPyMod";

  /// <summary><c>(variant, variant) → variant</c>: <c>**</c>.</summary>
  public const string Power = "PlyPyPow";

  /// <summary><c>(i32 code, variant, variant) → variant</c>: <c>&amp; | ^</c> by the codes 0 to 2.</summary>
  public const string Bits = "PlyPyBits";

  /// <summary><c>variant → variant</c>: the unary <c>-</c>.</summary>
  public const string Negate = "PlyPyNeg";

  /// <summary><c>variant → variant</c>: the unary <c>+</c>.</summary>
  public const string Positive = "PlyPyPos";

  /// <summary><c>variant → variant</c>: <c>~</c>.</summary>
  public const string Invert = "PlyPyInvert";

  /// <summary><c>(i32 code, variant, variant) → bool</c>: <c>&lt; &lt;= &gt; &gt;= == !=</c> by the codes 0 to 5.</summary>
  public const string Compare = "PlyPyCompare";

  /// <summary><c>(variant, variant) → bool</c>: <c>==</c>.</summary>
  public const string Eq = "PlyPyEq";

  /// <summary><c>(variant, variant) → bool</c>: <c>is</c>.</summary>
  public const string Is = "PlyPyIs";

  /// <summary><c>variant → bool</c>: a value as a condition, <c>bool(x)</c>.</summary>
  public const string Truthy = "PlyPyTruthy";

  /// <summary><c>variant → str</c>: <c>str(x)</c>.</summary>
  public const string Str = "PlyPyStr";

  /// <summary><c>variant → str</c>: <c>repr(x)</c>.</summary>
  public const string Repr = "PlyPyRepr";

  /// <summary><c>variant → bigint</c>: <c>int(x)</c>.</summary>
  public const string ToInt = "PlyPyInt";

  /// <summary><c>variant → f64</c>: <c>float(x)</c>.</summary>
  public const string ToFloat = "PlyPyFloat";

  /// <summary><c>variant → str</c>: the name of a value's type, <c>type(x).__name__</c>.</summary>
  public const string TypeName = "PlyPyTypeName";

  /// <summary><c>variant → i32</c>: the kind of a value, one of the <c>Kind…</c> codes.</summary>
  public const string Kind = "PlyPyKind";

  /// <summary><c>variant[] → variant</c>: a <c>tuple</c> of the items.</summary>
  public const string MakeTuple = "PlyPyMakeTuple";

  /// <summary><c>variant → variant[]</c>: the items of a <c>list</c> or a <c>tuple</c>.</summary>
  public const string Items = "PlyPyItems";

  /// <summary><c>(str, variant) → str</c>: <c>str % x</c>, the formatting with <c>%s %r %d %i %%</c>.</summary>
  public const string Format = "PlyPyFormat";

  private const string IntOf = "PlyPyIntOf";
  private const string FloatOf = "PlyPyFloatOf";
  private const string Join = "PlyPyJoin";
  private const string Repeat = "PlyPyRepeat";
  private const string SequenceEqual = "PlyPySeqEq";
  private const string SequenceCompare = "PlyPySeqCompare";
  private const string Order = "PlyPyOrder";
  /// <summary><c>bigint → str</c>: the decimal digits of an <c>int</c>, <c>str(n)</c> and <c>repr(n)</c>.</summary>
  public const string IntText = "PlyPyIntText";

  /// <summary><c>f64 → str</c>: <c>str(x)</c> and <c>repr(x)</c> of a <c>float</c>.</summary>
  public const string FloatRepr = "PlyPyFloatRepr";

  /// <summary><c>str → str</c>: <c>repr(s)</c> of a <c>str</c>.</summary>
  public const string StrRepr = "PlyPyStrRepr";

  private const string Printable = "PlyPyPrintable";
  private const string ParseInt = "PlyPyParseInt";
  private const string ParseFloat = "PlyPyParseFloat";
  private const string Digits = "PlyPyDigits";
  private const string Lower = "PlyPyLower";

  /// <summary>The kind of <c>None</c>, as <see cref="Kind"/> gives it.</summary>
  public const int KindNone = 0;

  /// <summary>The kind of a <c>bool</c>.</summary>
  public const int KindBool = 1;

  /// <summary>The kind of an <c>int</c>.</summary>
  public const int KindInt = 2;

  /// <summary>The kind of a <c>float</c>.</summary>
  public const int KindFloat = 3;

  /// <summary>The kind of a <c>str</c>.</summary>
  public const int KindStr = 4;

  /// <summary>The kind of a <c>list</c>.</summary>
  public const int KindList = 5;

  /// <summary>The kind of a <c>tuple</c>.</summary>
  public const int KindTuple = 6;

  /// <summary>The kind of any other value.</summary>
  public const int KindOther = 7;

  /// <summary>The name of the class of a <c>tuple</c>.</summary>
  public const string TupleName = "PlyPyTuple";

  private static readonly IrField _tupleItems = new("Items", IrType.Array(IrType.Variant), true);
  private static readonly IrConstructor _tupleConstructor = new(TupleName + ".__init__");

  /// <summary>The class of a <c>tuple</c> in a variant: its items, which never change.</summary>
  public static IrClassType TupleClass { get; } = MakeTupleClass();

  /// <summary>The type of a reference to a <see cref="TupleClass"/>.</summary>
  public static IrType TupleType { get; } = IrType.Object(TupleClass);

  private static IrClassType MakeTupleClass() {
    var type = new IrClassType(TupleName);
    type.Inherit(null, []);
    type.Define([_tupleItems]);
    type.DefineMembers([_tupleConstructor], [], [], []);
    return type;
  }

  private static readonly Lazy<IReadOnlyDictionary<string, IrFunction>> _all = new(Build);

  /// <summary>Every helper by its name, with the functions of Python's numbers they call.</summary>
  public static IReadOnlyDictionary<string, IrFunction> All => _all.Value;

  /// <summary>Whether a function is one of the helpers or a function of Python's numbers they call.</summary>
  /// <param name="function">The name of the function.</param>
  /// <returns><see langword="true"/> for a helper.</returns>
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
      // A helper that makes, tests or reads a tuple names its class, which the module declares with its
      // constructor; one that only raises an exception does not.
      if (IrTree.Nodes(All[name].Body).Any(NamesTuple))
        work.Push(_tupleConstructor.Function);
    }

    return [.. needed.Select(name => All[name])];
  }

  /// <summary>Whether an expression makes, tests for or holds a <c>tuple</c>.</summary>
  private static bool NamesTuple(IrExpr node) => node.Type == TupleType || node is IrTypeTest { Target: var target } && target == TupleType;

  /// <summary>The types a module that calls helpers declares: the class of a <c>tuple</c> where one of them makes or reads one.</summary>
  /// <param name="functions">The helpers of the module, as <see cref="Closure"/> gives them.</param>
  /// <returns>The types.</returns>
  public static IReadOnlyList<IrTypeDeclaration> Types(IEnumerable<IrFunction> functions) {
    ArgumentNullException.ThrowIfNull(functions);
    return functions.Any(function => function.Name == _tupleConstructor.Function) ? [TupleClass] : [];
  }

  /// <summary>The constants a module that calls helpers declares: the table of <see cref="NonPrintable"/> where the <c>repr</c> of a <c>str</c> reads it, and the case tables the case helpers read.</summary>
  /// <param name="functions">The helpers of the module, as <see cref="Closure"/> gives them.</param>
  /// <returns>The constants.</returns>
  public static IReadOnlyList<IrModuleConst> Constants(IEnumerable<IrFunction> functions) {
    ArgumentNullException.ThrowIfNull(functions);
    var names = functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    return [.. names.Contains(Printable) ? [NonPrintable] : Array.Empty<IrModuleConst>(), .. CaseTables(names)];
  }

  #region The vocabulary

  private static readonly IrType _variant = IrType.Variant;
  private static readonly IrType _variants = IrType.Array(IrType.Variant);
  private static readonly IrType _i32 = IrType.I32;
  private static readonly IrType _str = IrType.String;
  private static readonly IrType _bool = IrType.Bool;
  private static readonly IrType _big = IrType.BigInt;
  private static readonly IrType _f64 = IrType.F64;

  private static readonly IrVariantTag[] _intTags = [IrVariantTag.BigInt, IrVariantTag.I32, IrVariantTag.I16, IrVariantTag.U8];

  private static IrLocal Local(string name, IrType type) => new(name, type);

  private static IrExpr TagOf(IrLocal value) => new IrVariantTagOf(Ref(value));

  private static IrExpr IsTag(IrLocal tag, IrVariantTag expected) => Equal(Ref(tag), Int32((int)expected));

  private static IrExpr Payload(IrLocal value, IrVariantTag tag) => new IrVariantValue(Ref(value), tag) { IsTested = true };

  private static IrExpr Box(IrVariantTag tag, IrExpr payload) => new IrVariantOf(tag, payload);

  private static IrExpr Call(string function, IrType type, params IrExpr[] arguments) => new IrCall(function, type, arguments);

  private static IrExpr Text(string value) => new IrStrConst(value);

  private static IrExpr Cat(params IrExpr[] parts) => parts.Length == 1 ? parts[0] : new IrIntrinsic(IrIntrinsicOp.StrConcat, _str, parts);

  /// <summary>A code unit as the <c>i32</c> the helpers compare code units as.</summary>
  private static IrExpr Unit(char value) => Int32(value);

  /// <summary>The text of one code unit held as an <c>i32</c>.</summary>
  private static IrExpr FromUnit(IrExpr unit) => Intrinsic(IrIntrinsicOp.StrFromCodeUnit, _str, Convert(IrType.U16, unit));

  private static IrExpr Any(params IrExpr[] terms) => terms.Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));

  private static IrExpr All2(IrExpr left, IrExpr right) => Binary(IrBinaryOp.LogicalAnd, left, right);

  /// <summary>Whether a kind is one of some.</summary>
  private static IrExpr In(IrLocal kind, params int[] kinds) => Any([.. kinds.Select(each => Equal(Ref(kind), Int32(each)))]);

  private static IrExpr KindOf(IrLocal value) => Call(Kind, _i32, Ref(value));

  private static IrExpr NameOf(IrLocal value) => Call(TypeName, _str, Ref(value));

  private static IrExpr IntOfValue(IrLocal value) => Call(IntOf, _big, Ref(value));

  private static IrExpr FloatOfValue(IrLocal value) => Call(FloatOf, _f64, Ref(value));

  private static IrExpr ItemsOf(IrLocal value) => Call(Items, _variants, Ref(value));

  private static IrExpr Length(IrExpr text) => Intrinsic(IrIntrinsicOp.StrLength, _i32, text);

  private static IrExpr UnitAt(IrExpr text, IrExpr index) => Convert(_i32, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, index));

  private static IrExpr Substring(IrExpr text, IrExpr start) => Intrinsic(IrIntrinsicOp.StrSubstring, _str, text, start);

  private static IrExpr Substring(IrExpr text, IrExpr start, IrExpr length) => Intrinsic(IrIntrinsicOp.StrSubstring, _str, text, start, length);

  private static IrExpr Plus(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Add, left, right);

  private static IrExpr Minus(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Subtract, left, right);

  private static IrExpr Less(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Less, left, right);

  private static IrExpr Unequal(IrExpr left, IrExpr right) => Binary(IrBinaryOp.NotEqual, left, right);

  private static IrStmt Declare(IrLocal local, IrExpr value) => new IrDeclare(local, value);

  private static IrStmt IfElse(IrExpr condition, IrStmt[] then, IrStmt[] otherwise) => new IrIf(condition, new IrBlock(then), new IrBlock(otherwise));

  private static IrStmt While(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, new IrBlock(body));

  private static IrStmt Increment(IrLocal local) => Assign(local, Plus(Ref(local), Int32(1)));

  private static IrStmt Append(IrLocal text, IrExpr part) => Assign(text, Cat(Ref(text), part));

  private static IrStmt Throw(IrClassType type, IrExpr message) => new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 1), [message]));

  /// <summary>Python's <c>TypeError</c>, the IR's <see cref="IrExceptionClass.InvalidCastException"/>, with a message of parts.</summary>
  private static IrStmt TypeError(params IrExpr[] parts) => Throw(IrExceptionClass.InvalidCastException, Cat(parts));

  /// <summary>Python's <c>ValueError</c>, the IR's <see cref="IrExceptionClass.ArgumentException"/>.</summary>
  private static IrStmt ValueError(params IrExpr[] parts) => Throw(IrExceptionClass.ArgumentException, parts.Length == 1 ? parts[0] : Cat(parts));

  /// <summary>The <c>TypeError</c> of a binary operator neither operand supports.</summary>
  private static IrStmt Unsupported(IrExpr symbol, IrLocal a, IrLocal b)
    => TypeError(Text("unsupported operand type(s) for "), symbol, Text(": '"), NameOf(a), Text("' and '"), NameOf(b), Text("'"));

  /// <summary>The <c>TypeError</c> of a unary operator the operand does not support.</summary>
  private static IrStmt BadOperand(string symbol, IrLocal a) => TypeError(Text($"bad operand type for unary {symbol}: '"), NameOf(a), Text("'"));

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
    var numbers = new PythonHelpers(new HashSet<string>(StringComparer.Ordinal));
    IrFunction[] functions = [
      BuildTupleConstructor(), BuildKind(), BuildTypeName(), BuildIntOf(), BuildFloatOf(numbers), BuildMakeTuple(), BuildItems(), BuildJoin(), BuildRepeat(),
      BuildAdd(), BuildSubtract(), BuildMultiply(), BuildTrueDivide(numbers), BuildFloorDivide(numbers), BuildModulo(numbers), BuildPower(numbers), BuildBits(),
      BuildNegate(), BuildPositive(), BuildInvert(), BuildTruthy(), BuildEqual(numbers), BuildSequenceEqual(), BuildOrder(), BuildCompare(numbers),
      BuildSequenceCompare(), BuildIs(), BuildStr(), BuildRepr(), BuildIntText(), BuildFloatRepr(), BuildStrRepr(), BuildPrintable(), BuildFormat(numbers), .. BuildFormatting(numbers),
      BuildToInt(numbers), BuildToFloat(), BuildParseInt(), BuildParseFloat(), BuildDigits(), BuildLower(), .. BuildCasing()
    ];
    return functions.Concat(numbers.Functions).ToDictionary(function => function.Name, StringComparer.Ordinal);
  }

  #region Kinds, names and the parts of a value

  private static IrFunction BuildTupleConstructor() {
    var self = Local("self", TupleType);
    var items = Local("items", _variants);
    return new IrFunction(_tupleConstructor.Function, false, IrType.Void, [self, items], [], new IrBlock([new IrFieldStore(Ref(self), _tupleItems, Ref(items))]));
  }

  /// <summary>The kind of a value: <c>None</c>, <c>bool</c>, <c>int</c>, <c>float</c>, <c>str</c>, <c>list</c>, <c>tuple</c> or another one.</summary>
  private static IrFunction BuildKind() {
    var v = Local("v", _variant);
    var t = Local("t", _i32);
    return Function(Kind, _i32, [v],
      Declare(t, TagOf(v)),
      If(IsTag(t, IrVariantTag.Null), Return(Int32(KindNone))),
      If(IsTag(t, IrVariantTag.Bool), Return(Int32(KindBool))),
      If(Any([.. _intTags.Select(tag => IsTag(t, tag))]), Return(Int32(KindInt))),
      If(IsTag(t, IrVariantTag.F64), Return(Int32(KindFloat))),
      If(IsTag(t, IrVariantTag.String), Return(Int32(KindStr))),
      If(IsTag(t, IrVariantTag.Sequence), Return(Int32(KindList))),
      If(All2(IsTag(t, IrVariantTag.Object), new IrTypeTest(Payload(v, IrVariantTag.Object), TupleType)), Return(Int32(KindTuple))),
      Return(Int32(KindOther)));
  }

  /// <summary><c>type(v).__name__</c>.</summary>
  private static IrFunction BuildTypeName() {
    var v = Local("v", _variant);
    var k = Local("k", _i32);
    var t = Local("t", _i32);
    string[] names = ["NoneType", "bool", "int", "float", "str", "list", "tuple"];
    return Function(TypeName, _str, [v], [
      Declare(k, KindOf(v)),
      .. names.Select((name, kind) => If(Equal(Ref(k), Int32(kind)), Return(Text(name)))),
      Declare(t, TagOf(v)),
      If(IsTag(t, IrVariantTag.Map), Return(Text("dict"))),
      If(IsTag(t, IrVariantTag.Function), Return(Text("function"))),
      Return(Text("object"))
    ]);
  }

  /// <summary>An <c>int</c> or a <c>bool</c> as Python's exact integer.</summary>
  private static IrFunction BuildIntOf() {
    var v = Local("v", _variant);
    var t = Local("t", _i32);
    return Function(IntOf, _big, [v], [
      Declare(t, TagOf(v)),
      If(IsTag(t, IrVariantTag.Bool), Return(Choose(Payload(v, IrVariantTag.Bool), Big(1), Big(0)))),
      .. _intTags.Skip(1).Select(tag => If(IsTag(t, tag), Return(Exact(Payload(v, tag))))),
      Return(new IrVariantValue(Ref(v), IrVariantTag.BigInt))
    ]);
  }

  /// <summary>An <c>int</c>, a <c>bool</c> or a <c>float</c> as a float: an <c>int</c> beyond the largest float raises <c>OverflowError</c>.</summary>
  private static IrFunction BuildFloatOf(PythonHelpers numbers) {
    var v = Local("v", _variant);
    var t = Local("t", _i32);
    return Function(FloatOf, _f64, [v],
      Declare(t, TagOf(v)),
      If(IsTag(t, IrVariantTag.F64), Return(Payload(v, IrVariantTag.F64))),
      If(IsTag(t, IrVariantTag.Bool), Return(Choose(Payload(v, IrVariantTag.Bool), Float(1), Float(0)))),
      Return(numbers.FloatOfInt(IntOfValue(v))));
  }

  private static IrFunction BuildMakeTuple() {
    var items = Local("items", _variants);
    return Function(MakeTuple, _variant, [items], Return(Box(IrVariantTag.Object, new IrNew(TupleType, _tupleConstructor, [Ref(items)]))));
  }

  private static IrFunction BuildItems() {
    var v = Local("v", _variant);
    return Function(Items, _variants, [v],
      If(Equal(TagOf(v), Int32((int)IrVariantTag.Sequence)), Return(Payload(v, IrVariantTag.Sequence))),
      Return(new IrFieldLoad(new IrCast(TupleType, new IrVariantValue(Ref(v), IrVariantTag.Object)), _tupleItems)));
  }

  /// <summary>Two arrays of items one after the other, in a new array.</summary>
  private static IrFunction BuildJoin() {
    var (x, y) = (Local("x", _variants), Local("y", _variants));
    var (n, i, r) = (Local("n", _i32), Local("i", _i32), Local("r", _variants));
    return Function(Join, _variants, [x, y],
      Declare(n, new IrArrayLength(Ref(x))),
      Declare(r, new IrNewArray(_variants, Plus(Ref(n), new IrArrayLength(Ref(y))))),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Ref(n)), new IrStore(Ref(r), Ref(i), new IrArrayLoad(Ref(x), Ref(i))), Increment(i)),
      Assign(i, Int32(0)),
      While(Less(Ref(i), new IrArrayLength(Ref(y))), new IrStore(Ref(r), Plus(Ref(n), Ref(i)), new IrArrayLoad(Ref(y), Ref(i))), Increment(i)),
      Return(Ref(r)));
  }

  /// <summary>
  /// A <c>str</c>, <c>list</c> or <c>tuple</c> repeated: a count that is no index-sized integer raises
  /// <c>OverflowError</c>, one not above zero gives the empty sequence, a result too long the overflow trap.
  /// </summary>
  private static IrFunction BuildRepeat() {
    var (v, n) = (Local("v", _variant), Local("n", _big));
    var (k, size, count, items, total, i, r) = (Local("k", _i32), Local("size", _i32), Local("count", _i32), Local("items", _variants), Local("total", _i32), Local("i", _i32), Local("r", _variants));
    return Function(Repeat, _variant, [v, n],
      If(Any(Less(Ref(n), Big(long.MinValue)), Binary(IrBinaryOp.Greater, Ref(n), Big(long.MaxValue))),
        Throw(IrExceptionClass.OverflowException, Text("cannot fit 'int' into an index-sized integer"))),
      Declare(k, KindOf(v)),
      Declare(size, Int32(0)),
      IfElse(Equal(Ref(k), Int32(KindStr)), [Assign(size, Length(Payload(v, IrVariantTag.String)))], [Assign(size, new IrArrayLength(ItemsOf(v)))]),
      Declare(count, Int32(0)),
      If(All2(Binary(IrBinaryOp.Greater, Ref(n), Big(0)), Unequal(Ref(size), Int32(0))), Assign(count, new IrConvert(_i32, Ref(n), IrConversion.Trap))),
      If(Equal(Ref(k), Int32(KindStr)), Return(Box(IrVariantTag.String, Intrinsic(IrIntrinsicOp.StrRepeat, _str, Payload(v, IrVariantTag.String), Ref(count))))),
      Declare(items, ItemsOf(v)),
      Declare(total, Binary(IrBinaryOp.MultiplyChecked, Ref(size), Ref(count))),
      Declare(r, new IrNewArray(_variants, Ref(total))),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Ref(total)), new IrStore(Ref(r), Ref(i), new IrArrayLoad(Ref(items), Binary(IrBinaryOp.Remainder, Ref(i), Ref(size)))), Increment(i)),
      If(Equal(Ref(k), Int32(KindList)), Return(Box(IrVariantTag.Sequence, Ref(r)))),
      Return(Call(MakeTuple, _variant, Ref(r))));
  }

  #endregion

  #region Arithmetic

  /// <summary>The two operands and their kinds, the start of every binary operator.</summary>
  private static (IrLocal A, IrLocal B, IrLocal KindA, IrLocal KindB, IrStmt[] Start) Operands() {
    var (a, b) = (Local("a", _variant), Local("b", _variant));
    var (ka, kb) = (Local("ka", _i32), Local("kb", _i32));
    return (a, b, ka, kb, [Declare(ka, KindOf(a)), Declare(kb, KindOf(b))]);
  }

  /// <summary>Whether both kinds are integers, a <c>bool</c> or an <c>int</c>.</summary>
  private static IrExpr Integers(IrLocal ka, IrLocal kb) => All2(In(ka, KindBool, KindInt), In(kb, KindBool, KindInt));

  /// <summary>Whether both kinds are numbers, a <c>bool</c>, an <c>int</c> or a <c>float</c>.</summary>
  private static IrExpr Numbers(IrLocal ka, IrLocal kb) => All2(In(ka, KindBool, KindInt, KindFloat), In(kb, KindBool, KindInt, KindFloat));

  /// <summary>
  /// An operator of numbers: of two integers an <c>int</c>, else of the two as floats a <c>float</c>;
  /// then the operator's own cases of other kinds, and for any other pair a <c>TypeError</c>.
  /// </summary>
  private static IrFunction Arithmetic(string name, string symbol, Func<IrExpr, IrExpr, IrExpr> integers, Func<IrExpr, IrExpr, IrExpr> floats,
      Func<IrLocal, IrLocal, IrLocal, IrLocal, IrStmt[]>? others = null) {
    var (a, b, ka, kb, start) = Operands();
    return Function(name, _variant, [a, b], [
      .. start,
      If(Integers(ka, kb), Return(Box(IrVariantTag.BigInt, integers(IntOfValue(a), IntOfValue(b))))),
      If(Numbers(ka, kb), Return(Box(IrVariantTag.F64, floats(FloatOfValue(a), FloatOfValue(b))))),
      .. others?.Invoke(a, b, ka, kb) ?? [],
      Unsupported(Text(symbol), a, b)
    ]);
  }

  /// <summary><c>+</c>: numbers, or the concatenation of two <c>str</c>, two <c>list</c> or two <c>tuple</c>.</summary>
  private static IrFunction BuildAdd() => Arithmetic(Add, "+", Plus, Plus, (a, b, ka, kb) => {
    IrStmt Concatenation(int kind, string type, IrExpr joined) => If(Ir.Equal(Ref(ka), Int32(kind)),
      If(Ir.Equal(Ref(kb), Int32(kind)), Return(joined)),
      TypeError(Text($"can only concatenate {type} (not \""), NameOf(b), Text($"\") to {type}")));
    IrExpr Joined() => Call(Join, _variants, ItemsOf(a), ItemsOf(b));
    return [
      Concatenation(KindStr, "str", Box(IrVariantTag.String, Cat(Payload(a, IrVariantTag.String), Payload(b, IrVariantTag.String)))),
      Concatenation(KindList, "list", Box(IrVariantTag.Sequence, Joined())),
      Concatenation(KindTuple, "tuple", Call(MakeTuple, _variant, Joined()))
    ];
  });

  private static IrFunction BuildSubtract() => Arithmetic(Subtract, "-", Minus, Minus);

  /// <summary><c>*</c>: numbers, or a sequence repeated by an integer on either side.</summary>
  private static IrFunction BuildMultiply() {
    static IrExpr Times(IrExpr x, IrExpr y) => Binary(IrBinaryOp.Multiply, x, y);
    static IrStmt Repetition(IrLocal sequenceKind, IrLocal sequence, IrLocal countKind, IrLocal count) => If(In(sequenceKind, KindStr, KindList, KindTuple),
      If(In(countKind, KindBool, KindInt), Return(Call(Repeat, _variant, Ref(sequence), IntOfValue(count)))),
      TypeError(Text("can't multiply sequence by non-int of type '"), NameOf(count), Text("'")));
    return Arithmetic(Multiply, "*", Times, Times, (a, b, ka, kb) => [Repetition(ka, a, kb, b), Repetition(kb, b, ka, a)]);
  }

  /// <summary><c>/</c>: the correctly rounded quotient of two integers, else of two floats; <c>ZeroDivisionError</c>.</summary>
  private static IrFunction BuildTrueDivide(PythonHelpers numbers) {
    var (a, b, ka, kb, start) = Operands();
    return Function(TrueDivide, _variant, [a, b], [
      .. start,
      If(Integers(ka, kb), Return(Box(IrVariantTag.F64, numbers.TrueDivideInt(IntOfValue(a), IntOfValue(b))))),
      If(Numbers(ka, kb), Return(Box(IrVariantTag.F64, numbers.TrueDivideFloat(FloatOfValue(a), FloatOfValue(b))))),
      Unsupported(Text("/"), a, b)
    ]);
  }

  /// <summary><c>//</c>: rounded towards negative infinity; <c>ZeroDivisionError</c>.</summary>
  private static IrFunction BuildFloorDivide(PythonHelpers numbers)
    => Arithmetic(FloorDivide, "//", (x, y) => numbers.FloorDivideInt(x, y), (x, y) => numbers.FloorDivideFloat(x, y));

  /// <summary><c>%</c>: the formatting of a <c>str</c>, else the remainder with the sign of the divisor; <c>ZeroDivisionError</c>.</summary>
  private static IrFunction BuildModulo(PythonHelpers numbers)
    => Arithmetic(Modulo, "%", (x, y) => numbers.ModuloInt(x, y), (x, y) => numbers.ModuloFloat(x, y),
      (a, b, ka, kb) => [If(Ir.Equal(Ref(ka), Int32(KindStr)), Return(Box(IrVariantTag.String, Call(Format, _str, Payload(a, IrVariantTag.String), Ref(b)))))]);

  /// <summary>
  /// <c>**</c>: of two integers an <c>int</c>, or a <c>float</c> for a negative exponent, as CPython
  /// converts both then; else of two floats, whose negative base to a fractional power raises
  /// <c>ArithmeticError</c> where CPython gives a complex.
  /// </summary>
  private static IrFunction BuildPower(PythonHelpers numbers) {
    var (a, b, ka, kb, start) = Operands();
    var y = Local("y", _big);
    return Function(Power, _variant, [a, b], [
      .. start,
      If(Integers(ka, kb),
        Declare(y, IntOfValue(b)),
        If(Less(Ref(y), Big(0)), Return(Box(IrVariantTag.F64, numbers.PowerFloat(FloatOfValue(a), FloatOfValue(b))))),
        Return(Box(IrVariantTag.BigInt, numbers.PowerInt(IntOfValue(a), Ref(y))))),
      If(Numbers(ka, kb), Return(Box(IrVariantTag.F64, numbers.PowerFloat(FloatOfValue(a), FloatOfValue(b))))),
      Unsupported(Text("** or pow()"), a, b)
    ]);
  }

  /// <summary><c>&amp; | ^</c> by the codes 0 to 2: of two <c>bool</c> a <c>bool</c>, of two integers an <c>int</c>.</summary>
  private static IrFunction BuildBits() {
    var (a, b, ka, kb, start) = Operands();
    var code = Local("code", _i32);
    IrExpr By(IrExpr and, IrExpr or, IrExpr xor) => Choose(Equal(Ref(code), Int32(0)), and, Choose(Equal(Ref(code), Int32(1)), or, xor));
    var (p, q) = (Payload(a, IrVariantTag.Bool), Payload(b, IrVariantTag.Bool));
    var (x, y) = (IntOfValue(a), IntOfValue(b));
    return Function(Bits, _variant, [code, a, b], [
      .. start,
      If(All2(Equal(Ref(ka), Int32(KindBool)), Equal(Ref(kb), Int32(KindBool))),
        Return(Box(IrVariantTag.Bool, By(Binary(IrBinaryOp.LogicalAnd, p, q), Binary(IrBinaryOp.LogicalOr, p, q), Unequal(p, q))))),
      If(Integers(ka, kb), Return(Box(IrVariantTag.BigInt, By(Binary(IrBinaryOp.And, x, y), Binary(IrBinaryOp.Or, x, y), Binary(IrBinaryOp.Xor, x, y))))),
      Unsupported(By(Text("&"), Text("|"), Text("^")), a, b)
    ]);
  }

  /// <summary>The unary <c>-</c>: of an integer an <c>int</c>, of a <c>float</c> a <c>float</c>.</summary>
  private static IrFunction BuildNegate() {
    var (a, k) = (Local("a", _variant), Local("k", _i32));
    return Function(Negate, _variant, [a],
      Declare(k, KindOf(a)),
      If(In(k, KindBool, KindInt), Return(Box(IrVariantTag.BigInt, new IrUnary(IrUnaryOp.Negate, IntOfValue(a))))),
      If(In(k, KindFloat), Return(Box(IrVariantTag.F64, new IrUnary(IrUnaryOp.Negate, Payload(a, IrVariantTag.F64))))),
      BadOperand("-", a));
  }

  /// <summary>The unary <c>+</c>: an integer as an <c>int</c>, a <c>float</c> as it is.</summary>
  private static IrFunction BuildPositive() {
    var (a, k) = (Local("a", _variant), Local("k", _i32));
    return Function(Positive, _variant, [a],
      Declare(k, KindOf(a)),
      If(In(k, KindBool, KindInt), Return(Box(IrVariantTag.BigInt, IntOfValue(a)))),
      If(In(k, KindFloat), Return(Ref(a))),
      BadOperand("+", a));
  }

  /// <summary><c>~</c>: the complement of an integer.</summary>
  private static IrFunction BuildInvert() {
    var (a, k) = (Local("a", _variant), Local("k", _i32));
    return Function(Invert, _variant, [a],
      Declare(k, KindOf(a)),
      If(In(k, KindBool, KindInt), Return(Box(IrVariantTag.BigInt, new IrUnary(IrUnaryOp.BitNot, IntOfValue(a))))),
      BadOperand("~", a));
  }

  #endregion

  #region Truth, equality and order

  /// <summary>A value as a condition: <c>None</c>, zero, a NaN not, an empty <c>str</c>, <c>list</c>, <c>tuple</c> or <c>dict</c> false, anything else true.</summary>
  private static IrFunction BuildTruthy() {
    var (v, k) = (Local("v", _variant), Local("k", _i32));
    return Function(Truthy, _bool, [v],
      Declare(k, KindOf(v)),
      If(Equal(Ref(k), Int32(KindNone)), Return(Bool(false))),
      If(Equal(Ref(k), Int32(KindBool)), Return(Payload(v, IrVariantTag.Bool))),
      If(Equal(Ref(k), Int32(KindInt)), Return(Unequal(IntOfValue(v), Big(0)))),
      If(Equal(Ref(k), Int32(KindFloat)), Return(Unequal(Payload(v, IrVariantTag.F64), Float(0)))),
      If(Equal(Ref(k), Int32(KindStr)), Return(Binary(IrBinaryOp.Greater, Length(Payload(v, IrVariantTag.String)), Int32(0)))),
      If(In(k, KindList, KindTuple), Return(Binary(IrBinaryOp.Greater, new IrArrayLength(ItemsOf(v)), Int32(0)))),
      If(Equal(TagOf(v), Int32((int)IrVariantTag.Map)),
        Return(Binary(IrBinaryOp.Greater, new IrCollection(IrCollectionOp.MapCount, _i32, [Payload(v, IrVariantTag.Map)]), Int32(0)))),
      Return(Bool(true)));
  }

  /// <summary>
  /// <c>==</c>: numbers by their exact values, a <c>str</c> by its code units, two <c>list</c> or two
  /// <c>tuple</c> element by element, <c>None</c> only to itself, an object by identity; values of two
  /// other kinds are unequal.
  /// </summary>
  private static IrFunction BuildEqual(PythonHelpers numbers) {
    var (a, b, ka, kb, start) = Operands();
    var t = Local("t", _i32);
    var (p, q) = (Payload(a, IrVariantTag.F64), Payload(b, IrVariantTag.F64));
    return Function(Eq, _bool, [a, b], [
      .. start,
      If(Integers(ka, kb), Return(Ir.Equal(IntOfValue(a), IntOfValue(b)))),
      If(Numbers(ka, kb),
        If(All2(Ir.Equal(Ref(ka), Int32(KindFloat)), Ir.Equal(Ref(kb), Int32(KindFloat))), Return(Ir.Equal(p, q))),
        If(Ir.Equal(Ref(ka), Int32(KindFloat)), Return(numbers.CompareFloatInt(p, IntOfValue(b), PythonHelpers.Comparisons["Eq"]))),
        Return(numbers.CompareIntFloat(IntOfValue(a), q, PythonHelpers.Comparisons["Eq"]))),
      If(Unequal(Ref(ka), Ref(kb)), Return(Bool(false))),
      If(Ir.Equal(Ref(ka), Int32(KindNone)), Return(Bool(true))),
      If(Ir.Equal(Ref(ka), Int32(KindStr)), Return(Intrinsic(IrIntrinsicOp.StrEquals, _bool, Payload(a, IrVariantTag.String), Payload(b, IrVariantTag.String)))),
      If(In(ka, KindList, KindTuple), Return(Call(SequenceEqual, _bool, ItemsOf(a), ItemsOf(b)))),
      Declare(t, TagOf(a)),
      If(All2(IsTag(t, IrVariantTag.Object), Ir.Equal(TagOf(b), Int32((int)IrVariantTag.Object))),
        Return(new IrReferenceEquals(Payload(a, IrVariantTag.Object), Payload(b, IrVariantTag.Object)))),
      Return(Bool(false))
    ]);
  }

  private static IrFunction BuildSequenceEqual() {
    var (x, y) = (Local("x", _variants), Local("y", _variants));
    var (n, i) = (Local("n", _i32), Local("i", _i32));
    return Function(SequenceEqual, _bool, [x, y],
      Declare(n, new IrArrayLength(Ref(x))),
      If(Unequal(Ref(n), new IrArrayLength(Ref(y))), Return(Bool(false))),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Ref(n)),
        If(Not(Call(Eq, _bool, new IrArrayLoad(Ref(x), Ref(i)), new IrArrayLoad(Ref(y), Ref(i)))), Return(Bool(false))),
        Increment(i)),
      Return(Bool(true)));
  }

  /// <summary>Whether a sign - negative, zero or positive - satisfies a comparison by its code.</summary>
  private static IrFunction BuildOrder() {
    var (code, sign) = (Local("code", _i32), Local("sign", _i32));
    IrStmt Case(int value, IrBinaryOp op) => If(Ir.Equal(Ref(code), Int32(value)), Return(Binary(op, Ref(sign), Int32(0))));
    return Function(Order, _bool, [code, sign],
      Case(0, IrBinaryOp.Less), Case(1, IrBinaryOp.LessOrEqual), Case(2, IrBinaryOp.Greater), Case(3, IrBinaryOp.GreaterOrEqual), Case(4, IrBinaryOp.Equal),
      Return(Unequal(Ref(sign), Int32(0))));
  }

  /// <summary>
  /// A comparison by its code: numbers by their exact values, a NaN unordered; two <c>str</c> by their
  /// code units; two <c>list</c> or two <c>tuple</c> by their first unequal elements, else their lengths;
  /// any other pair of an order raises <c>TypeError</c>.
  /// </summary>
  private static IrFunction BuildCompare(PythonHelpers numbers) {
    var (a, b, ka, kb, start) = Operands();
    var code = Local("code", _i32);
    var (x, y) = (Local("x", _big), Local("y", _big));
    var (p, q) = (Payload(a, IrVariantTag.F64), Payload(b, IrVariantTag.F64));
    IrExpr Code(int value) => Ir.Equal(Ref(code), Int32(value));
    IrExpr OrderOf(IrExpr sign) => Call(Order, _bool, Ref(code), sign);
    var symbol = Choose(Code(0), Text("<"), Choose(Code(1), Text("<="), Choose(Code(2), Text(">"), Text(">="))));
    return Function(Compare, _bool, [code, a, b], [
      If(Code(4), Return(Call(Eq, _bool, Ref(a), Ref(b)))),
      If(Code(5), Return(Not(Call(Eq, _bool, Ref(a), Ref(b))))),
      .. start,
      If(Integers(ka, kb),
        Declare(x, IntOfValue(a)),
        Declare(y, IntOfValue(b)),
        Return(OrderOf(Choose(Less(Ref(x), Ref(y)), Int32(-1), Choose(Ir.Equal(Ref(x), Ref(y)), Int32(0), Int32(1)))))),
      If(Numbers(ka, kb),
        If(All2(Ir.Equal(Ref(ka), Int32(KindFloat)), Ir.Equal(Ref(kb), Int32(KindFloat))),
          Return(Choose(Code(0), Less(p, q), Choose(Code(1), Binary(IrBinaryOp.LessOrEqual, p, q), Choose(Code(2), Binary(IrBinaryOp.Greater, p, q), Binary(IrBinaryOp.GreaterOrEqual, p, q)))))),
        If(Ir.Equal(Ref(ka), Int32(KindFloat)), Return(new IrCall(numbers.CompareFloatInt(p, IntOfValue(b), 0).Function, _bool, [p, IntOfValue(b), Ref(code)]))),
        Return(new IrCall(numbers.CompareIntFloat(IntOfValue(a), q, 0).Function, _bool, [IntOfValue(a), q, Ref(code)]))),
      If(All2(Ir.Equal(Ref(ka), Int32(KindStr)), Ir.Equal(Ref(kb), Int32(KindStr))),
        Return(OrderOf(Intrinsic(IrIntrinsicOp.StrCompareOrdinal, _i32, Payload(a, IrVariantTag.String), Payload(b, IrVariantTag.String))))),
      If(All2(Ir.Equal(Ref(ka), Ref(kb)), In(ka, KindList, KindTuple)), Return(Call(SequenceCompare, _bool, Ref(code), ItemsOf(a), ItemsOf(b)))),
      TypeError(Text("'"), symbol, Text("' not supported between instances of '"), NameOf(a), Text("' and '"), NameOf(b), Text("'"))
    ]);
  }

  private static IrFunction BuildSequenceCompare() {
    var code = Local("code", _i32);
    var (x, y) = (Local("x", _variants), Local("y", _variants));
    var (n, i) = (Local("n", _i32), Local("i", _i32));
    IrExpr At(IrLocal items) => new IrArrayLoad(Ref(items), Ref(i));
    return Function(SequenceCompare, _bool, [code, x, y],
      Declare(n, Intrinsic(IrIntrinsicOp.Min, _i32, new IrArrayLength(Ref(x)), new IrArrayLength(Ref(y)))),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Ref(n)),
        If(Not(Call(Eq, _bool, At(x), At(y))), Return(Call(Compare, _bool, Ref(code), At(x), At(y)))),
        Increment(i)),
      Return(Call(Order, _bool, Ref(code), Minus(new IrArrayLength(Ref(x)), new IrArrayLength(Ref(y))))));
  }

  /// <summary><c>is</c>: <c>None</c> and the two <c>bool</c> are single objects, a <c>list</c> and an object are themselves; numbers, strings and tuples, whose identity CPython leaves to its implementation, are identical where tag and value are.</summary>
  private static IrFunction BuildIs() {
    var (a, b) = (Local("a", _variant), Local("b", _variant));
    var t = Local("t", _i32);
    return Function(Is, _bool, [a, b],
      Declare(t, TagOf(a)),
      If(Unequal(Ref(t), TagOf(b)), Return(Bool(false))),
      If(IsTag(t, IrVariantTag.Null), Return(Bool(true))),
      If(IsTag(t, IrVariantTag.Bool), Return(Ir.Equal(Payload(a, IrVariantTag.Bool), Payload(b, IrVariantTag.Bool)))),
      If(Any([.. _intTags.Select(tag => IsTag(t, tag))]), Return(Ir.Equal(IntOfValue(a), IntOfValue(b)))),
      If(IsTag(t, IrVariantTag.F64), Return(Ir.Equal(Intrinsic(IrIntrinsicOp.FloatBits, IrType.I64, Payload(a, IrVariantTag.F64)), Intrinsic(IrIntrinsicOp.FloatBits, IrType.I64, Payload(b, IrVariantTag.F64))))),
      If(IsTag(t, IrVariantTag.String), Return(Intrinsic(IrIntrinsicOp.StrEquals, _bool, Payload(a, IrVariantTag.String), Payload(b, IrVariantTag.String)))),
      If(IsTag(t, IrVariantTag.Sequence), Return(new IrReferenceEquals(Payload(a, IrVariantTag.Sequence), Payload(b, IrVariantTag.Sequence)))),
      If(IsTag(t, IrVariantTag.Object), Return(new IrReferenceEquals(Payload(a, IrVariantTag.Object), Payload(b, IrVariantTag.Object)))),
      Return(Bool(false)));
  }

  #endregion

  #region Text

  /// <summary><c>str(v)</c>: <c>None</c>, <c>True</c>, the digits of an <c>int</c>, the shortest repr of a <c>float</c>, a <c>str</c> itself, the repr of a sequence.</summary>
  private static IrFunction BuildStr() {
    var (v, k) = (Local("v", _variant), Local("k", _i32));
    return Function(Str, _str, [v],
      Declare(k, KindOf(v)),
      If(Ir.Equal(Ref(k), Int32(KindNone)), Return(Text("None"))),
      If(Ir.Equal(Ref(k), Int32(KindBool)), Return(Choose(Payload(v, IrVariantTag.Bool), Text("True"), Text("False")))),
      If(Ir.Equal(Ref(k), Int32(KindInt)), Return(Call(IntText, _str, IntOfValue(v)))),
      If(Ir.Equal(Ref(k), Int32(KindFloat)), Return(Call(FloatRepr, _str, Payload(v, IrVariantTag.F64)))),
      If(Ir.Equal(Ref(k), Int32(KindStr)), Return(Payload(v, IrVariantTag.String))),
      If(In(k, KindList, KindTuple), Return(Call(Repr, _str, Ref(v)))),
      Return(Cat(Text("<"), NameOf(v), Text(" object>"))));
  }

  /// <summary><c>repr(v)</c>: a <c>str</c> quoted, a <c>list</c> and a <c>tuple</c> of the reprs of their items, anything else its <c>str</c>.</summary>
  private static IrFunction BuildRepr() {
    var (v, k) = (Local("v", _variant), Local("k", _i32));
    var (items, n, i, r) = (Local("items", _variants), Local("n", _i32), Local("i", _i32), Local("r", _str));
    return Function(Repr, _str, [v],
      Declare(k, KindOf(v)),
      If(Ir.Equal(Ref(k), Int32(KindStr)), Return(Call(StrRepr, _str, Payload(v, IrVariantTag.String)))),
      If(Not(In(k, KindList, KindTuple)), Return(Call(Str, _str, Ref(v)))),
      Declare(items, ItemsOf(v)),
      Declare(n, new IrArrayLength(Ref(items))),
      Declare(r, Choose(Ir.Equal(Ref(k), Int32(KindList)), Text("["), Text("("))),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Ref(n)),
        If(Binary(IrBinaryOp.Greater, Ref(i), Int32(0)), Append(r, Text(", "))),
        Append(r, Call(Repr, _str, new IrArrayLoad(Ref(items), Ref(i)))),
        Increment(i)),
      If(All2(Ir.Equal(Ref(k), Int32(KindTuple)), Ir.Equal(Ref(n), Int32(1))), Append(r, Text(","))),
      Return(Cat(Ref(r), Choose(Ir.Equal(Ref(k), Int32(KindList)), Text("]"), Text(")")))));
  }

  /// <summary>The decimal digits of an <c>int</c>, eighteen at a time.</summary>
  private static IrFunction BuildIntText() {
    var n = Local("n", _big);
    var chunk = Big(BigInteger.Pow(10, 18));
    IrExpr Digits(IrExpr value) => Intrinsic(IrIntrinsicOp.FormatEcma, _str, new IrConvert(IrType.I64, value, IrConversion.Wrap));
    return Function(IntText, _str, [n],
      If(Less(Ref(n), Big(0)), Return(Cat(Text("-"), Call(IntText, _str, new IrUnary(IrUnaryOp.Negate, Ref(n)))))),
      If(Less(Ref(n), chunk), Return(Digits(Ref(n)))),
      Return(Cat(Call(IntText, _str, Binary(IrBinaryOp.Divide, Ref(n), chunk)),
        Intrinsic(IrIntrinsicOp.StrPadStart, _str, Digits(Binary(IrBinaryOp.Remainder, Ref(n), chunk)), Int32(18), Text("0")))));
  }

  /// <summary>
  /// <c>repr</c> of a <c>float</c>: the shortest digits that read back as it (those of ECMA-262's
  /// Number::toString, which are the same), in fixed notation while the exponent of the first digit is
  /// from -4 to 15 and with a <c>.0</c> where there is no fraction, otherwise as <c>d.ddde±XX</c>.
  /// </summary>
  private static IrFunction BuildFloatRepr() {
    var x = Local("x", _f64);
    var (s, at, mantissa, power, point, whole, digits, place, size, exponent, body) = (
      Local("s", _str), Local("at", _i32), Local("mantissa", _str), Local("power", _i32), Local("point", _i32), Local("whole", _str),
      Local("digits", _str), Local("place", _i32), Local("size", _i32), Local("exponent", _i32), Local("body", _str));
    IrExpr Zeros(IrExpr count) => Intrinsic(IrIntrinsicOp.StrRepeat, _str, Text("0"), count);
    return Function(FloatRepr, _str, [x],
      If(Intrinsic(IrIntrinsicOp.IsNaN, _bool, Ref(x)), Return(Text("nan"))),
      If(Intrinsic(IrIntrinsicOp.IsInfinity, _bool, Ref(x)), Return(Choose(Less(Ref(x), Float(0)), Text("-inf"), Text("inf")))),
      If(Ir.Equal(Ref(x), Float(0)), Return(Choose(Intrinsic(IrIntrinsicOp.IsNegative, _bool, Ref(x)), Text("-0.0"), Text("0.0")))),
      Declare(s, Intrinsic(IrIntrinsicOp.FormatEcma, _str, Intrinsic(IrIntrinsicOp.Abs, _f64, Ref(x)))),
      Declare(at, Intrinsic(IrIntrinsicOp.StrIndexOf, _i32, Ref(s), Text("e"))),
      Declare(mantissa, Ref(s)),
      Declare(power, Int32(0)),
      If(Binary(IrBinaryOp.GreaterOrEqual, Ref(at), Int32(0)),
        Assign(mantissa, Substring(Ref(s), Int32(0), Ref(at))),
        Assign(power, new IrConvert(_i32, Intrinsic(IrIntrinsicOp.ParseNumberEcma, _f64, Substring(Ref(s), Plus(Ref(at), Int32(1)))), IrConversion.Trap))),
      Declare(point, Intrinsic(IrIntrinsicOp.StrIndexOf, _i32, Ref(mantissa), Text("."))),
      Declare(whole, Ref(mantissa)),
      Declare(digits, Ref(mantissa)),
      If(Binary(IrBinaryOp.GreaterOrEqual, Ref(point), Int32(0)),
        Assign(whole, Substring(Ref(mantissa), Int32(0), Ref(point))),
        Assign(digits, Cat(Ref(whole), Substring(Ref(mantissa), Plus(Ref(point), Int32(1)))))),
      // The number is 0.<digits> times ten to the place, the digits without leading and trailing zeros.
      Declare(place, Plus(Length(Ref(whole)), Ref(power))),
      While(Intrinsic(IrIntrinsicOp.StrStartsWith, _bool, Ref(digits), Text("0")), Assign(digits, Substring(Ref(digits), Int32(1))), Assign(place, Minus(Ref(place), Int32(1)))),
      While(Intrinsic(IrIntrinsicOp.StrEndsWith, _bool, Ref(digits), Text("0")), Assign(digits, Substring(Ref(digits), Int32(0), Minus(Length(Ref(digits)), Int32(1))))),
      Declare(size, Length(Ref(digits))),
      Declare(exponent, Minus(Ref(place), Int32(1))),
      Declare(body, Text("")),
      IfElse(All2(Binary(IrBinaryOp.GreaterOrEqual, Ref(exponent), Int32(-4)), Less(Ref(exponent), Int32(16))), [
        IfElse(Binary(IrBinaryOp.LessOrEqual, Ref(place), Int32(0)), [Assign(body, Cat(Text("0."), Zeros(new IrUnary(IrUnaryOp.Negate, Ref(place))), Ref(digits)))], [
          IfElse(Binary(IrBinaryOp.GreaterOrEqual, Ref(place), Ref(size)), [Assign(body, Cat(Ref(digits), Zeros(Minus(Ref(place), Ref(size))), Text(".0")))], [
            Assign(body, Cat(Substring(Ref(digits), Int32(0), Ref(place)), Text("."), Substring(Ref(digits), Ref(place))))
          ])
        ])
      ], [
        Assign(body, Cat(Substring(Ref(digits), Int32(0), Int32(1)), Choose(Binary(IrBinaryOp.Greater, Ref(size), Int32(1)), Cat(Text("."), Substring(Ref(digits), Int32(1))), Text("")),
          Choose(Less(Ref(exponent), Int32(0)), Text("e-"), Text("e+")),
          Intrinsic(IrIntrinsicOp.StrPadStart, _str, Intrinsic(IrIntrinsicOp.FormatEcma, _str, Intrinsic(IrIntrinsicOp.Abs, _i32, Ref(exponent))), Int32(2), Text("0"))))
      ]),
      Return(Cat(Choose(Less(Ref(x), Float(0)), Text("-"), Text("")), Ref(body))));
  }

  /// <summary>
  /// <c>repr</c> of a <c>str</c>, as CPython's <c>unicode_repr</c> writes it: in single quotes unless it
  /// holds one and no double quote; a backslash, the quote and <c>\n \r \t</c> escaped; any other code
  /// point below the space and U+007F as <c>\xhh</c>; above U+007F, a code point <c>str.isprintable</c>
  /// refuses as <c>\xhh</c>, <c>\uhhhh</c> or <c>\Uhhhhhhhh</c>, the shortest that holds it. A pair of
  /// surrogates is one code point, a lone surrogate one of its own.
  /// </summary>
  private static IrFunction BuildStrRepr() {
    var s = Local("s", _str);
    var (quote, r, i, c, w) = (Local("quote", _i32), Local("r", _str), Local("i", _i32), Local("c", _i32), Local("w", _i32));
    IrExpr Is(char unit) => Ir.Equal(Ref(c), Unit(unit));
    IrExpr AtMost(int limit) => Binary(IrBinaryOp.LessOrEqual, Ref(c), Int32(limit));
    IrStmt Hex(string prefix, int digits)
      => Append(r, Cat(Text(prefix), Intrinsic(IrIntrinsicOp.FormatRadix, _str, Ref(c), Int32(16), Int32(digits), Bool(false), Int32((int)RadixMode.SignMagnitude))));
    static IrBlock Block(params IrStmt[] statements) => new(statements);
    var escaped = new IrIf(Is('\\'), Block(Append(r, Text("\\\\"))), Block(
      new IrIf(Ir.Equal(Ref(c), Ref(quote)), Block(Append(r, Cat(Text("\\"), FromUnit(Ref(quote))))), Block(
        new IrIf(Is('\n'), Block(Append(r, Text("\\n"))), Block(
          new IrIf(Is('\r'), Block(Append(r, Text("\\r"))), Block(
            new IrIf(Is('\t'), Block(Append(r, Text("\\t"))), Block(
              new IrIf(Any(Less(Ref(c), Unit(' ')), Is('\x7f')), Block(Hex("\\x", 2)), Block(
                new IrIf(Any(Less(Ref(c), Unit('\x7f')), Call(Printable, _bool, Ref(c))), Block(Append(r, Substring(Ref(s), Ref(i), Ref(w)))), Block(
                  new IrIf(AtMost(0xFF), Block(Hex("\\x", 2)), Block(
                    new IrIf(AtMost(0xFFFF), Block(Hex("\\u", 4)), Block(Hex("\\U", 8)))))))))))))))))));
    return Function(StrRepr, _str, [s],
      Declare(quote, Choose(All2(Intrinsic(IrIntrinsicOp.StrContains, _bool, Ref(s), Text("'")), Not(Intrinsic(IrIntrinsicOp.StrContains, _bool, Ref(s), Text("\"")))), Unit('"'), Unit('\''))),
      Declare(r, FromUnit(Ref(quote))),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Length(Ref(s))),
        Declare(c, Intrinsic(IrIntrinsicOp.StrCodePointAt, _i32, Ref(s), Ref(i))),
        Declare(w, Intrinsic(IrIntrinsicOp.StrNextCodePoint, _i32, Ref(s), Ref(i))),
        escaped,
        Assign(i, Plus(Ref(i), Ref(w)))),
      Return(Cat(Ref(r), FromUnit(Ref(quote)))));
  }

  /// <summary>
  /// The code points <c>str.isprintable</c> refuses, of the Unicode Character Database 16.0.0 that
  /// CPython 3.14 carries: the low and the high end of each range, the ranges ascending.
  /// </summary>
  public static IrModuleConst NonPrintable { get; } = new("PlyPyNonPrintable", IrType.Array(IrType.I32),
    [.. Syntax.PyUnicode.NonPrintable.SelectMany(range => new long[] { range.Low, range.High })]);

  /// <summary><c>i32 → bool</c>: whether a code point is printable, a binary search of <see cref="NonPrintable"/>.</summary>
  private static IrFunction BuildPrintable() {
    var c = Local("c", _i32);
    var (low, high, middle) = (Local("low", _i32), Local("high", _i32), Local("middle", _i32));
    IrExpr Bound(int end) => new IrArrayLoad(new IrConstRef(NonPrintable), Plus(Binary(IrBinaryOp.Multiply, Ref(middle), Int32(2)), Int32(end)));
    return Function(Printable, _bool, [c],
      Declare(low, Int32(0)),
      Declare(high, Binary(IrBinaryOp.Divide, new IrArrayLength(new IrConstRef(NonPrintable)), Int32(2))),
      While(Less(Ref(low), Ref(high)),
        Declare(middle, Binary(IrBinaryOp.Divide, Plus(Ref(low), Ref(high)), Int32(2))),
        IfElse(Less(Ref(c), Bound(0)), [Assign(high, Ref(middle))], [
          IfElse(Binary(IrBinaryOp.Greater, Ref(c), Bound(1)), [Assign(low, Plus(Ref(middle), Int32(1)))], [Return(Bool(false))])
        ])),
      Return(Bool(true)));
  }

  /// <summary>
  /// <c>str % x</c>: <c>x</c> a <c>tuple</c> of the arguments, else the one argument, which a <c>list</c>
  /// or a <c>dict</c> need not be used as (CPython takes them for mappings); <c>%s</c>, <c>%r</c>, <c>%d</c>,
  /// <c>%i</c> and <c>%%</c>, with no flags, width or precision. Too few arguments, too many and a
  /// <c>%d</c> of no number raise <c>TypeError</c>, a <c>%</c> at the end <c>ValueError</c>, every other
  /// conversion <c>RuntimeError</c>.
  /// </summary>
  private static IrFunction BuildFormat(PythonHelpers numbers) {
    var (format, value) = (Local("format", _str), Local("value", _variant));
    var (args, mapping, n, used, r, i, j, c, v, k) = (Local("args", _variants), Local("mapping", _bool), Local("n", _i32), Local("used", _i32), Local("r", _str),
      Local("i", _i32), Local("j", _i32), Local("c", _i32), Local("v", _variant), Local("k", _i32));
    IrExpr Is(char unit) => Ir.Equal(Ref(c), Unit(unit));
    var character = FromUnit(Ref(c));
    var number = new IrIf(In(k, KindBool, KindInt), new IrBlock([Append(r, Call(IntText, _str, IntOfValue(v)))]), new IrBlock([
      new IrIf(Ir.Equal(Ref(k), Int32(KindFloat)), new IrBlock([Append(r, Call(IntText, _str, numbers.IntOfFloat(Payload(v, IrVariantTag.F64))))]), new IrBlock([
        TypeError(Text("%"), character, Text(" format: a real number is required, not "), NameOf(v))
      ]))
    ]));
    var conversion = new IrIf(Is('s'), new IrBlock([Append(r, Call(Str, _str, Ref(v)))]), new IrBlock([
      new IrIf(Is('r'), new IrBlock([Append(r, Call(Repr, _str, Ref(v)))]), new IrBlock([
        new IrIf(Any(Is('d'), Is('i')), new IrBlock([Declare(k, KindOf(v)), number]), new IrBlock([
          Throw(IrExceptionClass.InvalidOperationException, Cat(Text("the format character '"), character, Text("' is not supported by the translation")))
        ]))
      ]))
    ]));
    return Function(Format, _str, [format, value],
      Declare(args, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _variants, [Ref(value)])),
      If(Ir.Equal(KindOf(value), Int32(KindTuple)), Assign(args, ItemsOf(value))),
      Declare(mapping, Any(Ir.Equal(TagOf(value), Int32((int)IrVariantTag.Sequence)), Ir.Equal(TagOf(value), Int32((int)IrVariantTag.Map)))),
      Declare(n, new IrArrayLength(Ref(args))),
      Declare(used, Int32(0)),
      Declare(r, Text("")),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Length(Ref(format))),
        Declare(j, Intrinsic(IrIntrinsicOp.StrIndexOf, _i32, Ref(format), Text("%"), Ref(i))),
        If(Less(Ref(j), Int32(0)), Append(r, Substring(Ref(format), Ref(i))), new IrBreak()),
        Append(r, Substring(Ref(format), Ref(i), Minus(Ref(j), Ref(i)))),
        If(Binary(IrBinaryOp.GreaterOrEqual, Plus(Ref(j), Int32(1)), Length(Ref(format))), ValueError(Text("incomplete format"))),
        Declare(c, UnitAt(Ref(format), Plus(Ref(j), Int32(1)))),
        Assign(i, Plus(Ref(j), Int32(2))),
        If(Is('%'), Append(r, Text("%")), new IrContinue()),
        If(Binary(IrBinaryOp.GreaterOrEqual, Ref(used), Ref(n)), TypeError(Text("not enough arguments for format string"))),
        Declare(v, new IrArrayLoad(Ref(args), Ref(used))),
        Increment(used),
        conversion),
      If(All2(Less(Ref(used), Ref(n)), Not(Ref(mapping))), TypeError(Text("not all arguments converted during string formatting"))),
      Return(Ref(r)));
  }

  #endregion

  #region Conversions

  /// <summary><c>int(v)</c>: an integer itself, a <c>float</c> towards zero, a <c>str</c> parsed in base 10; anything else raises <c>TypeError</c>.</summary>
  private static IrFunction BuildToInt(PythonHelpers numbers) {
    var (v, k) = (Local("v", _variant), Local("k", _i32));
    return Function(ToInt, _big, [v],
      Declare(k, KindOf(v)),
      If(In(k, KindBool, KindInt), Return(IntOfValue(v))),
      If(Ir.Equal(Ref(k), Int32(KindFloat)), Return(numbers.IntOfFloat(Payload(v, IrVariantTag.F64)))),
      If(Ir.Equal(Ref(k), Int32(KindStr)), Return(Call(ParseInt, _big, Payload(v, IrVariantTag.String)))),
      TypeError(Text("int() argument must be a string, a bytes-like object or a real number, not '"), NameOf(v), Text("'")));
  }

  /// <summary><c>float(v)</c>: a number as a float, a <c>str</c> parsed; anything else raises <c>TypeError</c>.</summary>
  private static IrFunction BuildToFloat() {
    var (v, k) = (Local("v", _variant), Local("k", _i32));
    return Function(ToFloat, _f64, [v],
      Declare(k, KindOf(v)),
      If(In(k, KindBool, KindInt, KindFloat), Return(FloatOfValue(v))),
      If(Ir.Equal(Ref(k), Int32(KindStr)), Return(Call(ParseFloat, _f64, Payload(v, IrVariantTag.String)))),
      TypeError(Text("float() argument must be a string or a real number, not '"), NameOf(v), Text("'")));
  }

  /// <summary>The end of a run of decimal digits from an index, single underscores allowed between two digits; -1 for an underscore that ends it.</summary>
  private static IrFunction BuildDigits() {
    var (s, i) = (Local("s", _str), Local("i", _i32));
    var (last, c) = (Local("last", _i32), Local("c", _i32));
    return Function(Digits, _i32, [s, i],
      // 0 at the start, 1 after a digit, 2 after an underscore.
      Declare(last, Int32(0)),
      While(Less(Ref(i), Length(Ref(s))),
        Declare(c, UnitAt(Ref(s), Ref(i))),
        IfElse(All2(Binary(IrBinaryOp.GreaterOrEqual, Ref(c), Unit('0')), Binary(IrBinaryOp.LessOrEqual, Ref(c), Unit('9'))), [Assign(last, Int32(1))], [
          IfElse(All2(Ir.Equal(Ref(c), Unit('_')), Ir.Equal(Ref(last), Int32(1))), [Assign(last, Int32(2))], [new IrBreak()])
        ]),
        Increment(i)),
      If(Ir.Equal(Ref(last), Int32(2)), Return(Int32(-1))),
      Return(Ref(i)));
  }

  /// <summary><c>int(s)</c> of a <c>str</c>: white space around, a sign, digits with single underscores between them; anything else raises <c>ValueError</c>.</summary>
  private static IrFunction BuildParseInt() {
    var s = Local("s", _str);
    var (t, n, i, negative, end, r, c) = (Local("t", _str), Local("n", _i32), Local("i", _i32), Local("negative", _bool), Local("end", _i32), Local("r", _big), Local("c", _i32));
    return Function(ParseInt, _big, [s],
      Declare(t, Intrinsic(IrIntrinsicOp.StrTrim, _str, Ref(s), StringOperations.Set(WhitespaceSet.DotNet))),
      Declare(n, Length(Ref(t))),
      Declare(i, Int32(0)),
      Declare(negative, Bool(false)),
      If(All2(Binary(IrBinaryOp.Greater, Ref(n), Int32(0)), Any(Ir.Equal(UnitAt(Ref(t), Int32(0)), Unit('+')), Ir.Equal(UnitAt(Ref(t), Int32(0)), Unit('-')))),
        Assign(negative, Ir.Equal(UnitAt(Ref(t), Int32(0)), Unit('-'))),
        Assign(i, Int32(1))),
      Declare(end, Call(Digits, _i32, Ref(t), Ref(i))),
      If(Any(Binary(IrBinaryOp.LessOrEqual, Ref(end), Ref(i)), Unequal(Ref(end), Ref(n))),
        ValueError(Cat(Text("invalid literal for int() with base 10: "), Call(StrRepr, _str, Ref(s))))),
      Declare(r, Big(0)),
      While(Less(Ref(i), Ref(n)),
        Declare(c, UnitAt(Ref(t), Ref(i))),
        If(Unequal(Ref(c), Unit('_')), Assign(r, Plus(Binary(IrBinaryOp.Multiply, Ref(r), Big(10)), Exact(Minus(Ref(c), Int32('0')))))),
        Increment(i)),
      Return(Choose(Ref(negative), new IrUnary(IrUnaryOp.Negate, Ref(r)), Ref(r))));
  }

  /// <summary>
  /// <c>float(s)</c> of a <c>str</c>: white space around, a sign, then <c>inf</c>, <c>infinity</c> or
  /// <c>nan</c> in any case, or digits with an optional fraction and exponent, single underscores between
  /// digits; read as the nearest float. Anything else raises <c>ValueError</c>.
  /// </summary>
  private static IrFunction BuildParseFloat() {
    var s = Local("s", _str);
    var (t, n, i, word, end, digits, j) = (Local("t", _str), Local("n", _i32), Local("i", _i32), Local("word", _str), Local("end", _i32), Local("digits", _i32), Local("j", _i32));
    IrExpr At(IrExpr index) => UnitAt(Ref(t), index);
    IrExpr Within(IrLocal index) => Less(Ref(index), Ref(n));
    var invalid = ValueError(Cat(Text("could not convert string to float: "), Call(StrRepr, _str, Ref(s))));
    var negative = All2(Binary(IrBinaryOp.Greater, Ref(n), Int32(0)), Ir.Equal(At(Int32(0)), Unit('-')));
    return Function(ParseFloat, _f64, [s],
      Declare(t, Intrinsic(IrIntrinsicOp.StrTrim, _str, Ref(s), StringOperations.Set(WhitespaceSet.DotNet))),
      Declare(n, Length(Ref(t))),
      Declare(i, Int32(0)),
      If(All2(Binary(IrBinaryOp.Greater, Ref(n), Int32(0)), Any(Ir.Equal(At(Int32(0)), Unit('+')), Ir.Equal(At(Int32(0)), Unit('-')))), Assign(i, Int32(1))),
      Declare(word, Call(Lower, _str, Substring(Ref(t), Ref(i)))),
      If(Any(Intrinsic(IrIntrinsicOp.StrEquals, _bool, Ref(word), Text("inf")), Intrinsic(IrIntrinsicOp.StrEquals, _bool, Ref(word), Text("infinity"))),
        Return(Choose(negative, Float(double.NegativeInfinity), Float(double.PositiveInfinity)))),
      If(Intrinsic(IrIntrinsicOp.StrEquals, _bool, Ref(word), Text("nan")), Return(Float(double.NaN))),
      Declare(end, Call(Digits, _i32, Ref(t), Ref(i))),
      If(Less(Ref(end), Int32(0)), invalid),
      Declare(digits, Minus(Ref(end), Ref(i))),
      Declare(j, Ref(end)),
      If(All2(Within(j), Ir.Equal(At(Ref(j)), Unit('.'))),
        Assign(end, Call(Digits, _i32, Ref(t), Plus(Ref(j), Int32(1)))),
        If(Less(Ref(end), Int32(0)), invalid),
        Assign(digits, Plus(Ref(digits), Minus(Ref(end), Plus(Ref(j), Int32(1))))),
        Assign(j, Ref(end))),
      If(Ir.Equal(Ref(digits), Int32(0)), invalid),
      If(All2(Within(j), Any(Ir.Equal(At(Ref(j)), Unit('e')), Ir.Equal(At(Ref(j)), Unit('E')))),
        Increment(j),
        If(All2(Within(j), Any(Ir.Equal(At(Ref(j)), Unit('+')), Ir.Equal(At(Ref(j)), Unit('-')))), Increment(j)),
        Assign(end, Call(Digits, _i32, Ref(t), Ref(j))),
        If(Binary(IrBinaryOp.LessOrEqual, Ref(end), Ref(j)), invalid),
        Assign(j, Ref(end))),
      If(Unequal(Ref(j), Ref(n)), invalid),
      Return(Intrinsic(IrIntrinsicOp.ParseNumberEcma, _f64, Intrinsic(IrIntrinsicOp.StrReplaceAll, _str, Ref(t), Text("_"), Text("")))));
  }

  /// <summary>A text with its ASCII capitals made small.</summary>
  private static IrFunction BuildLower() {
    var s = Local("s", _str);
    var (r, i, c) = (Local("r", _str), Local("i", _i32), Local("c", _i32));
    return Function(Lower, _str, [s],
      Declare(r, Text("")),
      Declare(i, Int32(0)),
      While(Less(Ref(i), Length(Ref(s))),
        Declare(c, UnitAt(Ref(s), Ref(i))),
        If(All2(Binary(IrBinaryOp.GreaterOrEqual, Ref(c), Unit('A')), Binary(IrBinaryOp.LessOrEqual, Ref(c), Unit('Z'))), Assign(c, Plus(Ref(c), Int32(32)))),
        Append(r, FromUnit(Ref(c))),
        Increment(i)),
      Return(Ref(r)));
  }

  #endregion

}
