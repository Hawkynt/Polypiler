using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  /// <summary>
  /// Whether a class is one Go writes: a class of fields alone - the record of a shape (#1588) or a
  /// class like it - with no base class, interface, method, property or static field, which is a
  /// struct held through a pointer, so that two variables share one object as they do in the IR.
  /// </summary>
  internal static bool IsPlainClass(IrTypeDeclaration declaration)
    => declaration is IrClassType { Base: null, Interfaces.Count: 0, Methods.Count: 0, Properties.Count: 0, StaticFields.Count: 0, IsAbstract: false, IsLibrary: false, Builtin: null };

  /// <summary>Whether a caller of the package can name a member of a class that is more than its fields.</summary>
  internal static bool IsExported(string name, IrVisibility visibility) => visibility == IrVisibility.Public && !name.StartsWith('_');

  private sealed partial class Writer {

    /// <summary>The operations of objects of a plain class; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Objects(IrExpr expression) => expression switch {
      IrNew { Type.IsObject: true } created when this._literals.TryGetValue(created.Constructor.Function, out var stores) => this.Literal(created, stores),
      IrNew { Type.IsObject: true } created when !this._makers.ContainsKey(created.Constructor.Function) => this.Inexpressible($"New of {created.Type}"),
      IrNull { Type.IsObject: true } => Name("nil") with { Type = expression.Type },
      IrIsNull { Value.Type.IsObject: true } test => new GoBinary(this.Compared([this.Expression(test.Value)], test.Value)[0], "==", Name("nil")) { Type = IrType.Bool },
      // #4958: a function of the module or a closure is there; only a variable, a field or a result may hold none.
      IrIsNull { Value: IrFunctionRef or IrLambda } => Name("false") with { Type = IrType.Bool },
      IrIsNull { Value.Type.IsFunction: true } test => new GoBinary(this.Expression(test.Value), "==", Name("nil")) { Type = IrType.Bool },
      IrReferenceEquals { Left.Type.IsArray: true } identity => this.ArrayIdentity(identity),
      IrReferenceEquals { Left: { Type.IsFunction: true } and not IrNull, Right: not IrNull } identity => this.FunctionIdentity(identity),
      IrReferenceEquals identity => this.Identity(identity.Left, identity.Right, "=="),
      _ => this.Classes(expression)
    };

    /// <summary>The operands of a comparison, taken into temporaries in their order where one is a struct literal: in the condition of a statement Go takes its brace for the block's.</summary>
    private GoExpr[] Compared(GoExpr[] operands, params IrExpr[] values)
      => operands.Any(operand => operand is GoUnary { Operand: GoComposite }) ? [.. operands.Zip(values, (operand, value) => value is IrNull ? operand : this.Hoist(operand, value.Type))] : operands;

    /// <summary><c>==</c> or <c>!=</c> of two references, the one of a derived class as one of the other's class, since Go compares pointers of one type.</summary>
    private GoExpr Identity(IrExpr left, IrExpr right, string op) {
      // Two values of Go's run-time errors are equal where their contents are.
      if ((IsError(left.Type) || IsError(right.Type)) && left is not IrNull && right is not IrNull)
        return this.Inexpressible("identity of two exceptions");

      var operands = this.Compared(this.Operands(this.As(left, right.Type), this.As(right, left.Type)), left, right);
      return new GoBinary(operands[0], op, operands[1]) { Type = IrType.Bool };
    }

  }

}
