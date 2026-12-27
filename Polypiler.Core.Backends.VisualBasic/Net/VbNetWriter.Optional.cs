using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>
  /// The expressions of optional values. An optional reference (#1756) is the reference itself, as in
  /// C#: <c>Nothing</c> for none, the reference for some and for its value. An optional number, truth
  /// value or structure (#3221) is <c>T?</c>, whose <c>Value</c> throws where it holds none, as the IR
  /// traps. None is <c>New T?()</c> here, not <c>Nothing</c>: as a branch of <c>If(c, Nothing, x)</c>
  /// that would be the default of <c>T</c>, 0. <c>If(x, y)</c> is <c>??</c> and evaluates x once.
  /// </summary>
  private VnExpression Optional(IrExpr expression) {
    switch (expression) {
      case IrNone none:
        return none.Type.Underlying!.IsOptionalReference ? new VnLiteral("Nothing") : new VnNew(this.TypeName(none.Type), []);
      case IrSome some:
        var held = this.Expression(some.Value);
        return some.Value.Type.IsOptionalReference ? held : new VnNew(this.TypeName(some.Type), [held]);
      case IrIsNone test:
        return new VnBinary(this.Expression(test.Value), "Is", new VnLiteral("Nothing"));
      case IrUnwrap unwrap:
        var value = this.Expression(unwrap.Value);
        return unwrap.Type.IsOptionalReference ? value : new VnMember(value, "Value");
      default:
        var coalesce = (IrCoalesce)expression;
        return new VnInvoke(new VnName("If"), [this.Expression(coalesce.Value), this.Expression(coalesce.Fallback)]);
    }
  }

  /// <summary>A value where its type is stated - a declaration, an assignment, a result, an element: none is <c>Nothing</c> there and a value held is itself.</summary>
  private VnExpression Stored(IrExpr expression) => expression switch {
    IrNone => new VnLiteral("Nothing"),
    IrSome some => this.Stored(some.Value),
    IrLambda or IrFunctionRef or IrBoundMethod => this.Untyped(expression),
    _ => this.Expression(expression)
  };

}
