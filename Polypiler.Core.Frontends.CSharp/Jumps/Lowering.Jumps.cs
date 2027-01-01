using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>goto</c> to a label behind it (#3234), in the structured statements of the IR, whose <c>break</c> and
/// <c>continue</c> name the innermost loop or <c>switch</c>. A label right behind a loop is reached by leaving the
/// loop, one at the end of the body of a loop by going on with it, any other by leaving a loop of one pass around the
/// statements in front of it. A jump that leaves more than the innermost construct sets a flag, which is tested
/// behind every construct left on the way.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>A loop or <c>switch</c> of the IR while its body is lowered; one without a source is the loop of one pass around statements a jump skips.</summary>
  private sealed class Construct(StatementSyntax? source, bool isLoop, IReadOnlyCollection<ILabelSymbol> behind) {

    public StatementSyntax? Source { get; } = source;

    /// <summary>Whether a <c>continue</c> of the IR stops at it.</summary>
    public bool IsLoop { get; } = isLoop;

    /// <summary>The labels right behind it.</summary>
    public IReadOnlyCollection<ILabelSymbol> Behind { get; } = behind;

    /// <summary>The jumps that leave it for a construct further out.</summary>
    public List<PendingJump> Passing { get; } = [];

  }

  /// <summary>A jump out of several constructs, the outermost of them <paramref name="Last"/>: behind that one it is a <c>continue</c> or a <c>break</c>.</summary>
  private sealed record PendingJump(IrLocal Flag, Construct Last, Construct Target, bool IsContinue);

  /// <summary>Statements of a list that a jump to a label behind them skips.</summary>
  private sealed record Skipped(int From, int To, IReadOnlyCollection<ILabelSymbol> Labels);

  /// <summary>The constructs around the statement being lowered, the innermost last.</summary>
  private readonly List<Construct> _constructs = [];

  private void Statement(StatementSyntax statement, List<IrStmt> into) => this.Statement(statement, into, []);

  /// <summary>Lowers a statement that has labels right behind it, which a jump out of a loop or <c>switch</c> reaches by leaving it.</summary>
  private void Statement(StatementSyntax statement, List<IrStmt> into, IReadOnlyCollection<ILabelSymbol> behind) {
    if (IsLoop(statement) || statement is SwitchStatementSyntax)
      this.Leavable(new(statement, IsLoop(statement), behind), into, () => this.Own(statement, into));
    else
      this.Own(statement, into);
  }

  /// <summary>Lowers a construct jumps may leave, and tests behind it the flags of those that go further.</summary>
  private void Leavable(Construct construct, List<IrStmt> into, Action lower) {
    var start = into.Count;
    this._constructs.Add(construct);
    try {
      lower();
    } finally {
      this._constructs.RemoveAt(this._constructs.Count - 1);
    }

    foreach (var jump in construct.Passing)
      into.Add(new IrIf(new IrLocalRef(jump.Flag), new IrBlock([jump.IsContinue && jump.Last == construct ? new IrContinue() : new IrBreak()]), null));

    into.InsertRange(start, construct.Passing.Where(jump => jump.Last == construct).Select(jump => new IrDeclare(jump.Flag, new IrConst(IrType.Bool, 0))));
  }

  /// <summary>A <c>break</c>, which leaves the innermost loop or <c>switch</c> of the source.</summary>
  private void Break(List<IrStmt> into) => this.Jump(this._constructs.FindLastIndex(construct => construct.Source is not null), false, into);

  /// <summary>A <c>continue</c>, behind the step the loop keeps in its body.</summary>
  private void Continue(ContinueStatementSyntax source, List<IrStmt> into)
    => this.GoOn(source, this._constructs.FindLastIndex(construct => construct is { Source: not null, IsLoop: true }), into);

  private void GoOn(StatementSyntax source, int loop, List<IrStmt> into) {
    this.StepBeforeContinue(source, this._constructs[loop].Source!, into);
    this.Jump(loop, true, into);
  }

  /// <summary>A <c>goto</c>. One to a section of a <c>switch</c> is the end of its section, behind which <see cref="Chained"/> puts the other.</summary>
  private void Goto(GotoStatementSyntax jump, List<IrStmt> into) {
    if (!jump.IsKind(SyntaxKind.GotoStatement))
      return;

    var label = this.LabelOf(jump)!;
    var left = this._constructs.FindLastIndex(construct => construct.Behind.Contains(label, SymbolEqualityComparer.Default));
    if (left >= 0) {
      this.Jump(left, false, into);
      return;
    }

    // A label left over stands in front of the jump, or in another section of a switch.
    var ended = this._constructs.FindLastIndex(construct => construct.Source is { } source && IsLoop(source) && this.LabelsOf(EndOf(source)).Contains(label, SymbolEqualityComparer.Default));
    if (ended < 0)
      throw new UnsupportedException(jump, "a goto backwards or into another section");

    this.GoOn(jump, ended, into);
  }

  /// <summary>Leaves a construct, or goes on with it: at once where the IR can, else with a flag and out of the innermost construct.</summary>
  private void Jump(int target, bool isContinue, List<IrStmt> into) {
    var passed = this._constructs.Skip(target + 1).SkipWhile(construct => isContinue && !construct.IsLoop).ToList();
    if (passed.Count == 0) {
      into.Add(isContinue ? new IrContinue() : new IrBreak());
      return;
    }

    var jump = passed[0].Passing.Find(other => other.Last == passed[0] && other.Target == this._constructs[target] && other.IsContinue == isContinue)
      ?? new(this.Local($"$t{this._localBase + this._locals.Count}", IrType.Bool), passed[0], this._constructs[target], isContinue);
    foreach (var construct in passed.Where(construct => !construct.Passing.Contains(jump)))
      construct.Passing.Add(jump);

    into.Add(new IrAssign(jump.Flag, new IrConst(IrType.Bool, 1)));
    into.Add(new IrBreak());
  }

  /// <summary>
  /// The first <paramref name="count"/> statements of a list. A variable goes to <paramref name="scope"/>, where
  /// there is one; without one it is declared in front of the list where a jump over its declaration
  /// leads to statements that name it.
  /// </summary>
  private void Listed(IReadOnlyList<StatementSyntax> statements, int count, List<IrStmt> into, List<IrStmt>? scope) {
    var skipped = this.SkippedIn(statements, count);
    var early = new List<IrStmt>();
    var hoisted = scope is null ? this.ReadBehind(statements, skipped) : [];
    var start = into.Count;
    this.Listed(statements, 0, count, skipped, statement => scope ?? (hoisted.Contains(statement) ? early : null), into);
    into.InsertRange(start, early);
  }

  private void Listed(IReadOnlyList<StatementSyntax> statements, int from, int to, List<Skipped> skipped, Func<StatementSyntax, List<IrStmt>?> scopeOf, List<IrStmt> into) {
    for (var index = from; index < to; ++index) {
      var statement = Unlabelled(statements[index]);
      if (skipped.Where(range => range.From == index).MaxBy(range => range.To) is not { } outermost) {
        if (statement is LocalDeclarationStatementSyntax declaration)
          this.LocalDeclaration(declaration, into, scopeOf(declaration));
        else
          this.Statement(statement, into);

        continue;
      }

      if (outermost.To == index + 1 && (IsLoop(statement) || statement is SwitchStatementSyntax)) {
        this.Statement(statement, into, outermost.Labels);
        continue;
      }

      var body = new List<IrStmt>();
      this.Leavable(new(null, true, outermost.Labels), into, () => {
        this.Listed(statements, index, outermost.To, [.. skipped.Where(range => range != outermost)], scopeOf, body);
        into.Add(new IrDoWhile(new IrBlock(body), new IrConst(IrType.Bool, 0)));
      });
      index = outermost.To - 1;
    }
  }

  /// <summary>
  /// What the jumps to the labels of a list skip: from the first statement that holds one to the label. Of two that
  /// overlap the later one begins with the earlier, so that each lies within the other or beside it.
  /// </summary>
  private List<Skipped> SkippedIn(IReadOnlyList<StatementSyntax> statements, int count) {
    var skipped = new List<Skipped>();
    for (var index = 1; index < count; ++index) {
      if (statements[index] is not LabeledStatementSyntax labelled || statements[index].Parent?.Parent is StatementSyntax loop && IsLoop(loop) && EndOf(loop) == labelled)
        continue;

      var labels = this.LabelsOf(labelled);
      var from = 0;
      while (from < index && !statements[from].DescendantNodesAndSelf().OfType<GotoStatementSyntax>().Any(jump => this.LabelOf(jump) is { } label && labels.Contains(label, SymbolEqualityComparer.Default)))
        ++from;

      if (from == index)
        continue;

      // From the innermost of the earlier ones outwards, each may begin inside the next.
      foreach (var earlier in Enumerable.Reverse(skipped).Where(earlier => earlier.From < from && from < earlier.To))
        from = earlier.From;

      skipped.Add(new(from, index, labels));
    }

    return skipped;
  }

  /// <summary>The declarations of a list that a jump skips and that statements behind its label name.</summary>
  private HashSet<StatementSyntax> ReadBehind(IReadOnlyList<StatementSyntax> statements, List<Skipped> skipped) {
    var found = new HashSet<StatementSyntax>();
    foreach (var range in skipped) {
      var declared = statements.Take(range.To).Skip(range.From).Select(Unlabelled).ToList();
      foreach (var name in statements.Skip(range.To).SelectMany(statement => statement.DescendantNodes()).OfType<IdentifierNameSyntax>()) {
        if (model.GetSymbolInfo(name).Symbol is not ILocalSymbol { DeclaringSyntaxReferences: [var reference] } local || reference.GetSyntax() is not { } declaration
            || declared.Find(statement => statement.Span.Contains(declaration.Span)) is not { } holder)
          continue;

        if (holder is not LocalDeclarationStatementSyntax || declaration is not VariableDeclaratorSyntax || local.IsRef)
          throw new UnsupportedException(name, $"a variable behind a label that a skipped expression declares, {local.Name}");

        found.Add(holder);
      }
    }

    return found;
  }

  private ILabelSymbol? LabelOf(GotoStatementSyntax jump) => jump.IsKind(SyntaxKind.GotoStatement) ? model.Inner.GetSymbolInfo(jump.Expression!).Symbol as ILabelSymbol : null;

  /// <summary>The labels in front of a statement; none for a statement without one.</summary>
  private List<ILabelSymbol> LabelsOf(StatementSyntax? statement) {
    var labels = new List<ILabelSymbol>();
    for (; statement is LabeledStatementSyntax labelled; statement = labelled.Statement)
      labels.Add(model.Inner.GetDeclaredSymbol(labelled)!);

    return labels;
  }

  private static StatementSyntax Unlabelled(StatementSyntax statement) {
    while (statement is LabeledStatementSyntax labelled)
      statement = labelled.Statement;

    return statement;
  }

  /// <summary>The node whose statements see the variables of a declaration: the sections of a <c>switch</c> share theirs, and a label in front of the declaration is no scope.</summary>
  private static SyntaxNode ScopeOf(SyntaxNode declaration) {
    var holder = declaration.Parent!;
    while (holder is LabeledStatementSyntax)
      holder = holder.Parent!;

    return holder is SwitchSectionSyntax { Parent: { } sections } ? sections : holder;
  }

  /// <summary>
  /// The value of a variable declared without one where a jump may stand between its declaration and its use, or <see langword="null"/>
  /// where none does: a flag hides from the compiler of the target that the variable is assigned on every way to its use.
  /// </summary>
  private IrExpr? BesideJumps(VariableDeclarationSyntax declaration, IrType type) {
    if (!ScopeOf(declaration.Parent!).DescendantNodes().Any(node => node.IsKind(SyntaxKind.GotoStatement)))
      return null;

    if (type.IsString)
      return StringConstant("", declaration);
    if (type.IsArray)
      return new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, []);
    if (type.IsNumeric || type == IrType.Bool || type.IsStruct || type.IsObject)
      return this.Defaulted(type, declaration);

    throw new UnsupportedException(declaration, $"a variable of the type {type} without a value beside a goto");
  }

  /// <summary>The label at the end of the body of a loop, <c>next: ;</c>, or <see langword="null"/>.</summary>
  private static LabeledStatementSyntax? EndOf(StatementSyntax loop) {
    var body = loop switch {
      WhileStatementSyntax repeated => repeated.Statement,
      DoStatementSyntax repeated => repeated.Statement,
      ForStatementSyntax counted => counted.Statement,
      _ => ((CommonForEachStatementSyntax)loop).Statement
    };
    return EndOfBody(body);
  }

  private static LabeledStatementSyntax? EndOfBody(StatementSyntax body)
    => body is BlockSyntax { Statements: [.., LabeledStatementSyntax last] } && Unlabelled(last) is EmptyStatementSyntax ? last : null;

  /// <summary>Whether a <c>goto</c> in the body of a loop goes on with the loop by a label at its end.</summary>
  private static bool JumpsToTheEnd(StatementSyntax body)
    => EndOfBody(body) is not null && body.DescendantNodes().Any(node => node is GotoStatementSyntax { RawKind: (int)SyntaxKind.GotoStatement });

}
