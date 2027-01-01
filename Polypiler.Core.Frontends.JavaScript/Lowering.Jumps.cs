using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The jumps of JavaScript the IR has no statement for (#229): <c>break label</c> and
/// <c>continue label</c> of an outer statement, <c>break label</c> out of a labelled block, and a
/// <c>switch</c> whose sections fall through.
/// </summary>
/// <remarks>
/// The IR's <c>break</c> leaves the innermost loop or <c>switch</c> and its <c>continue</c> goes on
/// with the innermost loop. A jump JavaScript sends further sets the function's pending jump
/// (<c>$jump</c>, a code per jump) and leaves the innermost construct; behind every construct it
/// leaves, a test either completes the jump - clears it and breaks or continues the statement it names -
/// or leaves the next one. A labelled block and a <c>switch</c> that falls through are a loop of one
/// pass, which <c>break</c> leaves; so a <c>continue</c> from inside one goes through the pending jump too.
/// </remarks>
internal sealed partial class Lowering {

  /// <summary>What an IR construct of a JavaScript statement a jump may name is.</summary>
  private enum JumpKind {

    /// <summary>A loop: an IR loop, which <c>break</c> and <c>continue</c> name.</summary>
    Loop,

    /// <summary>A <c>switch</c> without fall-through: an IR <c>switch</c>, which <c>break</c> leaves and <c>continue</c> passes.</summary>
    Switch,

    /// <summary>A <c>switch</c> that falls through: a loop of one pass, which <c>break</c> leaves.</summary>
    FallingSwitch,

    /// <summary>A labelled block that <c>break label</c> leaves: a loop of one pass.</summary>
    Block

  }

  /// <summary>A statement a jump may name, while its body is lowered: the jumps that end at it and the jumps that pass it.</summary>
  private sealed class JumpTarget(JumpKind kind, IReadOnlyList<string> labels) {

    public JumpKind Kind { get; } = kind;

    public IReadOnlyList<string> Labels { get; } = labels;

    /// <summary>The pending jumps that end at this statement, each a <c>continue</c> or a <c>break</c>.</summary>
    public List<(int Code, bool Continue)> Inbound { get; } = [];

    /// <summary>The pending jumps that leave this statement for one further out.</summary>
    public List<int> Passing { get; } = [];

    /// <summary>The variables assigned at each <c>break</c> that ends at this statement (#2915).</summary>
    public List<HashSet<Variable>> Breaks { get; } = [];

    /// <summary>Whether the IR's <c>continue</c> stops at the IR construct of this statement.</summary>
    public bool IsIrLoop => this.Kind is not JumpKind.Switch;

  }

  private readonly List<JumpTarget> _targets = [];
  private IReadOnlyList<string> _labels = [];
  private IrLocal? _jump;
  private int _jumpCodes;

  /// <summary>Forgets the jumps of the function lowered before.</summary>
  private void ResetJumps() {
    this._targets.Clear();
    this._labels = [];
    this._jump = null;
    this._jumpCodes = 0;
  }

  /// <summary>The declaration of the pending jump, when a jump of the function needs it.</summary>
  private IEnumerable<IrStmt> JumpDeclaration()
    => this._jump is { } jump ? [new IrDeclare(jump, new IrConst(IrType.I32, 0))] : [];

  /// <summary>The labels of the statement about to be lowered, which it takes.</summary>
  private IReadOnlyList<string> TakeLabels() {
    var labels = this._labels;
    this._labels = [];
    return labels;
  }

  /// <summary>
  /// A labelled statement. A loop or a <c>switch</c> takes the labels. Any other statement is lowered
  /// as it is, inside a loop of one pass when a <c>break</c> names one of its labels.
  /// </summary>
  private void Labelled(LabeledStatement labelled, List<IrStmt> into) {
    var labels = new List<string>();
    Statement inner = labelled;
    while (inner is LabeledStatement next) {
      labels.Add(next.Label.Name);
      inner = next.Body;
    }

    if (inner is WhileStatement or DoWhileStatement or ForStatement or ForOfStatement or SwitchStatement) {
      this._labels = labels;
      try {
        this.Statement(inner, into);
      } finally {
        this._labels = [];
      }

      return;
    }

    if (!Contains(inner, node => node is BreakStatement { Label: { } label } && labels.Contains(label.Name))) {
      this.Statement(inner, into);
      return;
    }

    var before = this._assigned;
    var body = new List<IrStmt>();
    this._labels = labels;
    this.Targeted(JumpKind.Block, () => {
      this.Statement(inner, body);
      return new IrDoWhile(new IrBlock(body), new IrConst(IrType.Bool, 0));
    }, into);

    // A break of the label may have left the block before anything in it was assigned.
    this._assigned = before;
  }

  /// <summary>
  /// What is assigned behind a loop that only a <c>break</c> leaves - <c>for (;;)</c>, <c>while (true)</c> - (#2915): what every
  /// <c>break</c> that ends at it has assigned; what was before it where none does, as nothing runs behind it then.
  /// </summary>
  private HashSet<Variable> AssignedAtBreaks(HashSet<Variable> before) {
    var breaks = this._targets[^1].Breaks;
    return breaks.Count == 0 ? before : breaks.Skip(1).Aggregate(new HashSet<Variable>(breaks[0]), (all, assigned) => { all.IntersectWith(assigned); return all; });
  }

  /// <summary>Lowers a statement a jump may name, with the labels it took, then the test of the jumps that pass it.</summary>
  private void Targeted(JumpKind kind, Func<IrStmt> lower, List<IrStmt> into) {
    var target = new JumpTarget(kind, this.TakeLabels());
    this._targets.Add(target);
    IrStmt statement;
    try {
      statement = lower();
    } finally {
      this._targets.RemoveAt(this._targets.Count - 1);
    }

    into.Add(statement);
    if (target.Passing.Count == 0)
      return;

    // Behind the statement left: the jumps that end at the statement around it, then the others, which leave that one too.
    var outer = this._targets[^1];
    var jump = new IrLocalRef(this._jump!);
    foreach (var (code, isContinue) in outer.Inbound.Where(inbound => target.Passing.Contains(inbound.Code)))
      into.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, jump, I32(code)),
        new IrBlock([new IrAssign(this._jump!, I32(0)), isContinue ? new IrContinue() : new IrBreak()]), null));

    if (target.Passing.Any(code => !outer.Inbound.Exists(inbound => inbound.Code == code)))
      into.Add(new IrIf(new IrBinary(IrBinaryOp.NotEqual, jump, I32(0)), new IrBlock([new IrBreak()]), null));
  }

  /// <summary>
  /// A <c>break</c> or a <c>continue</c>: the IR's own where it reaches the statement JavaScript names,
  /// else the pending jump and a <c>break</c> out of the innermost construct.
  /// </summary>
  private void Jump(string? label, bool isContinue, List<IrStmt> into) {
    var index = this._targets.FindLastIndex(target => label is not null ? target.Labels.Contains(label)
      : isContinue ? target.Kind == JumpKind.Loop : target.Kind is not JumpKind.Block);
    // JavaScript's parser has made sure there is one: a break or continue outside its statement, or of an unknown label, is a syntax error.
    // A break the IR's own break is carries what it has assigned; one through the pending jump nothing, as the target's own
    // definite assignment does not follow the jump either.
    if (!isContinue)
      this._targets[index].Breaks.Add(index == this._targets.Count - 1 ? this._assigned : []);

    var inner = this._targets.Skip(index + 1);
    if (isContinue ? !inner.Any(target => target.IsIrLoop) : index == this._targets.Count - 1) {
      into.Add(isContinue ? new IrContinue() : new IrBreak());
      return;
    }

    var code = ++this._jumpCodes;
    if (this._jump is null) {
      this._jump = new IrLocal("$jump", IrType.I32);
      this._locals.Add(this._jump);
    }

    this._targets[index].Inbound.Add((code, isContinue));
    foreach (var target in inner)
      target.Passing.Add(code);

    into.Add(new IrAssign(this._jump, I32(code)));
    into.Add(new IrBreak());
  }

  /// <summary>Whether a <c>switch</c> has a section that falls through into the statements of the next.</summary>
  private static bool FallsThrough(SwitchStatement choice)
    => choice.Cases.Take(choice.Cases.Count - 1).Any(section => section.Consequent.Count > 0 && !Leaves(section.Consequent[^1]));

  /// <summary>
  /// The sections of a <c>switch</c> that falls through, behind the IR <c>switch</c> that chose the first
  /// of them: a loop of one pass in which every section from the chosen one on runs, until a
  /// <c>break</c> leaves it; no section runs when none is chosen.
  /// </summary>
  private IrDoWhile Passes(IrLocal entry, IReadOnlyList<List<Statement>> bodies, HashSet<Variable> before) {
    var passes = new List<IrStmt>();
    for (var index = 0; index < bodies.Count; ++index) {
      this._assigned = before;
      passes.Add(new IrIf(new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(entry), I32(index)), this.Block(bodies[index]), null));
    }

    return new IrDoWhile(new IrBlock(passes), new IrConst(IrType.Bool, 0));
  }

}
