using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

public static partial class CSharpEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The nodes of the dynamic type, an <c>object</c>: a value is the payload boxed as its own type
    /// (cast to it first, so a literal boxes as the tag's type), <c>Empty</c> <c>null</c> and
    /// <c>Null</c> <c>System.DBNull.Value</c>; the tag is the type of the box; a payload is the unboxing
    /// cast, through <see cref="CSharpVariantHelpers.Payload"/> where the frontend has not tested the tag.
    /// </summary>
    private (CsExpression Node, int Binding) Variant(IrExpr expression) {
      if (this.Wide(expression) is { } wide)
        return wide;

      switch (expression) {
        case IrVariantOf { Tag: IrVariantTag.Empty }:
          return (new CsCast(new CsType("object"), new CsNullLiteral()) { Type = IrType.Variant }, Cast);
        case IrVariantOf { Tag: IrVariantTag.Null }:
          return (CSharpFragments.Expression("global::System.DBNull.Value") with { Type = IrType.Variant }, Primary);
        case IrVariantOf { Tag: IrVariantTag.Currency } currency:
          var amount = new CsBinary(new CsCast(new CsType("decimal"), this.Operand(currency.Value!, Cast)), "/", new CsCast(new CsType("decimal"), new CsIntegerLiteral(10000)));
          return (new CsCast(new CsType("object"), new CsParenthesized(amount)) { Type = IrType.Variant }, Cast);
        case IrVariantOf { Tag: IrVariantTag.Date } date:
          return (new CsCast(new CsType("object"), new CsObjectCreation(new CsType(this.Nested(CSharpCollectionClasses.VariantDateName)), [this.Text(date.Value!)])) { Type = IrType.Variant }, Cast);
        case IrVariantOf made:
          var type = TypeNameOf(made.Value!.Type);
          var operand = this.Operand(made.Value, Cast);
          var payload = operand is CsCast cast && cast.TargetType.Name == type ? operand : new CsCast(new CsType(type), operand) { Type = made.Value.Type };
          return (new CsCast(new CsType("object"), payload) { Type = IrType.Variant }, Cast);
        case IrVariantTagOf tag:
          this.Nested(CSharpCollectionClasses.VariantDateName);
          var reader = this.WideVariants ? CSharpVariantHelpers.WideTag : CSharpVariantHelpers.Tag;
          if (this.WideVariants)
            this.Nested(CSharpCollectionClasses.VariantBoxName);
          return (new CsInvocation(CSharpFragments.Name(this.Helper(reader)), [this.Text(tag.Value)]) { Type = IrType.I32 }, Primary);
        default:
          var value = (IrVariantValue)expression;
          CsExpression boxed = value.IsTested ? this.Operand(value.Value, Cast)
            : new CsInvocation(CSharpFragments.Name(this.Helper(CSharpVariantHelpers.Payload)), [this.Text(value.Value)]);
          if (value.Tag == IrVariantTag.Currency)
            return (new CsCast(new CsType("long"), new CsParenthesized(new CsBinary(new CsCast(new CsType("decimal"), boxed), "*", new CsCast(new CsType("decimal"), new CsIntegerLiteral(10000))))) { Type = value.Type }, Cast);
          if (value.Tag == IrVariantTag.Date)
            return (new CsMemberAccess(new CsParenthesized(new CsCast(new CsType(this.Nested(CSharpCollectionClasses.VariantDateName)), boxed)), "Value") { Type = value.Type }, Primary);
          return (new CsCast(new CsType(TypeNameOf(value.Type)), boxed) { Type = value.Type }, Cast);
      }
    }

    /// <summary>
    /// Whether the module uses a tag beyond Visual Basic's scalars, so that a tag is read by
    /// <see cref="CSharpVariantHelpers.WideTag"/>: one of #1583's, or the unsigned 64-bit integer, which
    /// is boxed as its <c>ulong</c> but which only the wide reader knows.
    /// </summary>
    private bool WideVariants => this._wideVariants ??= this._module.Functions.Any(function => IrTree.Nodes(function.Body)
      .Any(node => node is IrVariantOf made && ReadWide(made.Tag) || node is IrVariantValue value && ReadWide(value.Tag)));

    private static bool ReadWide(IrVariantTag tag) => IsWide(tag) || tag == IrVariantTag.U64;

    private bool? _wideVariants;

    /// <summary>Whether a tag is one of those #1583 added, which no .NET type of its own boxes but an object reference.</summary>
    private static bool IsWide(IrVariantTag tag) => tag is IrVariantTag.Object or IrVariantTag.Decimal || (int)tag >= IrVariants.FirstOwnTag;

    /// <summary>
    /// The nodes of the tags beyond Visual Basic's scalars: an object reference is itself, none of it the
    /// box of the tag 9; every other value the <c>VariantBox</c> of its tag and payload. A payload of an
    /// object comes back through <c>VariantObject</c>, any other through <c>VariantBoxed</c> and a cast to
    /// its type; <see langword="null"/> for a node of another tag.
    /// </summary>
    private (CsExpression Node, int Binding)? Wide(IrExpr expression) {
      switch (expression) {
        case IrVariantOf { Tag: IrVariantTag.Object } made:
          var nothing = new CsObjectCreation(new CsType(this.Nested(CSharpCollectionClasses.VariantBoxName)), [new CsIntegerLiteral(9), new CsNullLiteral()]);
          return (new CsBinary(new CsCast(new CsType("object"), this.Operand(made.Value!, Cast)), "??", nothing) { Type = IrType.Variant }, Loose);
        case IrVariantOf made when IsWide(made.Tag):
          // Cast to the payload's type first, so that a function boxes as its delegate where the language gives a method group no type.
          CsExpression payload = made.Value is null ? new CsNullLiteral() : new CsCast(new CsType("object"), new CsCast(new CsType(this.TypeName(made.Value.Type)), this.Operand(made.Value, Cast)));
          return (new CsObjectCreation(new CsType(this.Nested(CSharpCollectionClasses.VariantBoxName)), [new CsIntegerLiteral((int)made.Tag), payload]) { Type = IrType.Variant }, Primary);
        case IrVariantValue { Tag: IrVariantTag.Object } value:
          this.Nested(CSharpCollectionClasses.VariantBoxName);
          this.Helper(CSharpVariantHelpers.WideTag);
          return (new CsCast(new CsType(this.TypeName(value.Type)), new CsInvocation(CSharpFragments.Name(this.Helper(CSharpVariantHelpers.ObjectPayload)), [this.Text(value.Value)])) { Type = value.Type }, Cast);
        case IrVariantValue value when IsWide(value.Tag):
          this.Nested(CSharpCollectionClasses.VariantBoxName);
          var boxed = new CsInvocation(CSharpFragments.Name(this.Helper(CSharpVariantHelpers.BoxedPayload)), [this.Text(value.Value), new CsIntegerLiteral((int)value.Tag)]);
          return (new CsCast(new CsType(this.TypeName(value.Type)), boxed) { Type = value.Type }, Cast);
        default:
          return null;
      }
    }

  }

}
