using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>[.. a, x, .. b]</c>, a collection expression of spreads and elements (#3071): one array of the length
/// of all parts and a copy of each, or a list they are appended to. It is made in front of the statement,
/// under the rules of <see cref="StepsInFront"/>. As the C# compiler does, up to three parts that end with
/// the last spread are evaluated before the first element is copied, more of them one after the other, and
/// the elements behind the last spread after the copies.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>An element of a collection expression, or the source of a spread in it.</summary>
  private readonly record struct Part(ExpressionSyntax Expression, bool IsSpread);

  /// <summary>The most parts up to the last spread that the C# compiler evaluates before it copies the first.</summary>
  private const int MostHeld = 3;

  /// <summary>Whether a collection expression has a spread beside other elements.</summary>
  private static bool IsJoined(ExpressionSyntax expression)
    => expression is CollectionExpressionSyntax { Elements.Count: > 1 } collection && collection.Elements.Any(element => element is SpreadElementSyntax);

  /// <summary>Makes a collection of spreads and elements in front of the statement that begins with <paramref name="root"/>, where C# always makes it.</summary>
  private void JoinInFront(CollectionExpressionSyntax collection, ExpressionSyntax root, List<IrStmt> into) {
    var type = this.Map(this.CollectionType(collection), collection);
    if ((type.IsArray || type.IsView || type.IsList) && this.RunsFirst(collection, root, this.EffectsOf(collection)))
      this._stepped[collection] = this.Join(collection, type, into);
  }

  private IrLocalRef Join(CollectionExpressionSyntax collection, IrType type, List<IrStmt> into) {
    var parts = collection.Elements.Select(element => element is SpreadElementSyntax spread ? new Part(Bare(spread.Expression), true) : new Part(((ExpressionElementSyntax)element).Expression, false)).ToList();
    var front = parts.FindLastIndex(part => part.IsSpread) + 1;
    var effects = parts.Select(part => this.EffectsOf(part.Expression)).ToList();
    var moves = parts.Select((part, i) => effects[i].Any || StoresElement(part.Expression)).ToList();
    // Only where a part changes one in front of it can the order be told.
    var isInOrder = front > MostHeld && moves.Take(front).Skip(1).Any(moving => moving);
    if (isInOrder)
      front = 0;

    var values = new List<IrExpr>();
    var outer = this._moving;
    for (var i = 0; i < front; ++i) {
      this._moving = [.. effects.Skip(i + 1).SelectMany(effect => effect.Variables)];
      this.StepsInFront(parts[i].Expression, into);
      if (parts[i].IsSpread) {
        var source = this.PartSource(collection, parts[i].Expression, type, moves.Take(front).Skip(i + 1).Any(moving => moving));
        values.Add(this.Once(Unsuspended(source, collection), into));
      } else {
        var value = this.Value(parts[i].Expression);
        values.Add(effects.Take(front).Skip(i + 1).All(effect => this.IsStill(parts[i].Expression, effect)) ? value : this.Once(value, into));
      }
    }

    this._moving = [.. effects.Skip(front).SelectMany(effect => effect.Variables)];
    // Only the copy of numbers has an operation of its own; anything else is gathered in a list.
    var made = !isInOrder && !type.IsList && type.Element!.IsNumeric ? this.JoinedArray(IrType.Array(type.Element), parts, values, effects.Skip(front).Any(effect => effect.Any || effect.Variables.Count > 0), into)
      : this.JoinedList(type.IsList ? type : IrType.List(type.Element!), collection, parts, values, into);
    this._moving = outer;
    return type.IsList || made.Type.IsArray ? made : (IrLocalRef)this.Once(CollectionOp(IrCollectionOp.ListCopyToArray, made.Type, made), into);
  }

  private IrExpr PartSource(CollectionExpressionSyntax collection, ExpressionSyntax spread, IrType type, bool isMoving)
    => this.SpreadSource(collection, spread, type, isMoving) is { Type.IsLazySequence: false } source ? source
      : throw new UnsupportedException(spread, "a spread of a sequence beside other elements of a collection expression");

  /// <summary>Whether evaluating an expression stores an element by a step, which changes no variable and no field.</summary>
  private static bool StoresElement(ExpressionSyntax expression)
    => expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(node => StepOf(node) is ElementAccessExpressionSyntax);

  /// <summary>The parts in an array of their whole length.</summary>
  private IrLocalRef JoinedArray(IrType type, List<Part> parts, List<IrExpr> values, bool isMoving, List<IrStmt> into) {
    var lengths = values.Select((value, i) => parts[i].IsSpread ? LengthOf(value) : null).ToList();
    var array = (IrLocalRef)this.Once(new IrNewArray(type, Position(lengths, parts.Count - values.Count)), into);
    for (var i = 0; i < values.Count; ++i) {
      var position = Position(lengths.Take(i), 0);
      if (!parts[i].IsSpread)
        into.Add(new IrStore(array, position, values[i]));
      else if (values[i].Type.IsArray)
        into.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [values[i], new IrConst(IrType.I32, 0), array, position, lengths[i]!])));
      else if (values[i].Type.IsView)
        into.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [values[i], new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(type.Element!), position is IrConst { Value: 0 } ? [array] : [array, position])])));
      else
        this.CountedRun(values[i], lengths[i]!, (index, element) => new IrStore(array, position is IrConst { Value: 0 } ? index : new IrBinary(IrBinaryOp.Add, position, index), element), into);
    }

    // The elements behind the last spread may change what the lengths are read from.
    var end = Position(lengths, 0);
    if (isMoving)
      end = this.Once(end, into);

    for (var i = values.Count; i < parts.Count; ++i) {
      this.StepsInFront(parts[i].Expression, into);
      into.Add(new IrStore(array, Sum(end, i - values.Count), this.Value(parts[i].Expression)));
    }

    return array;
  }

  /// <summary>The parts in a new list; those without a value yet are evaluated and appended one after the other.</summary>
  private IrLocalRef JoinedList(IrType type, CollectionExpressionSyntax collection, List<Part> parts, List<IrExpr> values, List<IrStmt> into) {
    var list = (IrLocalRef)this.Once(CollectionOp(IrCollectionOp.ListNew, type), into);
    for (var i = 0; i < parts.Count; ++i) {
      var (expression, isSpread) = parts[i];
      if (i >= values.Count)
        this.StepsInFront(expression, into);

      var value = i < values.Count ? values[i] : isSpread ? this.PartSource(collection, expression, type, false) : this.Value(expression);
      if (isSpread)
        this.AppendRun(type, list, value, collection, into);
      else
        into.Add(new IrExprStmt(CollectionOp(IrCollectionOp.ListAdd, type, list, value)));
    }

    return list;
  }

  /// <summary>The number of elements of parts, <see langword="null"/> standing for one element, and <paramref name="more"/> behind them.</summary>
  private static IrExpr Position(IEnumerable<IrExpr?> lengths, int more) {
    IrExpr? sum = null;
    foreach (var length in lengths)
      if (length is null)
        ++more;
      else
        sum = sum is null ? length : new IrBinary(IrBinaryOp.Add, sum, length);

    return sum is null ? new IrConst(IrType.I32, more) : Sum(sum, more);
  }

  private static IrExpr Sum(IrExpr position, int more) => more == 0 ? position : new IrBinary(IrBinaryOp.Add, position, new IrConst(IrType.I32, more));

  private static IrExpr LengthOf(IrExpr source)
    => source.Type.IsList ? CollectionOp(IrCollectionOp.ListCount, source.Type, source)
      : source.Type.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [source])
      : new IrArrayLength(source);

  /// <summary>
  /// Returns the value of an expression. <c>c ? x : [.. a, y]</c> and <c>c ? d[p++] : x</c>, also nested, are an <c>if</c>
  /// with a return in each branch, as a joined collection is made, and a step taken (#3099), in front of a statement.
  /// </summary>
  /// <param name="returned">The expression.</param>
  /// <param name="into">The statements the return is added to.</param>
  /// <param name="convert">What the conditional expressions around it are converted to as a whole, one after the other, or <see langword="null"/>.</param>
  private void Return(ExpressionSyntax returned, List<IrStmt> into, Func<IrExpr, IrExpr>? convert = null) {
    if (this.ReturnObjectChoice(returned, into, convert))
      return;

    if (Bare(returned) is ConditionalExpressionSyntax choice && Arms(choice).Any(arm => IsJoined(arm) || this.TakesStep(arm))) {
      var converted = this.Map(model.GetTypeInfo(returned).ConvertedType, returned);
      this.StepsInFront(choice.Condition, into);
      into.Add(new IrIf(this.Value(choice.Condition), Arm(choice.WhenTrue), Arm(choice.WhenFalse)));
      return;

      IrBlock Arm(ExpressionSyntax arm) {
        var statements = new List<IrStmt>();
        this.Return(arm, statements, Whole);
        return new IrBlock(statements);
      }

      IrExpr Whole(IrExpr value) {
        var whole = converted.IsView ? ToView(value, converted) : this.Converted(value, converted);
        return convert is null ? whole : convert(whole);
      }
    }

    if (Bare(returned) is ThrowExpressionSyntax thrown) {
      into.Add(new IrThrow(this.Thrown(thrown.Expression)));
      return;
    }

    this.StepsInFront(returned, into);
    var value = this.Initialized(returned, into).Value;
    into.Add(new IrReturn(convert is null ? value : convert(value)));
  }

  /// <summary>Whether an expression takes a step that is a store of its own.</summary>
  private bool TakesStep(ExpressionSyntax expression) => expression
    .DescendantNodesAndSelf(node => node is not AnonymousFunctionExpressionSyntax)
    .OfType<ExpressionSyntax>()
    .Any(node => StepOf(node) is { } operand && this.IsSteppedInFront(operand));

  /// <summary>The values a conditional expression chooses from, those of one that is an arm of it among them.</summary>
  private static IEnumerable<ExpressionSyntax> Arms(ConditionalExpressionSyntax choice)
    => new[] { Bare(choice.WhenTrue), Bare(choice.WhenFalse) }.SelectMany(arm => arm is ConditionalExpressionSyntax inner ? Arms(inner) : [arm]);

}
