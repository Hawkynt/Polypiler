using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Whether a class is one Go writes: a class of fields alone - the record of a shape (#1588) or a
    /// class like it - with no base class, interface, method, property or static field, which is a
    /// struct held through a pointer, so that two variables share one object as they do in the IR.
    /// </summary>
    private static bool IsPlainClass(IrTypeDeclaration declaration)
      => declaration is IrClassType { Base: null, Interfaces.Count: 0, Methods.Count: 0, Properties.Count: 0, StaticFields.Count: 0, IsAbstract: false, IsLibrary: false, Builtin: null };

    /// <summary>
    /// <c>new T(…)</c>: <c>&amp;T{}</c>, whose fields start at their zero values, then the call of the
    /// constructor's function on it with the arguments; just <c>&amp;T{}</c> where the constructor does nothing.
    /// </summary>
    private GoExpr New(IrNew created) {
      if (created.Type.Declaration is not IrClassType type || !this._types.ContainsKey(type) || !this.IsBare(type)
        || !this._byName.TryGetValue(created.Constructor.Function, out var constructor))
        return this.Inexpressible($"New of {created.Type}");

      var arguments = this.Operands([.. this.As(created.Arguments, constructor, 1)]);
      var made = new GoUnary("&", new GoComposite(Name(this._types[type]), this.Zeros(type, this.StoredFirst(constructor)))) { Type = created.Type };
      if (constructor.Body.Statements.Count == 0)
        return made;

      var target = this.Hoist(made, created.Type);
      this._prelude.Add(new GoExprStmt(new GoCall(Name(this._functions[constructor.Name]), [target, .. arguments])));
      return target with { Type = created.Type };
    }

    /// <summary>The operations of objects of a plain class; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Objects(IrExpr expression) => expression switch {
      IrNew created when created.Type.IsObject && !this._makers.ContainsKey(created.Constructor.Function) => this.New(created),
      IrNull { Type.IsObject: true } => Name("nil") with { Type = expression.Type },
      IrIsNull { Value.Type.IsObject: true } test => new GoBinary(this.Expression(test.Value), "==", Name("nil")) { Type = IrType.Bool },
      IrReferenceEquals { Left.Type.IsArray: true } identity => this.ArrayIdentity(identity),
      IrReferenceEquals { Left.Type: var type } when IsMap(type) => this.Inexpressible($"identity of two {type}"),
      IrReferenceEquals identity => this.Identity(identity.Left, identity.Right, "=="),
      _ => this.Classes(expression)
    };

    /// <summary><c>==</c> or <c>!=</c> of two references, the one of a derived class as one of the other's class, since Go compares pointers of one type.</summary>
    private GoExpr Identity(IrExpr left, IrExpr right, string op) {
      // Two values of Go's run-time errors are equal where their contents are.
      if ((IsError(left.Type) || IsError(right.Type)) && left is not IrNull && right is not IrNull)
        return this.Inexpressible("identity of two exceptions");

      // Go compares two values where one is assignable to the type of the other.
      var related = left.Type.IsAssignableTo(right.Type) || right.Type.IsAssignableTo(left.Type);
      if (!related && (left.Type.InterfaceType is null || right.Type.InterfaceType is null))
        return this.Inexpressible($"identity of {left.Type} and {right.Type}");

      var operands = this.Operands(this.As(left, right.Type), this.As(right, left.Type));
      if (!related)
        operands[0] = Call(Name("any"), operands[0]);

      return new GoBinary(operands[0], op, operands[1]) { Type = IrType.Bool };
    }

  }

}
