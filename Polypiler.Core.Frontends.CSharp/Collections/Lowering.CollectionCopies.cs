using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Lists and sets created from another collection (#3290), <c>new List&lt;T&gt;(source)</c> and
/// <c>new HashSet&lt;T&gt;(source)</c>. The copy of a list, an array or a sequence as a list is an
/// expression; any other is an empty collection the elements are added to, made in front of the statement
/// under the rules of <see cref="StepsInFront"/>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The only argument of a creation of a list or a set that gives neither a capacity nor a comparer, or <see langword="null"/>.</summary>
  private ExpressionSyntax? CopiedBy(BaseObjectCreationExpressionSyntax creation)
    => creation.ArgumentList is { Arguments: [{ Expression: var argument }] } && CollectionName(model.GetTypeInfo(creation).Type) is "List`1" or "HashSet`1" && this.CapacityOf(creation) is null
      ? Bare(argument)
      : null;

  /// <summary>Makes a copy that is no expression in front of the statement that begins with <paramref name="root"/>, where C# always makes it. That of a variable declared is made in the variable, by <see cref="CollectionInitialized"/>.</summary>
  private void CopyInFront(BaseObjectCreationExpressionSyntax creation, ExpressionSyntax root, List<IrStmt> into) {
    if (creation is { Initializer: null, Parent: not EqualsValueClauseSyntax } && this.CopiedBy(creation) is { } argument && this.RunsFirst(creation, root, this.EffectsOf(creation))
        && this.Copied(creation, argument, into, null) is { } copy)
      this._stepped[creation] = copy.Value;
  }

  /// <summary>
  /// A new collection with the elements of the source, in the variable declared or in a temporary;
  /// <see langword="null"/> where <see cref="CollectionCreation"/> makes the copy as an expression or refuses it.
  /// </summary>
  private (IrExpr Value, List<IrStmt> After)? Copied(BaseObjectCreationExpressionSyntax creation, ExpressionSyntax argument, List<IrStmt> into, IrLocal? declared) {
    var type = this.Map(model.GetTypeInfo(creation).Type, creation);
    var part = argument is MemberAccessExpressionSyntax { Name.Identifier.Text: "Keys" or "Values" } member && this.CollectionOf(member.Expression) is { Kind: IrTypeKind.Map } ? member : null;
    var copied = part?.Expression ?? argument;
    var given = this.Map(model.GetTypeInfo(copied).Type, copied);
    var element = part?.Name.Identifier.Text == "Keys" ? given.Key : given.Element;
    var isTaken = part is not null || (type.IsList ? given.Kind == IrTypeKind.Set || this.IsTableOfTexts(argument, given) : given.IsArray || given.IsList || given.IsLazySequence);
    if (!isTaken || element != type.Element)
      return null;

    var source = this.Read(copied);
    var target = declared ?? this.Local($"$t{this._localBase + this._locals.Count}", type);
    var after = new List<IrStmt>();
    var add = type.IsList ? IrCollectionOp.ListAdd : IrCollectionOp.SetAdd;
    IrStmt Added(IrExpr value) => new IrExprStmt(CollectionOp(add, type, new IrLocalRef(target), value));

    if (part is null && (given.IsArray || given.IsList)) {
      source = this.Once(Unsuspended(Uncopied(source), creation), after);
      this.CountedRun(source, LengthOf(source), (_, value) => Added(value), after);
    } else {
      var item = this.Local($"$t{this._localBase + this._locals.Count}", element!);
      var body = new IrBlock([Added(new IrLocalRef(item))]);
      var isValue = part?.Name.Identifier.Text == "Values";
      after.Add(given.IsLazySequence ? new IrForEachSequence(item, source, body)
        : new IrForEachCollection(source, EnumerationMode.Checked, isValue ? null : item, isValue ? item : null, body));
    }

    if (declared is not null)
      return (NewCollection(type), after);

    into.Add(new IrDeclare(target, NewCollection(type)));
    into.AddRange(after);
    return (new IrLocalRef(target), []);
  }

  /// <summary>Whether an expression names a constant table of the module whose elements are no numbers, which has no copy in one operation.</summary>
  private bool IsTableOfTexts(ExpressionSyntax expression, IrType type)
    => type is { IsArray: true, Element.IsNumeric: false } && expression is IdentifierNameSyntax or MemberAccessExpressionSyntax && this.Read(expression) is IrConstRef;

}
