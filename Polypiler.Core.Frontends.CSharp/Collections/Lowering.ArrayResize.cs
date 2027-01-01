using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>Array.Resize(ref place, size)</c> of numbers (#3591): where the length differs, a new array the kept elements
/// are copied into, stored in the place; the same length keeps the array, <c>null</c> becomes a new one, and a negative size is out of range. The
/// test for <c>null</c> is left out where <see cref="ArrayPresence"/> shows that the array is there.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers <c>Array.Resize</c> as a statement; <see langword="false"/> for any other call.</summary>
  private bool ArrayResize(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (!ArrayPresence.IsResize(model.GetSymbolInfo(invocation).Symbol))
      return false;

    if (invocation.ArgumentList.Arguments is not [{ NameColon: null } array, { NameColon: null } length])
      throw new UnsupportedException(invocation, "Array.Resize with named arguments");

    if (IsStepOfFor(invocation))
      throw new UnsupportedException(invocation, "Array.Resize as the step of a for");

    var place = Bare(array.Expression);
    var declared = model.GetTypeInfo(place).Type!;
    if (declared is not IArrayTypeSymbol { ElementType: not IArrayTypeSymbol } || this.Map(declared, place) is not { Element.IsNumeric: true } type)
      throw new UnsupportedException(place, $"Array.Resize of {declared.ToDisplayString()}");

    // What the size assigns is copied before, as C# takes the reference to the place first.
    var effects = this.EffectsOf(length.Expression);
    var outer = this._moving;
    this._moving = effects.Variables;
    var target = this.Target(place, into, true);
    this._moving = outer;
    var isHeld = this.IsInAnotherObject(place) && !this.IsStill(length.Expression, effects);
    if (isHeld && (effects.Variables.Count > 0 || effects.Fields.Count > 0 || !this.CallsOnlyMath(length.Expression)))
      throw new UnsupportedException(length, "Array.Resize of an array in another object with a size that has an effect");

    // An object that is null or an index out of range traps before a size that may trap.
    var held = isHeld ? this.Once(target.Read(), into) : null;
    var size = this.Once(this.Value(length.Expression), into);
    IrExpr Current() => held ?? target.Read();

    var made = this.Local($"$t{this._localBase + this._locals.Count}", type);
    var kept = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [new IrArrayLength(Current()), size]);
    List<IrStmt> check = this.IsNoNegative(length.Expression) ? [] : [OutOfRangeWhere(new IrBinary(IrBinaryOp.Less, size, Zero(IrType.I32)))];
    List<IrStmt> copy = [
      new IrDeclare(made, new IrNewArray(type, size)),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [Current(), Zero(IrType.I32), new IrLocalRef(made), Zero(IrType.I32), kept])),
      target.Write(new IrLocalRef(made))
    ];
    var differs = new IrBinary(IrBinaryOp.NotEqual, new IrArrayLength(Current()), size);
    // No length is negative, so the check stands behind the comparison where there is an array to compare.
    if (ArrayPresence.IsPresent(model.Inner, invocation, place, length.Expression))
      into.Add(new IrIf(differs, new([.. check, .. copy]), null));
    else {
      into.AddRange(check);
      into.Add(new IrIf(new IrIsNull(Current()), new([target.Write(new IrNewArray(type, size))]), new([new IrIf(differs, new(copy), null)])));
    }

    return true;
  }

  /// <summary>Whether the form of a size shows that it is not negative, which .NET refuses with an <c>ArgumentOutOfRangeException</c>.</summary>
  private bool IsNoNegative(ExpressionSyntax size) => size switch {
    ParenthesizedExpressionSyntax inner => this.IsNoNegative(inner.Expression),
    MemberAccessExpressionSyntax { Name.Identifier.Text: "Length", Expression: var measured } when model.GetTypeInfo(measured).Type is IArrayTypeSymbol => true,
    InvocationExpressionSyntax { ArgumentList.Arguments: [var one, var other] } call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method && method.ContainingType.ToDisplayString() == "System.Math"
      => method.Name == "Max" && (this.IsNoNegative(one.Expression) || this.IsNoNegative(other.Expression)) || method.Name == "Min" && this.IsNoNegative(one.Expression) && this.IsNoNegative(other.Expression),
    _ => this.IntervalOf(size).Least >= 0
  };

  private bool CallsOnlyMath(ExpressionSyntax expression) => expression.DescendantNodesAndSelf()
    .Where(node => node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or AwaitExpressionSyntax)
    .All(node => model.GetSymbolInfo(node).Symbol is IMethodSymbol method && method.ContainingType.ToDisplayString() == "System.Math");

  /// <summary>Whether taking a reference to a place may trap: a field of an object that is not <c>this</c>, or an element.</summary>
  private bool IsInAnotherObject(ExpressionSyntax place)
    => place is ElementAccessExpressionSyntax or MemberAccessExpressionSyntax { Expression: not ThisExpressionSyntax } && model.GetSymbolInfo(place).Symbol is not { IsStatic: true };

}
