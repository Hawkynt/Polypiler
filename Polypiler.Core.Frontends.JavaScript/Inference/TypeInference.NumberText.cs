using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  /// <summary>Whether a call is of a global function of a name that no local, constant or function of the file hides.</summary>
  private bool IsGlobal(CallExpression call, string name)
    => call.Callee is Identifier identifier && identifier.Name == name && !this._scope!.Bindings.ContainsKey(identifier) && this.Names.Callee(identifier) is null;

  /// <summary>
  /// The type of a conversion between numbers and text, or <see langword="null"/> for an expression
  /// that is none: <c>String(x)</c>, <c>x.toString()</c> and <c>x.toFixed(d)</c> of a number, a
  /// <c>BigInt</c> or a truth value are strings; <c>Number(s)</c>, <c>+s</c>, <c>parseFloat</c> and
  /// <c>parseInt</c> of a string are doubles.
  /// </summary>
  private JsType? NumberTextType(Node node) {
    switch (node) {
      case UnaryExpression { Operator: Operator.UnaryPlus } plus when this.Of(plus.Argument).Kind == JsKind.String:
        return JsType.F64;
      case CallExpression call when this.IsGlobal(call, "String"):
        return JsType.String;
      // Boolean(x) is ToBoolean of x (ECMA-262 §20.3.1.1, #2656).
      case CallExpression call when this.IsGlobal(call, "Boolean"):
        return JsType.Boolean;
      // parseInt of a short text of proven digits is a whole double (#1413).
      case CallExpression call when this.IsGlobal(call, "parseInt") && this.ParsedRange(call) is { } range:
        return range;
      // Number of a BigInt is the nearest double; of one proven a 32-bit integer - masked, BigInt.asUintN(32, x) - that integer, exactly (#2430).
      case CallExpression { Arguments: [var big] } call when this.IsGlobal(call, "Number") && this.Of(big).Kind == JsKind.BigInt:
        return this.BigRange(big) is var (low, high) && low >= int.MinValue && high <= uint.MaxValue ? JsType.Integer(low, high) : JsType.F64;
      // Number of a BigInt or a Number is a double (#3015).
      case CallExpression { Arguments: [var either] } call when this.IsGlobal(call, "Number") && this.Of(either).IsBigOrNumber:
        return JsType.F64;
      case CallExpression call when this.IsGlobal(call, "Number") || this.IsGlobal(call, "parseFloat") || this.IsGlobal(call, "parseInt"):
        return call.Arguments.Count > 0 && this.Of(call.Arguments[0]).Kind == JsKind.String ? JsType.F64 : null;
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "toString" or "toFixed" or "toPrecision" or "toExponential" or "toLocaleString" } } callee }
        when this.Of(callee.Object).Kind is JsKind.Number or JsKind.BigInt or JsKind.Boolean:
        return JsType.String;
      // The text of an error, name: message (#3703).
      case CallExpression { Arguments: [], Callee: MemberExpression { Computed: false, Property: Identifier { Name: "toString" } } callee } when IsError(this.Of(callee.Object)):
        return JsType.String;
      default:
        return null;
    }
  }

  /// <summary>Whether a value is an object of a class over a native error, which has a name and a message (#3703).</summary>
  internal static bool IsError(JsType type) => type is { Kind: JsKind.Object, Class: { } owner } && owner.Lineage.Any(ancestor => ancestor.IsLibrary);

  /// <summary>
  /// The range of a <c>BigInt</c>, or <see langword="null"/> for one without a bound (#2430): <c>x &amp; m</c> of a mask
  /// <c>m &gt;= 0</c> is from 0 to <c>m</c> whatever <c>x</c> is, <c>BigInt.asUintN(w, x)</c> from 0 to 2^w - 1 and
  /// <c>asIntN</c> from -2^(w-1) to 2^(w-1) - 1; any other one has the range its type has.
  /// </summary>
  private (System.Int128 Low, System.Int128 High)? BigRange(Expression big) {
    switch (big) {
      case BinaryExpression { Operator: Acornima.Operator.BitwiseAnd } masked when (masked.Left as BigIntLiteral ?? masked.Right as BigIntLiteral) is { Value: var mask } && mask >= 0 && mask <= ulong.MaxValue:
        return (0, (System.Int128)(ulong)mask);
      case CallExpression { Arguments: [NumericLiteral { Value: >= 1 and <= 64 and var width }, _] } call when width == System.Math.Floor(width) && this.Names.Builtin(call) is "BigInt.asUintN" or "BigInt.asIntN" && call.Callee is MemberExpression { Property: Identifier { Name: var cut } }:
        var bits = (int)width;
        return cut == "asUintN" ? (0, (System.Int128.One << bits) - 1) : (-(System.Int128.One << (bits - 1)), (System.Int128.One << (bits - 1)) - 1);
      default:
        return this.Of(big) is { IsUnbounded: false, Low: var low, High: var high } ? (low, high) : null;
    }
  }

}
