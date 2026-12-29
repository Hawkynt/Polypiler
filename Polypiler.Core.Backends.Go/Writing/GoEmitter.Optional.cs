using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The text of the panic of the IR's <c>MissingValue</c> trap.</summary>
    private const string MissingValue = "missing value";

    /// <summary>
    /// Whether a type is an optional Go writes as a value that may be <c>nil</c>: an optional reference
    /// (#1756) - a slice, a function value and an object are <c>nil</c> for none and themselves for
    /// some - or an optional string, number or truth value, which have no <c>nil</c>, so that their
    /// optional is a pointer, <c>*string</c> or <c>*int32</c>.
    /// </summary>
    private static bool IsOptionalReference(IrType type) => type.Underlying is { IsOptionalReference: true } || (type.IsOptional && type.Underlying is { } held && IsScalar(held));

    /// <summary>Whether an optional of a type holds it through a pointer: a string, a number or a truth value.</summary>
    private static bool IsHeldByPointer(IrType held) => held.IsString || IsScalar(held);

    /// <summary>The Go type of an optional: a pointer to a string, number or truth value, or the type of the reference it holds.</summary>
    private GoExpr OptionalTypeOf(IrType held) => IsHeldByPointer(held) ? new GoStar(this.TypeOf(held)) : this.TypeOf(held);

    /// <summary>The operations of optional references; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Optional(IrExpr expression) => expression switch {
      IrNone none when IsOptionalReference(none.Type) => Name("nil") with { Type = none.Type },
      IrSome some when IsOptionalReference(some.Type) => this.Some(some),
      IrIsNone test when IsOptionalReference(test.Value.Type) => new GoBinary(this.Expression(test.Value), "==", Name("nil")) { Type = IrType.Bool },
      IrUnwrap unwrap when IsOptionalReference(unwrap.Value.Type) => this.Unwrap(unwrap),
      IrCoalesce coalesce when IsOptionalReference(coalesce.Value.Type) => this.Coalesce(coalesce),
      _ => null
    };

    /// <summary>Some of a reference is the reference; of a string, number or truth value a pointer to a copy of it, <c>&amp;[]string{x}[0]</c>, which cannot be told apart (<see cref="Passes.GoNewValues"/> makes it <c>new(x)</c>).</summary>
    private GoExpr Some(IrSome some) {
      var value = this.Expression(this.As(some.Value, some.Type.Underlying!));
      if (!IsHeldByPointer(some.Value.Type))
        return value with { Type = some.Type };

      var array = new GoComposite(new GoArrayType(null, this.TypeOf(some.Value.Type)), [value]);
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
      if (optional is IrLocalRef or IrCast { Value: IrLocalRef })
        return value;

      var name = this.Temporary();
      this._prelude.Add(new GoVarStmt(new GoValueSpec([name], this.TypeOf(optional.Type), [value])));
      return Name(name);
    }

    /// <summary>The value of an optional known to hold one: <c>*x</c> of a string, number or truth value, the reference itself otherwise.</summary>
    private static GoExpr Held(GoExpr value, IrType optional, IrType type)
      => IsHeldByPointer(optional.Underlying!) ? new GoStar(value) { Type = type } : value with { Type = type };

    /// <summary>
    /// <c>x ?? fallback</c>: the optional once in a temporary, then the fallback, written in its own
    /// prelude, only where the temporary holds none.
    /// </summary>
    private GoExpr Coalesce(IrCoalesce coalesce) {
      var held = this.Once(coalesce.Value);
      var (fallback, prelude) = this.Capture(this.As(coalesce.Fallback, coalesce.Type));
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
