using System.Reflection.Metadata;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Msil;

internal sealed partial class MsilMethodCompiler {

  /// <summary>
  /// Whether a type is an optional reference (#1756): a string, an array, an object, a function value
  /// or a collection, which the CLR cannot put in a <c>Nullable&lt;T&gt;</c>. Its optional is the
  /// reference itself, <c>null</c> for none, as the C# backend writes it.
  /// </summary>
  internal static bool IsOptionalReference(IrType type) => type.IsOptional && type.Underlying is { IsOptionalReference: true };

  /// <summary>Writes an operation of an optional reference; <see langword="false"/> for any other expression.</summary>
  private bool TryEmitOptionalReference(IrExpr expression) {
    switch (expression) {
      case IrNone none when IsOptionalReference(none.Type):
        this._il.OpCode(ILOpCode.Ldnull);
        return true;
      case IrSome some when IsOptionalReference(some.Type):
        this.EmitExpr(some.Value);
        return true;
      case IrIsNone test when IsOptionalReference(test.Value.Type):
        this.EmitExpr(test.Value);
        this._il.OpCode(ILOpCode.Ldnull);
        this._il.OpCode(ILOpCode.Ceq);
        return true;
      case IrUnwrap unwrap when IsOptionalReference(unwrap.Value.Type):
        this.EmitExpr(unwrap.Value);
        if (!unwrap.IsTested) {
          // The MissingValue trap: the InvalidOperationException Nullable<T>.Value throws.
          var present = this._il.DefineLabel();
          this._il.OpCode(ILOpCode.Dup);
          this._il.Branch(ILOpCode.Brtrue, present);
          this._il.OpCode(ILOpCode.Newobj);
          this._il.Token(this._ctx.GetExceptionCtor(IrExceptionClass.InvalidOperationException, 0));
          this._il.OpCode(ILOpCode.Throw);
          this._il.MarkLabel(present);
        }

        return true;
      case IrCoalesce coalesce when IsOptionalReference(coalesce.Value.Type): {
        var end = this._il.DefineLabel();
        this.EmitExpr(coalesce.Value);
        this._il.OpCode(ILOpCode.Dup);
        this._il.Branch(ILOpCode.Brtrue, end);
        this._il.OpCode(ILOpCode.Pop);
        this.EmitExpr(coalesce.Fallback);
        this._il.MarkLabel(end);
        return true;
      }
      default:
        return false;
    }
  }

}
