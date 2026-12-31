using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Values that may leave the statement they stand in (#3567): <c>f(a(), if (x) y else return)</c>. The jump is a
/// statement of its own before the one it is written in, so whatever Kotlin evaluates before it goes there too.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The operands evaluated ahead of a jump, each with the local that holds its value while the expression around both is lowered.</summary>
  private readonly Dictionary<KExpression, IrLocal> _ahead = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a node holds a jump, as far as it was asked before.</summary>
  private readonly Dictionary<KNode, bool> _jumping = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a <c>return</c>, <c>break</c> or <c>continue</c> stands inside a node, outside the functions and classes it holds.</summary>
  private bool HoldsJump(KNode node) {
    if (this._jumping.TryGetValue(node, out var known))
      return known;

    var holds = node is KReturn or KBreak or KContinue
      || node is not (KLambda or KObjectExpression or KLocalFunction or KLocalClass) && KotlinAstWalker.Children(node).Any(this.HoldsJump);
    this._jumping.Add(node, holds);
    return holds;
  }

  /// <summary>
  /// Whether evaluating an operand may leave the statement it stands in: by a jump of its own, or by one in a lambda
  /// inlined into it (#4303), <c>xs.map { x -> if (x > 9) return 0 else x }</c>, whose loop is a statement before the
  /// one it is written in. A lambda alone is a value and leaves nothing.
  /// </summary>
  private bool JumpsOut(KExpression operand) => operand is not KLambda && (this.HoldsJump(operand) || Escapes(operand, false, []));

  /// <summary>Whether a jump below a node goes to no loop, no lambda and no call inside it.</summary>
  private static bool Escapes(KNode node, bool inLoop, IReadOnlyList<string> labels) => node switch {
    KBreak jump => jump.Label is null ? !inLoop : !labels.Contains(jump.Label),
    KContinue jump => jump.Label is null ? !inLoop : !labels.Contains(jump.Label),
    KReturn result => result.Label is null || !labels.Contains(result.Label) || result.Value is { } value && Escapes(value, inLoop, labels),
    KObjectExpression or KLocalFunction or KLocalClass => false,
    _ => Within(node, inLoop, labels)
  };

  /// <summary>Whether a jump escapes a child of a node, which is a target of jumps below it where it is a loop, a lambda or a call of a lambda.</summary>
  private static bool Within(KNode node, bool inLoop, IReadOnlyList<string> labels) {
    var label = node switch {
      KFor loop => loop.Label,
      KWhile loop => loop.Label,
      KDoWhile loop => loop.Label,
      KLambda lambda => lambda.Label,
      KCall { Callee: KName callee } => callee.Name,
      KCall { Callee: KMember callee } => callee.Name,
      _ => null
    };
    if (label is not null)
      labels = [.. labels, label];

    inLoop |= node is KFor or KWhile or KDoWhile;
    return KotlinAstWalker.Children(node).Any(child => Escapes(child, inLoop, labels));
  }

  /// <summary>The operands of an expression that are evaluated whenever it is, in Kotlin's order.</summary>
  private static IReadOnlyList<KExpression> Operands(KExpression expression) {
    return expression switch {
      KTemplate template => template.Parts,
      KMember member => [member.Receiver],
      KReference { Receiver: { } receiver } => [receiver],
      KCall { Callee: KMember { Safe: true } callee } => [callee.Receiver],
      KCall call => [
        .. call.Callee switch { KMember callee => [callee.Receiver], KName => [], var callee => (KExpression[])[callee] },
        .. call.Arguments.SelectMany(Written)
      ],
      KIndex index => [index.Receiver, index.Index, .. index.Rest],
      KPrefix { Operator: "++" or "--" } step => PlaceOperands(step.Operand),
      KPostfix { Operator: "++" or "--" } step => PlaceOperands(step.Operand),
      KPrefix prefix => [prefix.Operand],
      KPostfix postfix => [postfix.Operand],
      KBinary { Operator: "&&" or "||" or "?:" } binary => [binary.Left],
      // kotlinc calls contains of the right operand: a range's ends, then the value.
      KBinary { Operator: "in" or "!in" } binary => [.. RangeOperands(binary.Right), binary.Left],
      KBinary binary => [binary.Left, binary.Right],
      KIs test => [test.Value],
      KAs cast => [cast.Value],
      KIf conditional => [conditional.Condition],
      KWhen { Subject: { } subject } => [subject is KWhenVariable variable ? variable.Value : subject],
      KThrowExpression raise => [raise.Value],
      KVarargs varargs => [.. varargs.Parts.SelectMany(Written)],
      _ => []
    };

    static IEnumerable<KExpression> Written(KExpression argument) => argument switch {
      KNamedArgument named => [named.Value],
      KSpread spread => [spread.Value],
      KVarargs varargs => varargs.Parts.SelectMany(Written),
      _ => [argument]
    };
  }

  /// <summary>The operands of a range written where it is used, or else the one value.</summary>
  private static IEnumerable<KExpression> RangeOperands(KExpression range) => range is KBinary { Operator: ".." or "..<" or "until" or "downTo" or "step" } binary
    ? [.. RangeOperands(binary.Left), .. RangeOperands(binary.Right)]
    : [range];

  /// <summary>The operands of a place that is written: its receiver and its indices, not the value it holds.</summary>
  private static IReadOnlyList<KExpression> PlaceOperands(KExpression target) => target switch {
    KMember member => [member.Receiver],
    KIndex index => [index.Receiver, index.Index, .. index.Rest],
    _ => []
  };

  /// <summary>Whether a jump stands where an expression evaluates only one of its parts: the right of <c>&amp;&amp;</c>, a branch, a <c>try</c>, the arguments of a safe call.</summary>
  private bool JumpsInside(KExpression expression) => expression switch {
    KBinary { Operator: "&&" or "||" or "?:" } binary => this.HoldsJump(binary.Right),
    KIf conditional => this.HoldsJump(conditional.Then) || conditional.Else is { } otherwise && this.HoldsJump(otherwise),
    KWhen choice => choice.Entries.Any(this.HoldsJump),
    KTry or KJumpExpression => this.HoldsJump(expression),
    KCall { Callee: KMember { Safe: true } } call => call.Arguments.Any(this.HoldsJump),
    _ => false
  };

  /// <summary>
  /// Lowers what evaluates some operands in this order. Where one of them may jump, those before it - down to the jump
  /// itself - are evaluated into locals first, which stand for them until the lowering ends.
  /// </summary>
  private T Ordered<T>(IReadOnlyList<KExpression> operands, Func<T> lower) {
    if (!operands.Any(this.JumpsOut))
      return lower();

    var before = new List<KExpression>();
    while (operands.Any(this.JumpsOut)) {
      var last = operands.Count - 1;
      while (!this.JumpsOut(operands[last]))
        --last;

      before.AddRange(operands.Take(last));
      operands = this.JumpsInside(operands[last]) ? [] : Operands(operands[last]);
    }

    return this.After(before, lower);
  }

  /// <summary>Lowers what reads some operands after each was evaluated into a local, in this order.</summary>
  private T After<T>(IEnumerable<KExpression> operands, Func<T> lower) {
    var kept = new List<KExpression>();
    try {
      foreach (var operand in operands)
        if (this.Ahead(operand))
          kept.Add(operand);

      return lower();
    } finally {
      foreach (var operand in kept)
        this._ahead.Remove(operand);
    }
  }

  /// <summary>Evaluates an operand into a local ahead of a jump; <see langword="false"/> where it is no value, or one nothing changes.</summary>
  private bool Ahead(KExpression operand) {
    if (this._ahead.ContainsKey(operand) || this.IsSettled(operand))
      return false;

    var value = this.Expression(operand, null);
    if (value is IrConst or IrStrConst or IrConstRef)
      return false;

    if (value.Type == IrType.Void)
      throw Refuse(KotlinFrontend.Control, operand, "a value of Unit evaluated before a branch that jumps is outside the imported subset");

    this._ahead.Add(operand, this.Frozen(value, "operand"));
    return true;
  }

  /// <summary>A new local that holds a value from here on, whatever changes the variable it was read from.</summary>
  private IrLocal Frozen(IrExpr value, string name) {
    var local = this.NewLocal(name, value.Type);
    if (this.IsChar(value))
      this._charLocals.Add(local);

    this._pending.Add(new IrDeclare(local, value));
    return local;
  }

  /// <summary>Whether an operand is the same whenever it is evaluated: a literal, a lambda, a <c>val</c>, the name of a class or a package.</summary>
  private bool IsSettled(KExpression operand) => operand switch {
    KInteger or KFloat or KBoolean or KChar or KString or KNull or KLambda or KSuper or KReference { Receiver: null } => true,
    KPrefix { Operator: "-" or "+", Operand: KInteger or KFloat } => true,
    KName { Name: "this" } => true,
    // An empty collection has the type of where it goes, which a local before the statement would not know.
    KCall { Callee: KName { Name: "emptyList" or "emptySet" or "emptyMap" or "listOf" or "setOf" or "mapOf" or "mutableListOf" or "mutableSetOf" or "mutableMapOf" } made, Arguments: [], Trailing: null }
      => this.Scope.FindFunction(made.Name) is null && !this._functions.ContainsKey(made.Name),
    KName name when this.Scope.Find(name.Name) is { } variable => !variable.Mutable,
    KName or KMember when IsPath(operand) => !this.IsValue(operand),
    _ => false
  };

  /// <summary>Whether an expression is a name, or names with dots between them.</summary>
  private static bool IsPath(KExpression expression) => expression is KName || expression is KMember { Safe: false } member && IsPath(member.Receiver);

  /// <summary>Whether a path is a value; that of a class, an object or a package is none.</summary>
  private bool IsValue(KExpression path) {
    try {
      return this.Probe(() => this.Expression(path, null)) is not null;
    } catch (KotlinRefusal) {
      return false;
    }
  }

  /// <summary>
  /// An <c>if</c> or a <c>when</c> with a jump in a branch where a value goes, an argument or an operand: lowered as the
  /// assignment of a local before the statement, the jump leaving from there; the local is the value.
  /// <see langword="null"/> where no branch jumps, a branch holds other statements before its value, or the type of the
  /// value is not known.
  /// </summary>
  private IrExpr? JumpingValue(KExpression value, IReadOnlyList<KNode> branches, IrType? expected) {
    if (!branches.Any(this.HoldsJump) || !branches.Where(IsStatements).All(IsJump) || branches.All(IsJump) || (expected ?? this.BranchType(value)) is not { } type || type == IrType.Void)
      return null;

    var target = this.NewLocal("branched", type);
    if (branches.Any(branch => this.IsCharBranch(value, branch)))
      this._charLocals.Add(target);

    var before = this._pending.ToList();
    this._pending.Clear();
    var into = new List<IrStmt> { new IrDeclare(target, null) };
    this.Assigned(value, target, into);
    this._pending.InsertRange(0, [.. before, .. into]);
    return new IrLocalRef(target);
  }

  /// <summary>Whether the value of a branch of an <c>if</c> or a <c>when</c> is a character.</summary>
  private bool IsCharBranch(KExpression value, KNode branch) => Last(branch) is { } last && !this.HoldsJump(last) && !Throws(last) && last is not KNull
    && this.Probe(() => this.Scoped(() => {
      // The branches of a when that declares its subject read it.
      if (value is KWhen { Subject: KWhenVariable subject })
        this.Subject(subject);

      return this.IsChar(this.Expression(last, null));
    }));

  /// <summary>Whether a branch only jumps: <c>return</c>, <c>break</c> or <c>continue</c>, alone or alone in a block.</summary>
  private static bool IsJump(KNode branch) => branch is KReturn or KBreak or KContinue or KBlock { Statements: [KReturn or KBreak or KContinue] };

}
