using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Patterns on scalar values (#2991): <c>is</c>, <c>switch</c> expressions and pattern labels of
/// <c>switch</c> statements with constant, relational, <c>not</c>, <c>and</c> and <c>or</c> patterns, as
/// the comparisons they are. The operand is evaluated once and first; every test after the first
/// reads the temporary the first one assigned.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>What the compiler reports on a <c>switch</c> expression some value finds no arm in.</summary>
  private static readonly HashSet<string> _leavesValuesOut = ["CS8509", "CS8524", "CS8655", "CS8846", "CS8847"];

  /// <summary>
  /// The operand of patterns, already of the type its comparisons are computed in: the first test, in
  /// the order of the source, evaluates it, the others read what it was.
  /// </summary>
  private sealed class Operand(IrExpr first, Func<IrExpr> again, bool isPlain) {

    /// <summary>A tuple written where it is tested, which is never read as a whole.</summary>
    /// <param name="parts">The operands its parts are.</param>
    public Operand(IReadOnlyList<Operand> parts) : this(new IrConst(IrType.Bool, 1), () => new IrConst(IrType.Bool, 1), true) => this.Parts = parts;

    /// <summary>The parts of a tuple; none for any other operand.</summary>
    public IReadOnlyList<Operand> Parts { get; } = [];

    private bool _isRead = isPlain;

    /// <summary>The operand for the next test.</summary>
    public IrExpr Next() {
      if (this._isRead)
        return again();

      this._isRead = true;
      return first;
    }

    /// <summary>Whether a test has evaluated the operand, or it is a variable or a constant, which needs none.</summary>
    public bool IsEvaluated => this._isRead;

  }

  /// <summary><c>x is p</c> with a pattern on a scalar.</summary>
  private IrExpr IsPattern(IsPatternExpressionSyntax test)
    => this.IsPropertyPattern(test.Pattern) ? this.PropertyTest(test.Pattern, this.Read(test.Expression)) : this.Test(test.Pattern, this.PatternOperand(test.Expression, null, Tests(test.Pattern), []));

  /// <summary><c>x is C</c> with the name of a constant, which the parser reads as that of a type.</summary>
  private IrExpr IsConstant(BinaryExpressionSyntax test)
    => this.EqualTo(test.Right, this.PatternOperand(test.Left, null, 1, []).Next());

  /// <summary>
  /// A <c>switch</c> expression as a chain of conditional expressions. The last arm needs no test: the
  /// compiler says whether the arms cover every value, and an expression that leaves some out is refused.
  /// </summary>
  private IrExpr SwitchExpression(SwitchExpressionSyntax choice, IrType type) {
    var conditions = this.SwitchTests(choice);
    var arms = choice.Arms;
    var value = this.Value(arms[^1].Expression);
    for (var index = conditions.Count - 1; index >= 0; --index)
      value = this.Chosen(conditions[index], this.Value(arms[index].Expression), value, type, choice);

    return value;
  }

  /// <summary>The tests of the arms of a <c>switch</c> expression, of all but the last.</summary>
  private List<IrExpr> SwitchTests(SwitchExpressionSyntax choice) {
    if (this.LeavesValuesOut(choice))
      throw new UnsupportedException(choice, "a switch expression that does not cover every value");

    var arms = choice.Arms;
    var tested = arms.Take(arms.Count - 1).ToList();
    var operand = this.PatternOperand(choice.GoverningExpression, null, arms.Sum(arm => Tests(arm.Pattern)), tested.Select(arm => arm.WhenClause));
    var conditions = tested.Select(arm => this.Guarded(arm.Pattern, arm.WhenClause, operand, choice.GoverningExpression)).ToList();
    if (tested.Count == 0 && !operand.IsEvaluated)
      throw Unread(choice.GoverningExpression);

    return conditions;
  }

  /// <summary>
  /// The position of the section a <c>switch</c> statement with a pattern among its labels runs, or -1
  /// for none: the first section, in the order of the source, one of whose labels holds.
  /// </summary>
  private IrLocalRef PatternSelector(SwitchStatementSyntax choice, IrExpr? value, List<IrStmt> before) {
    var labels = choice.Sections.SelectMany(section => section.Labels).ToList();
    var operand = this.PatternOperand(choice.Expression, value, labels.Sum(label => label switch {
      CasePatternSwitchLabelSyntax pattern => Tests(pattern.Pattern),
      CaseSwitchLabelSyntax => 1,
      _ => 0
    }), labels.Select(label => (label as CasePatternSwitchLabelSyntax)?.WhenClause));
    var conditions = new List<IrExpr?>();
    foreach (var section in choice.Sections) {
      IrExpr? matches = null;
      foreach (var label in section.Labels) {
        var test = label switch {
          CasePatternSwitchLabelSyntax pattern => this.Guarded(pattern.Pattern, pattern.WhenClause, operand, choice.Expression),
          CaseSwitchLabelSyntax constant => this.EqualTo(constant.Value, operand.Next()),
          _ => null
        };
        if (test is not null)
          matches = matches is null ? test : new IrBinary(IrBinaryOp.LogicalOr, matches, test);
      }

      conditions.Add(matches);
    }

    IrExpr selector = new IrConst(IrType.I32, -1);
    for (var index = conditions.Count - 1; index >= 0; --index)
      if (conditions[index] is { } condition)
        selector = new IrConditional(condition, new IrConst(IrType.I32, index), selector);

    var chosen = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    before.Add(new IrDeclare(chosen, selector));
    return new IrLocalRef(chosen);
  }

  /// <summary>Whether the compiler finds a value no arm takes, also where the source switches its warning off.</summary>
  private bool LeavesValuesOut(SwitchExpressionSyntax choice) {
    if (choice.Arms is [.., { Pattern: DiscardPatternSyntax, WhenClause: null }])
      return false;

    var compilation = model.Compilation.WithOptions(model.Compilation.Options.WithReportSuppressedDiagnostics(true));
    return compilation.GetSemanticModel(choice.SyntaxTree).GetDiagnostics(choice.Span)
      .Any(diagnostic => _leavesValuesOut.Contains(diagnostic.Id) && diagnostic.Location.SourceSpan == choice.SwitchKeyword.Span);
  }

  /// <summary>How many comparisons a pattern makes with its operand; a pattern of another kind is refused by it.</summary>
  private static int Tests(PatternSyntax pattern) => pattern switch {
    DiscardPatternSyntax => 0,
    ConstantPatternSyntax or RelationalPatternSyntax => 1,
    ParenthesizedPatternSyntax parenthesized => Tests(parenthesized.Pattern),
    UnaryPatternSyntax negated => Tests(negated.Pattern),
    BinaryPatternSyntax both => Tests(both.Left) + Tests(both.Right),
    RecursivePatternSyntax { Type: null, PropertyPatternClause: null, Designation: null, PositionalPatternClause: { } parts } => parts.Subpatterns.Sum(part => Tests(part.Pattern)),
    _ => throw new UnsupportedException(pattern, pattern.Kind().ToString())
  };

  /// <summary>
  /// The value patterns test, promoted as the operators promote it. It is copied when it is read more
  /// than once and is more than a variable, and a variable is where a <c>when</c> clause may write it.
  /// </summary>
  private Operand PatternOperand(ExpressionSyntax expression, IrExpr? value, int tests, IEnumerable<WhenClauseSyntax?> clauses) {
    if (Bare(expression) is TupleExpressionSyntax tuple)
      return this.TupleOperand(tuple);

    value ??= this.Value(expression);
    RequireTested(value.Type, expression);
    var isPlain = value is IrLocalRef or IrConst or IrStrConst && !clauses.Any(MayWrite);
    value = Compared(value);
    if (isPlain || tests <= 1)
      return new Operand(value, () => value, isPlain);

    var temporary = this.BoundLocal(value.Type);
    return new Operand(new IrBind(temporary, value), () => new IrLocalRef(temporary), false);
  }

  /// <summary>Refuses an operand of a type no pattern taken here tests.</summary>
  private static void RequireTested(IrType type, ExpressionSyntax expression) {
    if (!(type.IsInteger || type.IsFloat || type.IsEnum || type.IsString || type == IrType.Bool))
      throw new UnsupportedException(expression, $"a pattern on {type}");
  }

  /// <summary>Whether a <c>when</c> clause holds something that writes a variable: an assignment, a step or a call.</summary>
  private static bool MayWrite(WhenClauseSyntax? clause) => clause is not null && clause.DescendantNodes().Any(node => node
    is AssignmentExpressionSyntax or InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or PostfixUnaryExpressionSyntax
    or PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression });

  /// <summary>An operand as the comparisons of C# take it: an integer below 32 bits as an <c>int</c>, anything else as it is.</summary>
  private static IrExpr Compared(IrExpr value)
    => value.Type is { IsInteger: true, IsEnum: false } type ? Convert(value, Promoted(type)) : value;

  /// <summary>A pattern and the <c>when</c> clause behind it.</summary>
  private IrExpr Guarded(PatternSyntax pattern, WhenClauseSyntax? clause, Operand operand, ExpressionSyntax expression) {
    if (Tests(pattern) > 0) {
      var test = this.Test(pattern, operand);
      return clause is null ? test : new IrBinary(IrBinaryOp.LogicalAnd, test, this.Value(clause.Condition));
    }

    // Only a when clause lets another arm follow a discard.
    return operand.IsEvaluated ? this.Value(clause!.Condition) : throw Unread(expression);
  }

  private static UnsupportedException Unread(ExpressionSyntax operand) => new(operand, "a switch on an operand no pattern reads");

  /// <summary>Whether the operand matches a pattern <see cref="Tests"/> admits, tested from left to right.</summary>
  private IrExpr Test(PatternSyntax pattern, Operand operand) {
    switch (pattern) {
      case ParenthesizedPatternSyntax parenthesized:
        return this.Test(parenthesized.Pattern, operand);
      case UnaryPatternSyntax negated:
        var test = this.Test(negated.Pattern, operand);
        return test is IrBinary { Op: IrBinaryOp.Equal } equal ? equal with { Op = IrBinaryOp.NotEqual } : new IrUnary(IrUnaryOp.LogicalNot, test);
      case BinaryPatternSyntax both:
        var left = this.Test(both.Left, operand);
        return new IrBinary(both.IsKind(SyntaxKind.AndPattern) ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, left, this.Test(both.Right, operand));
      case ConstantPatternSyntax constant:
        return this.EqualTo(constant.Expression, operand.Next());
      case RecursivePatternSyntax positional:
        return this.TupleTest(positional, operand);
      default:
        var relation = (RelationalPatternSyntax)pattern;
        var op = relation.OperatorToken.Kind() switch {
          SyntaxKind.LessThanToken => IrBinaryOp.Less,
          SyntaxKind.LessThanEqualsToken => IrBinaryOp.LessOrEqual,
          SyntaxKind.GreaterThanToken => IrBinaryOp.Greater,
          _ => IrBinaryOp.GreaterOrEqual
        };
        return this.Comparison(op, operand.Next(), relation.Expression);
    }
  }

  /// <summary>Whether the operand equals a constant.</summary>
  private IrExpr EqualTo(ExpressionSyntax constant, IrExpr operand) {
    if (model.GetConstantValue(constant) is not { HasValue: true, Value: { } folded })
      throw new UnsupportedException(constant, model.GetConstantValue(constant).HasValue ? "null in a pattern" : "a type in a pattern");

    if (operand.Type.IsString)
      return Str(IrIntrinsicOp.StrEquals, IrType.Bool, operand, StringConstant(folded, constant));

    if (folded is bool isTrue)
      return isTrue ? operand : new IrUnary(IrUnaryOp.LogicalNot, operand);

    // A pattern finds a NaN, which no comparison does.
    return folded is double.NaN or float.NaN
      ? throw new UnsupportedException(constant, "a NaN as a pattern")
      : this.Comparison(IrBinaryOp.Equal, operand, constant);
  }

  /// <summary>The comparison of the operand with a constant, which the compiler converted to the type of the operand.</summary>
  private IrExpr Comparison(IrBinaryOp op, IrExpr operand, ExpressionSyntax constant) {
    var value = this.Value(constant);
    return operand.Type.IsEnum
      ? EnumBinary(op, operand, value, IrType.Bool, constant, false)
      : Binary(op, operand, Compared(value), constant, false);
  }

}
