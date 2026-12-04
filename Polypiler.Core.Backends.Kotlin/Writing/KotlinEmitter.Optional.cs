using Polypiler.Core.Backends.Kotlin.Syntax;
using Polypiler.Core.IR;
using static Polypiler.Core.Backends.Kotlin.Syntax.Kt;

namespace Polypiler.Core.Backends.Kotlin;

public static partial class KotlinEmitter {

  private sealed partial class Writer {

    /// <summary>Whether a type is an optional reference (#1756), which Kotlin writes as the nullable type of the reference.</summary>
    private static bool IsOptionalReference(IrType type) => type.Underlying is { IsOptionalReference: true };

    /// <summary>
    /// The operations of optional references: none is <c>null</c>, some the reference itself, <c>x!!</c>
    /// the value the frontend has tested, and <c>x ?: throw IllegalStateException("missing value")</c>
    /// one it has not, the IR's <c>MissingValue</c> as the JVM writes it; <see langword="null"/> for any other expression.
    /// </summary>
    private KtExpression? Optional(IrExpr expression) => expression switch {
      IrNone none when IsOptionalReference(none.Type) => Null,
      IrSome some when IsOptionalReference(some.Type) => this.Expression(some.Value),
      IrIsNone test when IsOptionalReference(test.Value.Type) => Binary(this.Expression(test.Value), "==", Null),
      IrUnwrap { IsTested: true } unwrap when IsOptionalReference(unwrap.Value.Type) => new KtPostfix(this.Expression(unwrap.Value), "!!"),
      IrUnwrap unwrap when IsOptionalReference(unwrap.Value.Type)
        => Binary(this.Expression(unwrap.Value), "?:", new KtThrowExpression(Call("IllegalStateException", new KtString("missing value")))),
      IrCoalesce coalesce when IsOptionalReference(coalesce.Value.Type) => Binary(this.Expression(coalesce.Value), "?:", this.Expression(coalesce.Fallback)),
      _ => null
    };

  }

}
