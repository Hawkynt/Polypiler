using Polypiler.Core.Backends.VisualBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic;

public static partial class VisualBasicEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Whether a type is an optional reference (#1756). Classic Visual Basic has no <c>Nothing</c> for a
    /// string or an array, so its optional is a <c>Variant</c>: none is <c>Empty</c>, the value a
    /// <c>Variant</c> starts with, and some the string or the array it holds.
    /// </summary>
    private static bool IsOptionalReference(IrType type) => type.Underlying is { IsOptionalReference: true };

    /// <summary>Whether an expression of an optional reference is read where an array of the type it holds is needed, which a <c>Variant</c> is not.</summary>
    private static bool IsHeldArray(IrExpr expression) => expression is IrUnwrap or IrCoalesce && expression.Type.IsArray;

    /// <summary>The operations of optional references; <see langword="null"/> for any other expression.</summary>
    private VbExpression? Optional(IrExpr expression) => expression switch {
      IrNone none when IsOptionalReference(none.Type) => new VbName("Empty"),
      IrSome some when IsOptionalReference(some.Type) => this.Some(some),
      IrIsNone test when IsOptionalReference(test.Value.Type) => new VbCall(new VbName("IsEmpty"), [this.Expression(test.Value)]),
      IrUnwrap unwrap when IsOptionalReference(unwrap.Value.Type) => this.Expression(unwrap.Value),
      IrCoalesce coalesce when IsOptionalReference(coalesce.Value.Type) => this.Coalesce(coalesce),
      _ => null
    };

    /// <summary>
    /// Some of a reference: the string or the array. An array variable put into a <c>Variant</c> is a
    /// copy in Visual Basic, where the IR shares it, so that is refused as the assignment of one is.
    /// </summary>
    private VbExpression Some(IrSome some) {
      if (some.Value.Type.IsArray && some.Value is IrLocalRef or IrGlobalRef or IrFieldLoad or IrConstRef)
        this.Refuse(InexpressibleDescriptor, $"the optional of an array variable would hold a copy of it in Visual Basic, where the IR shares it");

      return this.Expression(some.Value);
    }

    /// <summary><c>x ?? fallback</c>: the optional held once, then the fallback, written in its own statements, only where it is <c>Empty</c>.</summary>
    private VbExpression Coalesce(IrCoalesce coalesce) {
      var held = this.Temporary(coalesce.Value.Type, "held");
      this._out.Add(new VbAssign(new VbName(held), this.Expression(coalesce.Value)));
      var (statements, fallback) = this.Isolated(coalesce.Fallback);
      statements.Add(new VbAssign(new VbName(held), fallback));
      this._out.Add(new VbIf([new(new VbCall(new VbName("IsEmpty"), [new VbName(held)]), statements)], null));
      return new VbName(held);
    }

  }

}
