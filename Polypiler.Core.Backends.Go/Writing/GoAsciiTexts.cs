using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The operations of a function on strings that a pattern has tested to hold only ASCII (#3478): each UTF-16 code
/// unit of such a string is one byte of Go's UTF-8. A string is known behind <c>if (!/^[0-9a-f]*$/.test(s)) throw …</c>
/// until something writes the variable.
/// </summary>
internal sealed class GoAsciiTexts {

  /// <summary>The most statements the intervals visit: one repeats a loop for every pass over the loops around it.</summary>
  private const long Budget = 20_000;

  /// <summary>The operations whose string is known.</summary>
  private readonly HashSet<IrExpr> _operations = new(ReferenceEqualityComparer.Instance);

  /// <summary>The starts of parts, converted from 64 bits, that are never negative and always fit 32.</summary>
  private readonly HashSet<IrExpr> _kept = new(ReferenceEqualityComparer.Instance);

  /// <summary>The variables that hold the length of a string for as long as they live.</summary>
  private readonly HashSet<IrLocal> _lengths = [];

  /// <summary>The variables something but an assignment of the function may write, or that a closure has a namesake of.</summary>
  private readonly HashSet<IrLocal> _shared = [];

  private RangeAnalysis? _ranges;

  /// <summary>Nothing is known.</summary>
  public static GoAsciiTexts None { get; } = new();

  /// <summary>What is known in a function.</summary>
  /// <param name="function">The function.</param>
  /// <returns>Its operations on strings known to be ASCII.</returns>
  public static GoAsciiTexts Of(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    // What a block value writes is not among the writes of the statement around it.
    if (!nodes.Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.RegexTest }) || nodes.Any(node => node is IrBlockValue))
      return None;

    var texts = new GoAsciiTexts();
    texts._shared.UnionWith(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals)));
    texts._shared.UnionWith(IrReferences.Bound(function));
    var written = TreeDataflow<ValueRange>.Assigned(function.Body).Concat(function.Parameters).CountBy(local => local).ToDictionary();
    texts._lengths.UnionWith(Statements(function.Body).OfType<IrDeclare>()
      .Where(declaration => declaration.Initializer is IrIntrinsic { Op: IrIntrinsicOp.StrLength } && written[declaration.Local] == 1 && !texts._shared.Contains(declaration.Local)).Select(declaration => declaration.Local));
    if (Blocks(function.Body).ToList() is var blocks && blocks.Distinct(ReferenceEqualityComparer.Instance).Count() == blocks.Count)
      texts._ranges = new(function, Budget);

    texts.Block(function.Body, []);
    return texts;
  }

  /// <summary>Whether the string an operation reads is known to be ASCII.</summary>
  public bool Knows(IrExpr operation) => this._operations.Contains(operation);

  /// <summary>Whether a conversion gives the start of a part unchanged, never negative.</summary>
  public bool Keeps(IrExpr conversion) => this._kept.Contains(conversion);

  /// <summary>Whether an expression is the length of a string, never negative.</summary>
  public bool IsLength(IrExpr expression) => expression is IrIntrinsic { Op: IrIntrinsicOp.StrLength } || expression is IrLocalRef read && this._lengths.Contains(read.Local);

  /// <summary>
  /// Whether a pattern only matches strings of ASCII. A match may start and end anywhere, so on every way through its
  /// program <c>^</c> has to stand in front of the first unit and <c>$</c> behind the last one.
  /// </summary>
  internal static bool PassesOnlyAscii(string pattern, string flags) {
    if (RegexOperations.ToProgram(pattern, flags) is not { } program)
      return false;

    var seen = new HashSet<(int At, Place Place)> { (0, Place.Anywhere) };
    var open = new Stack<(int At, Place Place)>(seen);
    void Go(int at, Place place) {
      if (seen.Add((at, place)))
        open.Push((at, place));
    }

    while (open.TryPop(out var state)) {
      var (at, place) = state;
      var (op, first, second) = program.Instructions[at];
      switch (op) {
        case 0 when place != Place.End:
          return false;
        case 0:
          break;
        case 1:
          Go(at + 1, place == Place.Anywhere ? Place.Inside : place);
          break;
        case 2:
          Go(at + 1, place == Place.Anywhere ? place : Place.End);
          break;
        case 3 when place == Place.End:
          break;
        case 3 when place == Place.Anywhere || program.Ranges.Skip(first).Take(second - first).Any(range => range.High > 0x7F):
          return false;
        case 3:
          Go(at + 1, place);
          break;
        default:
          Go(first, place);
          if (op == 5)
            Go(second, place);
          break;
      }
    }

    return true;
  }

  /// <summary>Where a match stands.</summary>
  private enum Place {

    /// <summary>It may have started behind characters nothing has read.</summary>
    Anywhere,

    /// <summary>Behind the start of the string and what the pattern has read since.</summary>
    Inside,

    /// <summary>At the end of the string.</summary>
    End

  }

  private static IEnumerable<IrBlock> Blocks(IrBlock block)
    => block.Statements.SelectMany(statement => statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Blocks).Prepend(block);

  private static IEnumerable<IrStmt> Statements(IrBlock body) => Blocks(body).SelectMany(block => block.Statements);

  /// <summary>Whether a block never runs to its end.</summary>
  private static bool Leaves(IrBlock block) => block.Statements.LastOrDefault() switch {
    IrReturn or IrYieldBreak or IrThrow or IrRethrow or IrBreak or IrContinue => true,
    IrBlock inner => Leaves(inner),
    IrIf { Else: { } otherwise } conditional => Leaves(conditional.Then) && Leaves(otherwise),
    _ => false
  };

  /// <summary>The strings known behind a block, or a branch of one.</summary>
  private HashSet<IrLocal> Block(IrBlock block, HashSet<IrLocal> known) {
    for (var index = 0; index < block.Statements.Count; ++index)
      known = this.Statement(block.Statements[index], known, new(block, index));

    return known;
  }

  private HashSet<IrLocal> Statement(IrStmt statement, HashSet<IrLocal> known, ProgramPoint point) {
    if (statement is IrBlock inner)
      return this.Block(inner, known);

    if (statement is not IrIf conditional) {
      // What a loop writes further down is written when its next pass begins.
      known = [.. known.Except(TreeDataflow<ValueRange>.Assigned(statement))];
      // The condition of a loop runs again behind its body, a filter behind that of the try.
      foreach (var expression in IrTree.Expressions(statement))
        this.Expression(expression, known, IrTree.Blocks(statement).Count > 0 ? null : point);

      foreach (var body in IrTree.Blocks(statement))
        this.Block(body, known);

      return known;
    }

    this.Expression(conditional.Condition, known, point);
    var (then, otherwise) = (this.Behind(conditional.Condition, true, known), this.Behind(conditional.Condition, false, known));
    then = this.Block(conditional.Then, then);
    if (conditional.Else is { } other)
      otherwise = this.Block(other, otherwise);

    return Leaves(conditional.Then) ? otherwise : conditional.Else is { } last && Leaves(last) ? then : [.. then.Intersect(otherwise)];
  }

  /// <summary>The strings known where a condition was evaluated and gave a value.</summary>
  private HashSet<IrLocal> Behind(IrExpr condition, bool value, HashSet<IrLocal> known) {
    var found = new HashSet<IrLocal>(known);
    void Find(IrExpr expression, bool holds) {
      switch (expression) {
        case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
          Find(negation.Operand, !holds);
          break;
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } chain when holds == (chain.Op == IrBinaryOp.LogicalAnd):
          Find(chain.Left, holds);
          Find(chain.Right, holds);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.RegexTest, Arguments: [IrLocalRef text, ..] } test when holds && !this._shared.Contains(text.Local) && RegexOperations.Of(test) is var (pattern, flags) && PassesOnlyAscii(pattern, flags):
          found.Add(text.Local);
          break;
      }
    }

    Find(condition, value);
    found.ExceptWith(TreeDataflow<ValueRange>.Writes(condition));
    return found;
  }

  private void Expression(IrExpr expression, HashSet<IrLocal> known, ProgramPoint? point) {
    switch (expression) {
      case IrLambda:
        // Its variables are its own or captured, and neither is ever known.
        return;
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } chain:
        this.Expression(chain.Left, known, point);
        this.Expression(chain.Right, this.Behind(chain.Left, chain.Op == IrBinaryOp.LogicalAnd, known), point);
        return;
      case IrConditional choice:
        this.Expression(choice.Condition, known, point);
        this.Expression(choice.WhenTrue, this.Behind(choice.Condition, true, known), point);
        this.Expression(choice.WhenFalse, this.Behind(choice.Condition, false, known), point);
        return;
    }

    foreach (var operand in IrTree.Operands(expression))
      this.Expression(operand, known, point);

    if (expression is not IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.StrCodeUnitAt or IrIntrinsicOp.StrSubstring, Arguments: [var subject, ..] operation }
      || !(subject is IrLocalRef text ? known.Contains(text.Local) : subject is IrIntrinsic { Op: IrIntrinsicOp.StrSubstring } && this.Knows(subject)))
      return;

    this._operations.Add(expression);
    if (operation is [_, IrConvert { Operand: IrLocalRef { Type.Kind: IrTypeKind.I64 } number } start, ..] && point is { } at && this.Range(number, at) is { IsEmpty: false } range && range.Min >= 0 && range.Max <= int.MaxValue)
      this._kept.Add(start);
  }

  /// <summary>The interval of a variable in front of a statement.</summary>
  private ValueRange Range(IrLocalRef number, ProgramPoint point) {
    var unknown = ValueRange.Of(number.Type);
    if (this._ranges is not { } ranges || !ranges.Layout.Defined(number.Local, point))
      return unknown;

    try {
      return ranges.At(number, point);
    } catch (FactBudgetException) {
      this._ranges = null;
      return unknown;
    }
  }

}
