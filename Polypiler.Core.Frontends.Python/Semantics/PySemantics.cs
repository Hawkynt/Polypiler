using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Semantics;

/// <summary>The kinds of Python value an element of the lattice allows.</summary>
[Flags]
internal enum PyKinds {

  /// <summary>No value.</summary>
  None = 0,

  /// <summary><c>None</c>.</summary>
  NoneValue = 1,

  /// <summary>A <c>bool</c>.</summary>
  Bool = 2,

  /// <summary>An <c>int</c>.</summary>
  Int = 4,

  /// <summary>A <c>float</c>.</summary>
  Float = 8,

  /// <summary>A <c>str</c>.</summary>
  Str = 16,

  /// <summary>A <c>list</c>.</summary>
  List = 32,

  /// <summary>A <c>tuple</c>.</summary>
  Tuple = 64,

  /// <summary>Any other value: a <c>dict</c>, an object, a function.</summary>
  Other = 128,

  /// <summary>Any value.</summary>
  Any = NoneValue | Bool | Int | Float | Str | List | Tuple | Other

}

/// <summary>
/// Python's semantics table (#1594, ADR 0300 decision 4): the operators of the Python Language Reference
/// §6 as data over the lattice, the typed IR of the pairs that have one, and the helpers of
/// <see cref="PyHelpers"/> for the rest. Python converts nothing implicitly: a <c>bool</c> is an
/// <c>int</c>, an <c>int</c> meets a <c>float</c> as a float, and every other mixture raises
/// <c>TypeError</c>. Every exact integer type is an <c>int</c>, so two of them join to the IR's
/// arbitrary-precision integer; <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c> are told apart by
/// <c>type()</c>, so any two of them join to a union. <c>None</c> is the missing value.
/// </summary>
public sealed class PySemantics : IDynamicSemantics {

  private PySemantics() { }

  /// <summary>The table.</summary>
  public static PySemantics Instance { get; } = new();

  /// <inheritdoc/>
  public string Language => "python";

  /// <inheritdoc/>
  public IJoinPolicy Joins => IntegerJoins.Instance;

  /// <summary>The trap of a <c>TypeError</c>: the IR's invalid cast, whose class is the one <c>TypeError</c> stands for.</summary>
  public static DynamicTrap TypeError { get; } = new(IrTrap.InvalidCast, null);

  /// <summary>The trap of a <c>ZeroDivisionError</c>.</summary>
  public static DynamicTrap ZeroDivisionError { get; } = new(IrTrap.DivideByZero, null);

  /// <summary>The trap of an <c>OverflowError</c>: an <c>int</c> beyond a float or an index, a float power beyond range.</summary>
  public static DynamicTrap OverflowError { get; } = new(IrTrap.IntegerOverflow, null);

  /// <summary>The trap of a <c>ValueError</c> of a text that is no number.</summary>
  public static DynamicTrap ValueError { get; } = new(IrTrap.InvalidFormat, null);

  /// <summary>Every two integer types join to the arbitrary-precision integer: Python has one <c>int</c>.</summary>
  private sealed class IntegerJoins : IJoinPolicy {

    public static IntegerJoins Instance { get; } = new();

    public IrType? Join(IrType left, IrType right) => IsInteger(left) && IsInteger(right) ? IrType.BigInt : null;

  }

  private static bool IsInteger(IrType type) => type.IsBigInt || (type.IsInteger && !type.IsEnum);

  #region Elements and kinds

  private const PyKinds Integers = PyKinds.Bool | PyKinds.Int;
  private const PyKinds Numbers = Integers | PyKinds.Float;
  private const PyKinds Sequences = PyKinds.Str | PyKinds.List | PyKinds.Tuple;

  /// <summary>The kinds an element allows.</summary>
  internal static PyKinds Kinds(DynamicType type) => type switch {
    DynamicNothing => PyKinds.None,
    DynamicExact exact => (exact.Tag ?? IrVariants.TagOf(exact.Type)) switch {
      IrVariantTag.Sequence => PyKinds.List,
      // A 64-bit tag is no Python value: the helpers read it as another type, so JavaScript needs no form of it.
      IrVariantTag.Map or IrVariantTag.Function or IrVariantTag.I64 => PyKinds.Other,
      IrVariantTag.Object => exact.Type == PyHelpers.TupleType ? PyKinds.Tuple : exact.Type == IrVariants.RootObjectType ? PyKinds.Tuple | PyKinds.Other : PyKinds.Other,
      _ => exact.Type switch {
        { Kind: IrTypeKind.Bool } => PyKinds.Bool,
        { IsString: true } => PyKinds.Str,
        { Kind: IrTypeKind.F64 } => PyKinds.Float,
        var other when IsInteger(other) => PyKinds.Int,
        _ => PyKinds.Other
      }
    },
    DynamicNominal nominal => ReferenceEquals(nominal.Declaration, PyHelpers.TupleClass) ? PyKinds.Tuple : PyKinds.Other,
    DynamicOptional optional => Kinds(optional.Value)
      | ((optional.Missing & DynamicMissing.Null) != 0 ? PyKinds.NoneValue : PyKinds.None)
      | ((optional.Missing & ~DynamicMissing.Null) != 0 ? PyKinds.Other : PyKinds.None),
    DynamicUnion union => union.Members.Aggregate(PyKinds.None, (kinds, member) => kinds | Kinds(member)),
    _ => PyKinds.Any
  };

  /// <summary>The element of a set of kinds: each kind exact, <c>None</c> missing, another kind a variant.</summary>
  internal static DynamicType Element(PyKinds kinds) {
    if ((kinds & PyKinds.Other) != PyKinds.None)
      return DynamicType.Variant;
    var members = Each(kinds & ~PyKinds.NoneValue).Select(Kind).ToArray();
    return DynamicType.Optional(DynamicType.Union(IntegerJoins.Instance, members), (kinds & PyKinds.NoneValue) != 0 ? DynamicMissing.Null : DynamicMissing.None);
  }

  /// <summary>The element of one kind of value.</summary>
  private static DynamicType Kind(PyKinds kind) => kind switch {
    PyKinds.Bool => DynamicType.Exact(IrType.Bool),
    PyKinds.Int => DynamicType.Exact(IrType.BigInt),
    PyKinds.Float => DynamicType.Exact(IrType.F64),
    PyKinds.Str => DynamicType.Exact(IrType.String),
    PyKinds.List => DynamicType.OfTag(IrVariantTag.Sequence),
    _ => DynamicType.Exact(PyHelpers.TupleType)
  };

  /// <summary>The single kinds of a set.</summary>
  private static IEnumerable<PyKinds> Each(PyKinds kinds) => Enum.GetValues<PyKinds>().Where(kind => kind is not (PyKinds.None or PyKinds.Any) && (kinds & kind) != 0);

  private static bool Has(PyKinds set, PyKinds kind) => (set & kind) == kind && kind != PyKinds.None;

  private static bool Within(PyKinds kind, PyKinds set) => kind != PyKinds.None && (kind & ~set) == PyKinds.None;

  #endregion

  /// <summary>The kinds an operation on one kind of value, or one pair, gives; <see cref="PyKinds.None"/> where it raises <c>TypeError</c>.</summary>
  internal static PyKinds Pair(DynamicOperation operation, PyKinds a, PyKinds b) => operation switch {
    DynamicOperation.Add when Within(a, Integers) && Within(b, Integers) => PyKinds.Int,
    DynamicOperation.Add when Within(a, Numbers) && Within(b, Numbers) => PyKinds.Float,
    DynamicOperation.Add when a == b && Within(a, Sequences) => a,
    DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.IntegerDivide or DynamicOperation.Modulo
      when Within(a, Integers) && Within(b, Integers) => PyKinds.Int,
    DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.IntegerDivide or DynamicOperation.Modulo or DynamicOperation.Divide
      when Within(a, Numbers) && Within(b, Numbers) => PyKinds.Float,
    DynamicOperation.Multiply when Within(a, Sequences) && Within(b, Integers) => a,
    DynamicOperation.Multiply when Within(a, Integers) && Within(b, Sequences) => b,
    DynamicOperation.Modulo when a == PyKinds.Str => PyKinds.Str,
    // A negative exponent makes a float of two integers.
    DynamicOperation.Power when Within(a, Integers) && Within(b, Integers) => PyKinds.Int | PyKinds.Float,
    DynamicOperation.Power when Within(a, Numbers) && Within(b, Numbers) => PyKinds.Float,
    DynamicOperation.And or DynamicOperation.Or or DynamicOperation.Xor when a == PyKinds.Bool && b == PyKinds.Bool => PyKinds.Bool,
    DynamicOperation.And or DynamicOperation.Or or DynamicOperation.Xor when Within(a, Integers) && Within(b, Integers) => PyKinds.Int,
    DynamicOperation.Negate or DynamicOperation.Not when Within(a, Integers) => PyKinds.Int,
    DynamicOperation.Negate when a == PyKinds.Float => PyKinds.Float,
    _ => PyKinds.None
  };

  /// <summary>Whether a comparison of an order can compare two kinds of value without a <c>TypeError</c> of its own: numbers, or two of a kind of sequence, whose items may still raise one.</summary>
  private static bool Ordered(PyKinds a, PyKinds b) => (Within(a, Numbers) && Within(b, Numbers)) || (a == b && Within(a, Sequences));

  private static bool IsBinary(DynamicOperation operation) => operation is DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply
    or DynamicOperation.Divide or DynamicOperation.IntegerDivide or DynamicOperation.Modulo or DynamicOperation.Power
    or DynamicOperation.And or DynamicOperation.Or or DynamicOperation.Xor;

  private static bool IsOrder(DynamicOperation operation) => operation is DynamicOperation.Less or DynamicOperation.LessOrEqual or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual;

  /// <summary>The kinds every pair of single kinds of two sets gives, and whether any pair raises <c>TypeError</c>.</summary>
  private static (PyKinds Kinds, bool Raises) Pairs(DynamicOperation operation, PyKinds left, PyKinds right) {
    var (kinds, raises) = (PyKinds.None, false);
    var unary = operation is DynamicOperation.Negate or DynamicOperation.Not;
    foreach (var a in Each(left))
      foreach (var b in unary ? [PyKinds.None] : Each(right)) {
        var result = Pair(operation, a, b);
        kinds |= result;
        raises |= result == PyKinds.None;
      }

    return (kinds, raises);
  }

  /// <inheritdoc/>
  public DynamicType Result(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    switch (operation) {
      case DynamicOperation.Truthiness or DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual:
        return DynamicType.Exact(IrType.Bool);
      case DynamicOperation.ToNumber:
        return DynamicType.Exact(IrType.F64);
      case DynamicOperation.ToString:
        return DynamicType.Exact(IrType.String);
      case var _ when IsBinary(operation) || operation is DynamicOperation.Negate or DynamicOperation.Not:
        var (a, b) = (Kinds(left), Kinds(right));
        // A str formats whatever it is given.
        if (operation == DynamicOperation.Modulo && a == PyKinds.Str)
          return DynamicType.Exact(IrType.String);
        return Has(a | b, PyKinds.Other) ? DynamicType.Variant : Element(Pairs(operation, a, b).Kinds);
      default:
        return DynamicType.Variant;
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// A pair of kinds the operator does not take raises <c>TypeError</c>, as does a value the table knows
  /// nothing of; else a division, a remainder or a power of numbers may raise <c>ZeroDivisionError</c>,
  /// an <c>int</c> met with a <c>float</c> or a repetition <c>OverflowError</c>, and a text read as a
  /// number <c>ValueError</c>. <c>==</c>, <c>!=</c>, a value as a condition and <c>str()</c> never fail.
  /// </remarks>
  public DynamicTrap Trap(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    var (a, b) = (Kinds(left), Kinds(right));
    var both = a | b;
    switch (operation) {
      case DynamicOperation.Truthiness or DynamicOperation.ToString or DynamicOperation.Equal or DynamicOperation.NotEqual:
        return DynamicTrap.None;
      case DynamicOperation.ToNumber:
        return (a & ~(Numbers | PyKinds.Str)) != PyKinds.None ? TypeError
          : Has(a, PyKinds.Str) ? ValueError
          : Has(a, PyKinds.Int) ? OverflowError
          : DynamicTrap.None;
      case var _ when IsOrder(operation):
        // Every pair of the two sets must be of numbers or of one kind of sequence, and items of lists and tuples may be unordered.
        return Each(a).Any(x => Each(b).Any(y => !Ordered(x, y))) || (both & (PyKinds.List | PyKinds.Tuple)) != PyKinds.None ? TypeError : DynamicTrap.None;
      case var _ when IsBinary(operation) || operation is DynamicOperation.Negate or DynamicOperation.Not:
        if (Has(both, PyKinds.Other) || Pairs(operation, a, b).Raises || (operation == DynamicOperation.Modulo && Has(a, PyKinds.Str)))
          return TypeError;
        if (operation is DynamicOperation.Divide or DynamicOperation.IntegerDivide or DynamicOperation.Modulo or DynamicOperation.Power)
          return ZeroDivisionError;
        return (Has(both, PyKinds.Int) && Has(both, PyKinds.Float)) || (operation == DynamicOperation.Multiply && (both & Sequences) != PyKinds.None) ? OverflowError : DynamicTrap.None;
      default:
        return TypeError;
    }
  }

  /// <inheritdoc/>
  public IrExpr? Expand(DynamicOperation operation, IrExpr left, DynamicType leftType, IrExpr? right, DynamicType rightType) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(leftType);
    ArgumentNullException.ThrowIfNull(rightType);
    if (this.Result(operation, leftType, rightType) is not DynamicExact)
      return null;

    var a = leftType as DynamicExact;
    var b = rightType as DynamicExact;
    bool Integer(DynamicExact? element) => element is { Tag: null or IrVariantTag.BigInt or IrVariantTag.I32 or IrVariantTag.I16 or IrVariantTag.U8 } && IsInteger(element.Type);
    bool Real(DynamicExact? element) => element is { Type.Kind: IrTypeKind.F64, Tag: null or IrVariantTag.F64 };
    bool Text(DynamicExact? element) => element is { Type.IsString: true };
    switch (operation) {
      case DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply when Integer(a) && Integer(b):
        return new IrBinary(Arithmetic(operation), Big(left), Big(right!));
      case DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply when Real(a) && Real(b):
        return new IrBinary(Arithmetic(operation), left, right!);
      case DynamicOperation.Add when Text(a) && Text(b):
        return new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right!]);
      case var _ when Comparison(operation) is { } op && Integer(a) && Integer(b):
        return new IrBinary(op, Big(left), Big(right!));
      case var _ when Comparison(operation) is { } op && Real(a) && Real(b):
        return new IrBinary(op, left, right!);
      case DynamicOperation.Equal when Text(a) && Text(b):
        return new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right!]);
      case DynamicOperation.NotEqual when Text(a) && Text(b):
        return new IrUnary(IrUnaryOp.LogicalNot, new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right!]));
      case var _ when IsOrder(operation) && Text(a) && Text(b):
        return new IrBinary(Comparison(operation)!.Value, new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [left, right!]), new IrConst(IrType.I32, 0));
      case DynamicOperation.Negate when Integer(a):
        return new IrUnary(IrUnaryOp.Negate, Big(left));
      case DynamicOperation.Negate when Real(a):
        return new IrUnary(IrUnaryOp.Negate, left);
      case DynamicOperation.Truthiness when a is { Type.Kind: IrTypeKind.Bool }:
        return left;
      case DynamicOperation.Truthiness when Integer(a):
        return new IrBinary(IrBinaryOp.NotEqual, Big(left), new IrBigConst(0));
      case DynamicOperation.Truthiness when Real(a):
        return new IrBinary(IrBinaryOp.NotEqual, left, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(0.0)));
      case DynamicOperation.Truthiness when Text(a):
        return new IrBinary(IrBinaryOp.Greater, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [left]), new IrConst(IrType.I32, 0));
      case DynamicOperation.ToNumber when Real(a):
        return left;
      case DynamicOperation.ToString when Text(a):
        return left;
      default:
        return null;
    }
  }

  /// <summary>An integer as Python's <c>int</c>: the arbitrary-precision integer, a narrower one converted exactly.</summary>
  private static IrExpr Big(IrExpr value) => value.Type.IsBigInt ? value : new IrConvert(IrType.BigInt, value, IrConversion.Wrap);

  private static IrBinaryOp Arithmetic(DynamicOperation operation) => operation switch {
    DynamicOperation.Add => IrBinaryOp.Add,
    DynamicOperation.Subtract => IrBinaryOp.Subtract,
    _ => IrBinaryOp.Multiply
  };

  private static IrBinaryOp? Comparison(DynamicOperation operation) => operation switch {
    DynamicOperation.Equal => IrBinaryOp.Equal,
    DynamicOperation.NotEqual => IrBinaryOp.NotEqual,
    DynamicOperation.Less => IrBinaryOp.Less,
    DynamicOperation.LessOrEqual => IrBinaryOp.LessOrEqual,
    DynamicOperation.Greater => IrBinaryOp.Greater,
    DynamicOperation.GreaterOrEqual => IrBinaryOp.GreaterOrEqual,
    _ => null
  };

  /// <summary>The operations of the helpers that take two operands, by their names.</summary>
  private static readonly Dictionary<string, DynamicOperation> _binary = new(StringComparer.Ordinal) {
    [PyHelpers.Add] = DynamicOperation.Add,
    [PyHelpers.Subtract] = DynamicOperation.Subtract,
    [PyHelpers.Multiply] = DynamicOperation.Multiply,
    [PyHelpers.TrueDivide] = DynamicOperation.Divide,
    [PyHelpers.FloorDivide] = DynamicOperation.IntegerDivide,
    [PyHelpers.Modulo] = DynamicOperation.Modulo,
    [PyHelpers.Power] = DynamicOperation.Power,
    [PyHelpers.Eq] = DynamicOperation.Equal
  };

  /// <summary>The operations of the helpers that take one operand, by their names.</summary>
  private static readonly Dictionary<string, DynamicOperation> _unary = new(StringComparer.Ordinal) {
    [PyHelpers.Negate] = DynamicOperation.Negate,
    [PyHelpers.Invert] = DynamicOperation.Not,
    [PyHelpers.Truthy] = DynamicOperation.Truthiness,
    [PyHelpers.ToFloat] = DynamicOperation.ToNumber,
    [PyHelpers.Str] = DynamicOperation.ToString
  };

  private static readonly DynamicOperation[] _compared = [
    DynamicOperation.Less, DynamicOperation.LessOrEqual, DynamicOperation.Greater, DynamicOperation.GreaterOrEqual, DynamicOperation.Equal, DynamicOperation.NotEqual
  ];

  private static readonly DynamicOperation[] _bits = [DynamicOperation.And, DynamicOperation.Or, DynamicOperation.Xor];

  /// <inheritdoc/>
  public DynamicCall? Classify(IrExpr expression) {
    ArgumentNullException.ThrowIfNull(expression);
    return expression switch {
      IrCall { Function: PyHelpers.Compare, Arguments: [IrConst { Value: >= 0 and < 6 } code, var a, var b] } => new(_compared[code.Value], a, b),
      IrCall { Function: PyHelpers.Bits, Arguments: [IrConst { Value: >= 0 and < 3 } code, var a, var b] } => new(_bits[code.Value], a, b),
      IrCall { Function: var name, Arguments: [var a, var b] } when _binary.TryGetValue(name, out var operation) => new(operation, a, b),
      IrCall { Function: var name, Arguments: [var a] } when _unary.TryGetValue(name, out var operation) => new(operation, a, null),
      _ => null
    };
  }

  /// <inheritdoc/>
  public bool IsHelper(string function) => PyHelpers.IsHelper(function);

  /// <inheritdoc/>
  public string Name(DynamicExact element) {
    ArgumentNullException.ThrowIfNull(element);
    return Kinds(element) switch {
      PyKinds.Bool => "bool",
      PyKinds.Int => "int",
      PyKinds.Float => "float",
      PyKinds.Str => "str",
      PyKinds.List => "list",
      PyKinds.Tuple => "tuple",
      _ => element.Type.ToString()
    };
  }

}
