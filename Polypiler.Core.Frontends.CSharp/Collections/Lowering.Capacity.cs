using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Collections created with a capacity (#3045), <c>new List&lt;T&gt;(n)</c>: no program can tell the
/// collection from one created without, but a negative capacity throws. Where the capacity may be
/// negative, the check .NET makes stands in front of the statement, under the rules of
/// <see cref="StepsInFront"/>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The creations whose capacity was evaluated and checked in front of the statement they stand in.</summary>
  private readonly HashSet<BaseObjectCreationExpressionSyntax> _sized = [];

  /// <summary>The capacity a creation gives a <c>List</c>, <c>Dictionary</c> or <c>HashSet</c>, or a <c>MemoryStream</c>, as its only argument, or <see langword="null"/>.</summary>
  private ExpressionSyntax? CapacityOf(BaseObjectCreationExpressionSyntax creation)
    => (CollectionName(model.GetTypeInfo(creation).Type) is "List`1" or "Dictionary`2" or "HashSet`1" || StreamClasses.IsStream(model.GetTypeInfo(creation).Type))
      && model.GetSymbolInfo(creation).Symbol is IMethodSymbol { Parameters: [{ Type.SpecialType: SpecialType.System_Int32 }] }
      ? creation.ArgumentList!.Arguments[0].Expression
      : null;

  /// <summary>Evaluates and checks the capacity of a creation in front of the statement that begins with <paramref name="root"/>, where C# always takes it.</summary>
  private void CapacityInFront(BaseObjectCreationExpressionSyntax creation, ExpressionSyntax root, List<IrStmt> into) {
    if (this.CapacityOf(creation) is not { } capacity || !this.RunsFirst(creation, root, this.EffectsOf(capacity)))
      return;

    var value = this.Value(capacity);
    this._sized.Add(creation);
    if (!this.IsNeverNegative(capacity))
      into.Add(OutOfRangeWhere(Binary(IrBinaryOp.Less, value, new IrConst(IrType.I32, 0), capacity, false)));
    else if (!DoesNothing(value))
      into.Add(new IrExprStmt(value));
  }

  /// <summary>Whether a creation needs nothing for its capacity where it stands: it was checked in front, or cannot be negative and does nothing.</summary>
  private bool IsSized(BaseObjectCreationExpressionSyntax creation, ExpressionSyntax capacity)
    => this._sized.Contains(creation) || (this.IsNeverNegative(capacity) && DoesNothing(this.Value(capacity)));

  private static string UncheckedCapacity(string creation) => $"{creation} with a capacity that may be negative or has an effect, where it cannot be checked in front of the statement";

  /// <summary>Whether evaluating a capacity neither does anything nor traps; the length of an array that is <c>null</c> does.</summary>
  private static bool DoesNothing(IrExpr value) => value switch {
    IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Right: IrConst { Value: not 0 } } division => DoesNothing(division.Left),
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [IrLocalRef] } => true,
    _ => IrPurity.IsPure(value)
  };

  /// <summary>Whether the form of an expression alone shows that it is not negative: a constant, a length, an unsigned number narrower than <c>int</c>, and what divides, masks or shifts one down.</summary>
  private bool IsNeverNegative(ExpressionSyntax expression) {
    if (model.GetConstantValue(expression) is { HasValue: true, Value: var constant })
      return System.Convert.ToInt32(constant) >= 0;

    if (model.GetTypeInfo(expression).Type!.SpecialType is SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_Char)
      return true;

    return expression switch {
      ParenthesizedExpressionSyntax parenthesized => this.IsNeverNegative(parenthesized.Expression),
      MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" or "Count" } member => this.IsMeasured(model.GetTypeInfo(member.Expression).Type),
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.DivideExpression or (int)SyntaxKind.ModuloExpression } division => this.IsNeverNegative(division.Left) && this.IsNeverNegative(division.Right),
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.RightShiftExpression } shift => this.IsNeverNegative(shift.Left),
      BinaryExpressionSyntax { RawKind: (int)SyntaxKind.BitwiseAndExpression } mask => this.IsNeverNegative(mask.Left) || this.IsNeverNegative(mask.Right),
      _ => false
    };
  }

  /// <summary>Whether the <c>Length</c> or <c>Count</c> of a type is that of the base library, which is never negative.</summary>
  private bool IsMeasured(ITypeSymbol? type)
    => type is IArrayTypeSymbol or { SpecialType: SpecialType.System_String } || CollectionName(type) is not null || (type is INamedTypeSymbol named && ViewKind(named) is not null);

  /// <summary>The check that throws <c>ArgumentOutOfRangeException</c>.</summary>
  private static IrIf OutOfRangeWhere(IrExpr condition) => ThrownWhere(condition, IrExceptionClass.ArgumentOutOfRangeException);

  /// <summary>A check that throws an exception of a class of the base library without a message.</summary>
  private static IrIf ThrownWhere(IrExpr condition, IrClassType type)
    => new(condition, new IrBlock([new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []))]), null);

}
