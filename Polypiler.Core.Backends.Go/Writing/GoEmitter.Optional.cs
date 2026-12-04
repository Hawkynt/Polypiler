using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The text of the panic of the IR's <c>MissingValue</c> trap.</summary>
    private const string MissingValue = "missing value";

    /// <summary>
    /// Whether a type is an optional reference (#1756). A slice and a function value are <c>nil</c> for
    /// none and themselves for some; a string has no <c>nil</c>, so its optional is a <c>*string</c>.
    /// </summary>
    private static bool IsOptionalReference(IrType type) => type.Underlying is { IsOptionalReference: true };

    /// <summary>The Go type of an optional reference: <c>*string</c>, or the type of what it holds.</summary>
    private GoExpr OptionalTypeOf(IrType held) => held.IsString ? new GoStar(new GoIdent("string")) : this.TypeOf(held);

    /// <summary>The operations of optional references; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Optional(IrExpr expression) => expression switch {
      IrNone none when IsOptionalReference(none.Type) => Name("nil") with { Type = none.Type },
      IrSome some when IsOptionalReference(some.Type) => this.Some(some),
      IrIsNone test when IsOptionalReference(test.Value.Type) => new GoBinary(this.Expression(test.Value), "==", Name("nil")) { Type = IrType.Bool },
      IrUnwrap unwrap when IsOptionalReference(unwrap.Value.Type) => this.Unwrap(unwrap),
      IrCoalesce coalesce when IsOptionalReference(coalesce.Value.Type) => this.Coalesce(coalesce),
      _ => null
    };

    /// <summary>Some of a reference is the reference; of a string, a pointer to a copy of it, <c>&amp;[]string{x}[0]</c>, which cannot be told apart.</summary>
    private GoExpr Some(IrSome some) {
      var value = this.Expression(some.Value);
      if (!some.Value.Type.IsString)
        return value with { Type = some.Type };

      var array = new GoComposite(new GoArrayType(null, new GoIdent("string")), [value]);
      return new GoUnary("&", new GoIndex(array, new GoInt(0))) { Type = some.Type };
    }

    /// <summary>The reference an optional holds; an unwrap the frontend has not tested panics with "missing value" for none.</summary>
    private GoExpr Unwrap(IrUnwrap unwrap) {
      if (unwrap.IsTested)
        return Held(this.Expression(unwrap.Value), unwrap.Value.Type, unwrap.Type);

      var value = this.Once(unwrap.Value);
      this._prelude.Add(new GoIf(null, new GoBinary(value, "==", Name("nil")),
        new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(MissingValue)))]), null));
      return Held(value, unwrap.Value.Type, unwrap.Type);
    }

    /// <summary>An optional read more than once: a variable as it is, any other expression in a temporary of the prelude.</summary>
    private GoExpr Once(IrExpr optional) {
      var value = this.Expression(optional);
      if (optional is IrLocalRef)
        return value;

      var name = this.Temporary();
      this._prelude.Add(new GoVarStmt(new GoValueSpec([name], this.TypeOf(optional.Type), [value])));
      return Name(name);
    }

    /// <summary>The value of an optional known to hold one: <c>*x</c> of a string, the reference itself otherwise.</summary>
    private static GoExpr Held(GoExpr value, IrType optional, IrType type)
      => optional.Underlying!.IsString ? new GoStar(value) { Type = type } : value with { Type = type };

    /// <summary>
    /// <c>x ?? fallback</c>: the optional once in a temporary, then the fallback, written in its own
    /// prelude, only where the temporary holds none.
    /// </summary>
    private GoExpr Coalesce(IrCoalesce coalesce) {
      var held = this.Once(coalesce.Value);
      var (fallback, prelude) = this.Capture(coalesce.Fallback);
      var result = Name(this.Temporary());
      var some = coalesce.Fallback.Type.IsOptional ? held : Held(held, coalesce.Value.Type, coalesce.Type);
      this._prelude.Add(new GoVarStmt(new GoValueSpec([result.Name], this.TypeOf(coalesce.Type), [])));
      this._prelude.Add(new GoIf(null, new GoBinary(held, "!=", Name("nil")),
        new GoBlock([new GoAssign([result], "=", [some])]),
        new GoBlockStmt(new GoBlock([.. prelude, new GoAssign([result], "=", [fallback])]))));
      return result with { Type = coalesce.Type };
    }

  }

}
