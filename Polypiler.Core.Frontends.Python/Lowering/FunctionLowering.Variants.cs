using System.Collections.Generic;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// Values of several types (#1594): a name that holds values of several of the types <c>None</c>,
/// <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c> is the IR's variant, every operation on it a
/// call of a helper of Python's semantics table (<see cref="PyHelpers"/>), which the shared framework
/// replaces by typed IR where the program proves the types.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>The helper of each arithmetic operator on a variant.</summary>
  private static readonly Dictionary<string, string> _variantOperators = new() {
    ["Add"] = PyHelpers.Add, ["Sub"] = PyHelpers.Subtract, ["Mult"] = PyHelpers.Multiply, ["Div"] = PyHelpers.TrueDivide,
    ["FloorDiv"] = PyHelpers.FloorDivide, ["Mod"] = PyHelpers.Modulo, ["Pow"] = PyHelpers.Power
  };

  /// <summary>The code <see cref="PyHelpers.Bits"/> takes for each bitwise operator.</summary>
  private static readonly Dictionary<string, int> _variantBits = new() { ["BitAnd"] = 0, ["BitOr"] = 1, ["BitXor"] = 2 };

  /// <summary>The code <see cref="PyHelpers.Compare"/> takes for each ordering.</summary>
  private static readonly Dictionary<string, int> _variantOrders = new() { ["Lt"] = 0, ["LtE"] = 1, ["Gt"] = 2, ["GtE"] = 3 };

  /// <summary>Whether a value is of several types.</summary>
  private static bool IsVariant((IrExpr Value, PyType Type) value) => value.Type.Kind == PyKind.Variant;

  /// <summary>A call of a helper of the semantics table.</summary>
  private IrExpr Helper(string name, IrType type, params IrExpr[] arguments) => this.Effect(new IrCall(name, type, arguments));

  /// <summary>
  /// A value as a variant: tagged with its type, an <c>int</c> as the arbitrary-precision integer,
  /// <c>None</c> as the empty variant, an optional as its value or the empty variant.
  /// </summary>
  private IrExpr Boxed((IrExpr Value, PyType Type) value, PyNode at) {
    switch (value.Type.Kind) {
      case PyKind.Variant:
        return value.Value;
      case PyKind.None:
        return new IrVariantOf(IrVariantTag.Null, null);
      case PyKind.Bool:
        return new IrVariantOf(IrVariantTag.Bool, value.Value);
      case PyKind.Int:
        return new IrVariantOf(IrVariantTag.BigInt, value.Value);
      case PyKind.Float:
        return new IrVariantOf(IrVariantTag.F64, value.Value);
      case PyKind.Str:
        return new IrVariantOf(IrVariantTag.String, value.Value);
      case PyKind.Optional when PyTypes.Dynamic(value.Type):
        var kept = this.Kept(at, value, this._effects);
        IrExpr inner = new IrUnwrap(kept.Value);
        var held = (inner.Type == PyTypes.Ir(kept.Type.Element!) ? inner : Convert(PyTypes.Ir(kept.Type.Element!), inner), kept.Type.Element!);
        return Choose(new IrIsNone(kept.Value), new IrVariantOf(IrVariantTag.Null, null), this.Boxed(held, at));
      default:
        throw this.Refuse(at, PythonFrontend.MixedKindsDescriptor, $"'{this.Quote(at)}' gives a value of the type {value.Type} where one of several types is held");
    }
  }

  /// <summary>An arithmetic or bitwise operator of which an operand is of several types: the helper computes it, raising <c>TypeError</c> where CPython does.</summary>
  private (IrExpr, PyType) VariantOperation(PyNode node, string op, (IrExpr Value, PyType Type) left, (IrExpr Value, PyType Type) right) {
    var (a, b) = (this.Boxed(left, node), this.Boxed(right, node));
    if (_variantOperators.TryGetValue(op, out var helper))
      return (this.Helper(helper, IrType.Variant, a, b), PyType.Variant);

    if (_variantBits.TryGetValue(op, out var code))
      return (this.Helper(PyHelpers.Bits, IrType.Variant, Int32(code), a, b), PyType.Variant);

    throw this.Unsupported(node, $"{_symbols.GetValueOrDefault(op, op)} of a value of several types");
  }

  /// <summary>A unary operator on a value of several types.</summary>
  private (IrExpr, PyType) VariantUnary(PyNode node, string op, (IrExpr Value, PyType Type) operand) => op switch {
    "Not" => (Not(this.Truth(operand)), PyType.Bool),
    "USub" => (this.Helper(PyHelpers.Negate, IrType.Variant, operand.Value), PyType.Variant),
    "UAdd" => (this.Helper(PyHelpers.Positive, IrType.Variant, operand.Value), PyType.Variant),
    _ => (this.Helper(PyHelpers.Invert, IrType.Variant, operand.Value), PyType.Variant)
  };

  /// <summary>A comparison of which an operand is of several types: <c>is</c>, <c>==</c> and the orderings by the helpers; <c>in</c> is refused.</summary>
  private IrExpr VariantComparison(PyNode node, string op, (IrExpr Value, PyType Type) left, (IrExpr Value, PyType Type) right) {
    if (op is "In" or "NotIn")
      throw this.Unsupported(node, "in with a value of several types");

    var (a, b) = (this.Boxed(left, node), this.Boxed(right, node));
    return op switch {
      "Is" => this.Helper(PyHelpers.Is, IrType.Bool, a, b),
      "IsNot" => Not(this.Helper(PyHelpers.Is, IrType.Bool, a, b)),
      "Eq" => this.Helper(PyHelpers.Eq, IrType.Bool, a, b),
      "NotEq" => Not(this.Helper(PyHelpers.Eq, IrType.Bool, a, b)),
      _ => this.Helper(PyHelpers.Compare, IrType.Bool, Int32(_variantOrders[op]), a, b)
    };
  }

  /// <summary><c>str()</c>, <c>int()</c>, <c>float()</c> and <c>bool()</c> of a value of several types.</summary>
  private (IrExpr, PyType)? VariantConversion(string name, (IrExpr Value, PyType Type) argument) => name switch {
    "str" => (this.Helper(PyHelpers.Str, IrType.String, argument.Value), PyType.Str),
    "int" => (this.Helper(PyHelpers.ToInt, IrType.BigInt, argument.Value), PyType.Int),
    "float" => (this.Helper(PyHelpers.ToFloat, IrType.F64, argument.Value), PyType.Float),
    "bool" => (this.Truth(argument), PyType.Bool),
    _ => null
  };

}
