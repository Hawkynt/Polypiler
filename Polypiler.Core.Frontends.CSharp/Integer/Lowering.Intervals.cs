using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The values an integer can have, read from the form of its expression alone (#3083): constants, narrow
/// types, masks, remainders and shifts, variables written once and the counters of <c>for</c> loops.
/// Where a step could leave its type and wrap around, or nothing is known, it is every value of the type.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>What was found for each variable, where it stands in the loop it counts or not, so that a chain of sums over variables does not double the work at each.</summary>
  private readonly Dictionary<(BoundModel Model, SyntaxNode Declaration, bool IsCounting), (BigInteger Least, BigInteger Most)?> _variableIntervals = [];

  /// <summary>The least and the greatest value an integer expression can have where it stands.</summary>
  private (BigInteger Least, BigInteger Most) IntervalOf(ExpressionSyntax expression) => this.KnownInterval(expression) ?? (long.MinValue, ulong.MaxValue);

  private (BigInteger Least, BigInteger Most)? KnownInterval(ExpressionSyntax expression) {
    if (model.GetConstantValue(expression) is { HasValue: true, Value: { } constant })
      return IntegerOf(constant) is { } number ? Exactly(number) : null;

    if (TypeInterval(model.GetTypeInfo(expression).Type) is not { } every)
      return null;

    var known = expression switch {
      ParenthesizedExpressionSyntax inner => this.KnownInterval(inner.Expression),
      CheckedExpressionSyntax inner => this.KnownInterval(inner.Expression),
      CastExpressionSyntax cast => this.KnownInterval(cast.Expression),
      ConditionalExpressionSyntax choice => Hull(this.KnownInterval(choice.WhenTrue), this.KnownInterval(choice.WhenFalse)),
      BinaryExpressionSyntax binary when model.GetSymbolInfo(binary).Symbol is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator }
        && this.KnownInterval(binary.Left) is { } left && this.KnownInterval(binary.Right) is { } right
        => Combined(binary.Kind(), left, right, model.GetTypeInfo(binary).Type!.SpecialType is SpecialType.System_Int64 or SpecialType.System_UInt64 ? 63 : 31),
      InvocationExpressionSyntax call when this.MeasuredGrid(call) is { } table => Exactly(this.GridLength(call, table).Value),
      IdentifierNameSyntax name when model.GetSymbolInfo(name).Symbol is ILocalSymbol { IsRef: false } local => this.VariableInterval(name, local),
      _ => null
    };
    return known is { } found && found.Least >= every.Least && found.Most <= every.Most ? found : every;
  }

  private static (BigInteger Least, BigInteger Most) Exactly(BigInteger value) => (value, value);

  private static (BigInteger Least, BigInteger Most)? Hull((BigInteger Least, BigInteger Most)? one, (BigInteger Least, BigInteger Most)? other)
    => one is { } a && other is { } b ? (BigInteger.Min(a.Least, b.Least), BigInteger.Max(a.Most, b.Most)) : null;

  /// <summary>What an operator makes of two intervals, as if the integers had no end.</summary>
  private static (BigInteger Least, BigInteger Most)? Combined(SyntaxKind op, (BigInteger Least, BigInteger Most) left, (BigInteger Least, BigInteger Most) right, int widest) {
    switch (op) {
      case SyntaxKind.AddExpression:
        return (left.Least + right.Least, left.Most + right.Most);
      case SyntaxKind.SubtractExpression:
        return (left.Least - right.Most, left.Most - right.Least);
      case SyntaxKind.MultiplyExpression:
        BigInteger[] corners = [left.Least * right.Least, left.Least * right.Most, left.Most * right.Least, left.Most * right.Most];
        return (corners.Min(), corners.Max());
      case SyntaxKind.DivideExpression when right.Least == right.Most && right.Least > 0:
        return (left.Least / right.Least, left.Most / right.Least);
      case SyntaxKind.ModuloExpression when right.Least > 0:
        var rest = right.Most - 1;
        return (left.Least >= 0 ? 0 : BigInteger.Max(left.Least, -rest), left.Most <= 0 ? 0 : BigInteger.Min(left.Most, rest));
      case SyntaxKind.BitwiseAndExpression when left.Least >= 0 || right.Least >= 0:
        return (0, left.Least < 0 ? right.Most : right.Least < 0 ? left.Most : BigInteger.Min(left.Most, right.Most));
      case SyntaxKind.RightShiftExpression when right.Least == right.Most && right.Least >= 0 && right.Least <= widest:
        return (left.Least >> (int)right.Least, left.Most >> (int)right.Least);
      default:
        return null;
    }
  }

  /// <summary>The values of a variable that is written only where it is declared, or that counts a <c>for</c> loop, in the body of it.</summary>
  private (BigInteger Least, BigInteger Most)? VariableInterval(IdentifierNameSyntax name, ILocalSymbol local) {
    if (local.DeclaringSyntaxReferences is not [var reference] || reference.GetSyntax() is not VariableDeclaratorSyntax { Initializer.Value: { } initial, Parent.Parent: { } declaration } declarator)
      return null;

    var key = (model, declarator, declaration is ForStatementSyntax { Statement: var body } && body.Span.Contains(name.Span));
    if (!this._variableIntervals.TryGetValue(key, out var found))
      this._variableIntervals[key] = found = this.WrittenInterval(local, initial, declaration, key.Item3);

    return found;
  }

  private (BigInteger Least, BigInteger Most)? WrittenInterval(ILocalSymbol local, ExpressionSyntax initial, SyntaxNode declaration, bool isCounting) {
    // The sections of a switch share their variables.
    var scope = declaration is ForStatementSyntax ? declaration : declaration.Parent is SwitchSectionSyntax { Parent: { } sections } ? sections : declaration.Parent!;
    var writes = scope.DescendantNodes().OfType<IdentifierNameSyntax>().Where(use => use.Identifier.Text == local.Name && IsWrite(use)).ToList();
    if (writes.Count == 0)
      return this.KnownInterval(initial);

    if (declaration is not ForStatementSyntax { Condition: { } condition } loop || !isCounting || writes.Count > 1)
      return null;

    var step = loop.Incrementors.Select(incrementor => this.StepBy(incrementor, writes[0])).FirstOrDefault(by => by is not null);
    if (step is not { } by || this.KnownInterval(initial) is not { } start || TypeInterval(local.Type) is not { } every)
      return null;

    foreach (var test in Conjuncts(condition)) {
      if (test.Left is not IdentifierNameSyntax tested || tested.Identifier.Text != local.Name || this.KnownInterval(test.Right) is not { } bound)
        continue;

      // The step from the last value the condition lets through must not wrap around to one it lets through again.
      switch (test.Kind()) {
        case SyntaxKind.LessThanExpression when by > 0 && bound.Most - 1 + by <= every.Most:
          return (start.Least, bound.Most - 1);
        case SyntaxKind.LessThanOrEqualExpression when by > 0 && bound.Most + by <= every.Most:
          return (start.Least, bound.Most);
        case SyntaxKind.GreaterThanExpression when by < 0 && bound.Least + 1 + by >= every.Least:
          return (bound.Least + 1, start.Most);
        case SyntaxKind.GreaterThanOrEqualExpression when by < 0 && bound.Least + by >= every.Least:
          return (bound.Least, start.Most);
      }
    }

    return null;
  }

  /// <summary>The comparisons that all hold where a condition holds.</summary>
  private static IEnumerable<BinaryExpressionSyntax> Conjuncts(ExpressionSyntax condition) => condition switch {
    ParenthesizedExpressionSyntax inner => Conjuncts(inner.Expression),
    BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both => Conjuncts(both.Left).Concat(Conjuncts(both.Right)),
    BinaryExpressionSyntax test => [test],
    _ => []
  };

  /// <summary>By how much a step of a <c>for</c> changes the variable it writes, or <see langword="null"/> where that is no constant.</summary>
  private BigInteger? StepBy(ExpressionSyntax incrementor, IdentifierNameSyntax written) => incrementor switch {
    PrefixUnaryExpressionSyntax prefix when prefix.Operand == written => prefix.IsKind(SyntaxKind.PreIncrementExpression) ? 1 : -1,
    PostfixUnaryExpressionSyntax postfix when postfix.Operand == written => postfix.IsKind(SyntaxKind.PostIncrementExpression) ? 1 : -1,
    AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } sum when sum.Left == written => this.ConstantOf(sum.Right),
    AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SubtractAssignmentExpression } difference when difference.Left == written => -this.ConstantOf(difference.Right),
    _ => null
  };

  private BigInteger? ConstantOf(ExpressionSyntax expression) => model.GetConstantValue(expression) is { HasValue: true, Value: { } value } ? IntegerOf(value) : null;

  /// <summary>Whether a name stands where the variable could be written, or be given a second name.</summary>
  private static bool IsWrite(IdentifierNameSyntax name) {
    ExpressionSyntax whole = name;
    while (whole.Parent is ParenthesizedExpressionSyntax outer)
      whole = outer;

    return whole.Parent switch {
      AssignmentExpressionSyntax assignment => assignment.Left == whole,
      PrefixUnaryExpressionSyntax prefix => prefix.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.AddressOfExpression,
      PostfixUnaryExpressionSyntax => true,
      ArgumentSyntax { Parent: TupleExpressionSyntax } => true,
      ArgumentSyntax argument => argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword,
      RefExpressionSyntax => true,
      _ => false
    };
  }

  /// <summary>Every value of an integer type, or <see langword="null"/> for any other type.</summary>
  private static (BigInteger Least, BigInteger Most)? TypeInterval(ITypeSymbol? type) => type?.SpecialType switch {
    SpecialType.System_SByte => (sbyte.MinValue, sbyte.MaxValue),
    SpecialType.System_Byte => (byte.MinValue, byte.MaxValue),
    SpecialType.System_Int16 => (short.MinValue, short.MaxValue),
    SpecialType.System_UInt16 => (ushort.MinValue, ushort.MaxValue),
    SpecialType.System_Char => (char.MinValue, char.MaxValue),
    SpecialType.System_Int32 => (int.MinValue, int.MaxValue),
    SpecialType.System_UInt32 => (uint.MinValue, uint.MaxValue),
    SpecialType.System_Int64 => (long.MinValue, long.MaxValue),
    SpecialType.System_UInt64 => (ulong.MinValue, ulong.MaxValue),
    _ => null
  };

  private static BigInteger? IntegerOf(object constant) => constant switch {
    char letter => letter,
    sbyte or byte or short or ushort or int or uint or long => System.Convert.ToInt64(constant),
    ulong number => number,
    _ => null
  };

}
