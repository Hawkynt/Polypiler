using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Loops;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Texts of one unit that are only looked at, a part of O0010. JavaScript has no character: <c>s[i]</c> and
/// <c>String.fromCharCode(b)</c> are texts, so <c>c &gt;= '0'</c> compares two texts and <c>c.charCodeAt(0)</c> reads a unit out of
/// one. Here the variable is the unit, a comparison with another unit is one of two numbers, and a read is the variable.
/// </summary>
/// <remarks>
/// A variable becomes the unit where that saves a read or a comparison and at most one place still asks for the text, which
/// is made there. It stays a text where it is written again, or where a closure or a reference knows it.
/// </remarks>
internal sealed class CppUnitTexts : CppMapper {

  private readonly IReadOnlyDictionary<IrLocal, IrLocal> _units;

  private CppUnitTexts(IReadOnlyDictionary<IrLocal, IrLocal> units) => this._units = units;

  /// <summary>The module with units in the place of such texts.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(function => IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit } || Simplified(node) is not null) ? Rewritten(function) : function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Rewritten(IrFunction function) {
    var reads = IrTree.Nodes(function.Body).OfType<IrLocalRef>().CountBy(read => read.Local).ToDictionary();
    var units = Candidates(function).ToDictionary(pair => pair.Text, pair => pair.Unit);
    while (true) {
      var body = new CppUnitTexts(units).Block(function.Body);
      var texts = TextsOf(body, units.Values.ToHashSet());
      // All of them at first, as two of them may be compared with each other; one that has to stay a text can keep others.
      var kept = units.Where(pair => texts.GetValueOrDefault(pair.Value) is var (total, costly) && (total >= reads.GetValueOrDefault(pair.Key) || costly > 1)).Select(pair => pair.Key).ToList();
      if (kept.Count == 0) {
        if (units.Count == 0 && !IrTree.Nodes(function.Body).Any(node => Simplified(node) is not null))
          return function;

        // The length of one unit answers the tests in front of its reads.
        var changed = function with { Body = body, Locals = [.. function.Locals.Select(local => units.GetValueOrDefault(local, local))] };
        return CppDecidedConditions.Decide(new IrModule("units", [changed])).Functions[0];
      }

      foreach (var text in kept)
        units.Remove(text);
    }
  }

  /// <summary>The variables that hold the text of one unit as long as there are, each with the variable of the unit.</summary>
  private static IEnumerable<(IrLocal Text, IrLocal Unit)> Candidates(IrFunction function) {
    var statements = IrBodies.Statements(function.Body).ToList();
    var nodes = IrTree.Nodes(function.Body).ToList();
    var hidden = nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals))
      .Concat(nodes.OfType<IrBlockValue>().SelectMany(value => LoopCounters.WrittenOrDeclared(value.Body.Statements)))
      .Concat(nodes.OfType<IrRef>().Select(reference => IrReferences.Root(reference.Place)).OfType<IrLocal>())
      .Concat(IrBodies.Writes(function.Body).Keys)
      .Concat(function.Parameters).ToHashSet();
    foreach (var declarations in statements.SelectMany(statement => LoopCounters.Declared(statement).Select(local => (Local: local, Statement: statement))).GroupBy(declared => declared.Local)) {
      var units = declarations.Select(declared => declared.Statement is IrDeclare { Initializer: IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit, Arguments: [var unit] } } ? unit.Type : null).Distinct().ToList();
      if (units is not [{ } type] || hidden.Contains(declarations.Key))
        continue;

      var unit = declarations.Key with { Type = type };
      if (!function.Locals.Contains(unit) && !function.Parameters.Contains(unit))
        yield return (declarations.Key, unit);
    }
  }

  /// <summary>How many places make the text of each unit, and how many of them cost a copy: one in a loop counts twice, one that is joined to others or matched with a pattern not at all.</summary>
  private static Dictionary<IrLocal, (int Total, int Costly)> TextsOf(IrBlock body, IReadOnlySet<IrLocal> units) {
    var texts = new Dictionary<IrLocal, (int Total, int Costly)>();
    Walk(body, []);
    return texts;

    void Walk(IrStmt statement, IReadOnlyList<IrBlock> loops) {
      foreach (var expression in IrTree.Expressions(statement))
        Count(expression, loops, isCheap: false);
      foreach (var block in statement is IrBlock inner ? [inner] : IrTree.Blocks(statement))
        foreach (var nested in block.Statements)
          Walk(nested, statement is IrBlock or IrIf or IrSwitch or IrTry ? loops : [.. loops, block]);
    }

    void Count(IrExpr expression, IReadOnlyList<IrBlock> loops, bool isCheap) {
      if (expression is IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit, Arguments: [IrLocalRef { Local: var unit }] } && units.Contains(unit)) {
        var (total, costly) = texts.GetValueOrDefault(unit);
        // A variable declared in the loop is a new one in each pass.
        texts[unit] = (total + 1, costly + (isCheap ? 0 : loops.All(loop => Declares(loop, unit)) ? 1 : 2));
      } else
        foreach (var operand in IrTree.Operands(expression))
          Count(operand, loops, expression is IrIntrinsic { Op: IrIntrinsicOp.StrConcat or IrIntrinsicOp.RegexTest });
    }
  }

  private static bool Declares(IrBlock block, IrLocal local) => IrBodies.Statements(block).Any(statement => LoopCounters.Declared(statement).Contains(local));

  protected override IrStmt Statement(IrStmt statement) => statement is IrDeclare { Initializer: IrIntrinsic { Arguments: [var value] } } declaration && this._units.TryGetValue(declaration.Local, out var unit)
    ? new IrDeclare(unit, this.Value(value)) { Origins = declaration.Origins }
    : base.Statement(statement);

  protected override IrExpr Value(IrExpr expression) {
    if (expression is IrLocalRef { Local: var read } && this._units.TryGetValue(read, out var unit))
      return new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrLocalRef(unit)]) { Origins = expression.Origins };

    var inside = this.Inside(expression);
    return Simplified(inside) ?? inside;
  }

  /// <summary>What an expression over the text of one unit is of the unit, and a constant over a constant text; <see langword="null"/> for any other.</summary>
  private static IrExpr? Simplified(IrExpr expression) => expression switch {
    IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit, Arguments: [var unit] }] } when IrPurity.IsPure(unit) => new IrConst(IrType.I32, 1),
    IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit, Arguments: [var unit] }, IrConst { Value: 0 }] } when unit.Type == expression.Type => unit,
    // "A".charCodeAt(0) is a number.
    IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrStrConst { Value: var text }] } => new IrConst(IrType.I32, text.Length),
    IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt, Arguments: [IrStrConst { Value: var text }, IrConst { Value: var index }] } when index >= 0 && index < text.Length => new IrConst(expression.Type, text[(int)index]),
    IrIntrinsic { Op: IrIntrinsicOp.StrIndexOf or IrIntrinsicOp.StrLastIndexOf or IrIntrinsicOp.StrContains, Arguments: [var text, IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit, Arguments: [var unit] }, ..] } search
      => search with { Arguments = [text, unit, .. search.Arguments.Skip(2)] },
    IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [var left, var right] } => Compared(IrBinaryOp.Equal, left, right),
    IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left: IrIntrinsic { Op: IrIntrinsicOp.StrCompareOrdinal, Arguments: [var left, var right] }, Right: IrConst { Value: 0 } } order => Compared(order.Op, left, right),
    _ => null
  };

  /// <summary>Two texts of one unit are as their units are; <see langword="null"/> where one may be another text.</summary>
  private static IrBinary? Compared(IrBinaryOp op, IrExpr left, IrExpr right) {
    // Where the unit may be missing, the text is empty: less than any unit and equal to none.
    if (left is IrConditional { Condition: var isThere, WhenTrue: var there, WhenFalse: IrStrConst { Value: "" } } && right is IrStrConst && NumberOf(there) is { } some && NumberOf(right) is { } other)
      return op is IrBinaryOp.Equal or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual
        ? new(IrBinaryOp.LogicalAnd, isThere, new IrBinary(op, some, other))
        : new(IrBinaryOp.LogicalOr, new IrUnary(IrUnaryOp.LogicalNot, isThere), new IrBinary(op, some, other));

    return (left, right) is not (IrStrConst, IrStrConst) && NumberOf(left) is { } first && NumberOf(right) is { } second ? new(op, first, second) : null;
  }

  /// <summary>The number of the unit a text is made of, as comparisons take it; <see langword="null"/> where it may be of another length.</summary>
  private static IrExpr? NumberOf(IrExpr text) => text switch {
    IrStrConst { Value: [var unit] } => new IrConst(IrType.I32, unit),
    IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit, Arguments: [var unit] } => new IrConvert(IrType.I32, unit, IrConversion.Wrap),
    _ => null
  };

}
