using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>list.AddRange(source)</c> (#3051) of an array, a span or a list: a counted loop that appends one
/// element after the other. Elements written out in the call are appended without an array around them,
/// and a copy made only to be appended is not made.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers <c>List&lt;T&gt;.AddRange</c> as a statement; <see langword="false"/> for any other call.</summary>
  private bool Appending(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (invocation is not { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "AddRange" } member, ArgumentList.Arguments: [{ NameColon: null, Expression: var given }] }
        || this.CollectionOf(member.Expression) is not { IsList: true } type)
      return false;

    var appended = Bare(given);
    var elements = WrittenOut(appended)?.ToList();
    // C# evaluates the list first, so a variable the source assigns is copied.
    var outer = this._moving;
    this._moving = appended is CollectionExpressionSyntax ? [.. elements!.SelectMany(element => this.EffectsOf(element).Variables)] : this.EffectsOf(appended).Variables;
    var list = this.Once(this.Read(member.Expression), into);
    this._moving = outer;
    if (elements is not null) {
      // An array of a derived class can stand for a sequence of its base class, which the IR has not.
      if (model.GetTypeInfo(appended).Type is IArrayTypeSymbol written && this.Map(written.ElementType, appended) != type.Element)
        throw this.NotAppended(member, appended);

      this.AppendEach(type, list, elements, into);
      return true;
    }

    var source = Uncopied(this.Read(appended));
    if (!(source.Type.IsArray || source.Type.IsView || source.Type.IsList) || source.Type.Element != type.Element)
      throw this.NotAppended(member, appended);

    this.AppendRun(type, list, source, invocation, into);
    return true;
  }

  /// <summary>Appends the elements an array, a view or a list has now to a list.</summary>
  private void AppendRun(IrType type, IrExpr list, IrExpr source, ExpressionSyntax place, List<IrStmt> into) {
    source = this.Once(Unsuspended(source, place), into);
    // The count of a list is taken once: the list may be the one that grows.
    var count = source.Type.IsList ? this.Once(LengthOf(source), into) : LengthOf(source);
    this.CountedRun(source, count, (_, element) => new IrExprStmt(CollectionOp(IrCollectionOp.ListAdd, type, list, element)), into);
  }

  /// <summary>A counted loop over an array, a view or a list with a statement for each index and element.</summary>
  private void CountedRun(IrExpr source, IrExpr count, Func<IrExpr, IrExpr, IrStmt> each, List<IrStmt> into) {
    var index = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    var position = new IrLocalRef(index);
    var element = source.Type.IsList ? CollectionOp(IrCollectionOp.ListGet, source.Type, source, position) : (IrExpr)new IrArrayLoad(source, position);
    into.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
    into.Add(new IrFor(
      new IrBinary(IrBinaryOp.Less, position, count),
      new IrBlock([each(position, element)]),
      new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, position, new IrConst(IrType.I32, 1)))])));
  }

  /// <summary>A source that is to be held in a variable, which C# before version 13 does not allow to be a span in an <c>async</c> method or an iterator: a copy there.</summary>
  private static IrExpr Unsuspended(IrExpr source, ExpressionSyntax place)
    => source.Type.IsView && source is not IrLocalRef && IsSuspended(place) ? new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(source.Type.Element!), [source]) : source;

  private UnsupportedException NotAppended(MemberAccessExpressionSyntax member, ExpressionSyntax source)
    => new(source, $"{Member(model.GetTypeInfo(member.Expression).Type!, "AddRange")} of {model.GetTypeInfo(source).Type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}");

  /// <summary>
  /// Appends elements written out in the call. C# evaluates all of them before the first is appended, so
  /// each that may trap, has an effect or could be changed by one behind it is evaluated in front.
  /// </summary>
  private void AppendEach(IrType type, IrExpr list, List<ExpressionSyntax> elements, List<IrStmt> into) {
    var effects = elements.Select(this.EffectsOf).ToList();
    var values = new List<IrExpr>();
    var outer = this._moving;
    for (var i = 0; i < elements.Count; ++i) {
      var isLeft = Enumerable.Range(i, elements.Count - i).All(behind => this.IsStill(elements[i], effects[behind]));
      // Nothing is appended yet where the first is evaluated.
      if (i == 0 && !isLeft)
        isLeft = Enumerable.Range(1, elements.Count - 1).All(behind => this.IsStill(elements[behind], effects[0]));

      // What was evaluated before is kept in variables by now, so the steps of this element come first.
      this.StepsInFront(elements[i], into);
      var value = this.Value(elements[i]);
      this._moving = [.. effects.Skip(i + 1).SelectMany(behind => behind.Variables)];
      values.Add(isLeft ? value : this.Once(value, into));
      this._moving = outer;
    }

    into.AddRange(values.Select(value => new IrExprStmt(CollectionOp(IrCollectionOp.ListAdd, type, list, value))));
  }

  /// <summary>The elements of an array or of a collection written out in the call, or <see langword="null"/> for any other source.</summary>
  private static IEnumerable<ExpressionSyntax>? WrittenOut(ExpressionSyntax source) => source switch {
    CollectionExpressionSyntax collection => collection.Elements.Select(element => element is ExpressionElementSyntax plain
      ? plain.Expression
      : throw new UnsupportedException(element, "a spread in a collection expression")),
    ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
    ImplicitArrayCreationExpressionSyntax implied => implied.Initializer.Expressions,
    _ => null
  };

  /// <summary>Whether the function a call stands in is <c>async</c> or an iterator.</summary>
  private static bool IsSuspended(ExpressionSyntax call) => call.Ancestors().First(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax) switch {
    AnonymousFunctionExpressionSyntax function => function.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword),
    LocalFunctionStatementSyntax function => Suspends(function, function.Modifiers),
    var member => Suspends(member, ((MemberDeclarationSyntax)member).Modifiers)
  };

  private static bool Suspends(SyntaxNode function, SyntaxTokenList modifiers)
    => modifiers.Any(SyntaxKind.AsyncKeyword) || function.DescendantNodes().Any(node => node is YieldStatementSyntax);

  /// <summary>What a copy copies, as nothing but the copy is written while its elements are read; any other expression as it is.</summary>
  private static IrExpr Uncopied(IrExpr source) => source switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [var view] } => view,
    IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } => list,
    _ => source
  };

  /// <summary>An expression without the parentheses around it, to which the compiler gives the type the parameter has.</summary>
  private static ExpressionSyntax Bare(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax parenthesized ? Bare(parenthesized.Expression) : expression;

}
