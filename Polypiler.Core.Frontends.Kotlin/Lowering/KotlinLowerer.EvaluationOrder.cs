using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The order of two operands where the translation would evaluate them the other way round or read a variable late: whether the
/// program could tell, and what has to be held for it. Operands that cannot tell keep the plain form.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>Whether evaluating the second operand before the first could give another result than Kotlin's order, the first before the second.</summary>
  private bool OrderMatters(KExpression first, KExpression second)
    => this.MayAct(first) && !this.IsSteady(second, first) || this.MayAct(second) && !this.IsSteady(first, second);

  /// <summary>Whether evaluating an expression may have an effect: it calls a function, steps or assigns a variable, or its operators or properties are functions of the program.</summary>
  private bool MayAct(KExpression expression) {
    if (this._ahead.ContainsKey(expression) || this.IsSettled(expression))
      return false;

    if (this.LiteralParts(expression) is { } parts)
      return parts.Any(this.MayAct);

    if (WithDescendants(expression).Any(node => node is KCall or KIf or KWhen or KTry or KJumpExpression or KThrowExpression or KLambda or KObjectExpression
        or KPrefix { Operator: "++" or "--" } or KPostfix { Operator: "++" or "--" or "!!" }))
      return true;

    var weighing = this._weighing;
    this._weighing = true;
    try {
      return this.Probe(() => {
        this._pending.Clear();
        var value = this.Expression(expression, null);
        return this._pending.Count > 0 || IrTree.Nodes(value).Any(node => node is IrCall or IrMethodCall or IrBlockValue or IrInvoke or IrNew);
      });
    } catch (KotlinRefusal) {
      return true;
    } finally {
      this._weighing = weighing;
    }
  }

  /// <summary>Whether an expression is lowered only to see if it may act, where the place of what it needs makes no difference.</summary>
  private bool _weighing;

  /// <summary>Whether an operand has the same value before and after another one is evaluated.</summary>
  private bool IsSteady(KExpression operand, KExpression other) => this._ahead.ContainsKey(operand) || this.IsSettled(operand) || operand switch {
    KName name when this.Scope.Find(name.Name) is not null => !this.Changes(other, name.Name),
    KName or KMember when IsPath(operand) => this.IsReadOnly(operand),
    KPrefix { Operator: "-" } prefix => this.IsSteady(prefix.Operand, other),
    KBinary { Operator: ".." or "..<" or "until" or "downTo" or "+" or "-" or "*" } binary => this.IsSteady(binary.Left, other) && this.IsSteady(binary.Right, other),
    // What a literal of a collection holds is read into it, and nothing else holds the collection.
    KCall when this.LiteralParts(operand) is { } parts => parts.All(part => this.IsSteady(part, other)),
    _ => false
  };

  /// <summary>The elements of a literal of a read-only list or set, whose making no one sees; <see langword="null"/> for any other expression.</summary>
  private IReadOnlyList<KExpression>? LiteralParts(KExpression expression)
    => expression is KCall { Callee: KName { Name: "listOf" or "setOf" } made, Trailing: null } literal && !this.DeclaresFunction(made.Name) ? literal.Arguments : null;

  /// <summary>Whether a path, which is a value, reads a constant, or a <c>val</c> of the file whose value nothing has to make first.</summary>
  private bool IsReadOnly(KExpression path)
    => this.Probe(() => this.Expression(path, null)) is IrConst or IrStrConst or IrConstRef or IrGlobalRef { Global.Mutability: not IrGlobalMutability.Mutable };

  /// <summary>Whether evaluating an expression may assign a variable of the function: itself, in a lambda, or through a local function or a function value that does.</summary>
  private bool Changes(KExpression expression, string variable) => WithDescendants(expression).Any(node => node switch {
    KPrefix { Operator: "++" or "--", Operand: KName stepped } => stepped.Name == variable,
    KPostfix { Operator: "++" or "--", Operand: KName stepped } => stepped.Name == variable,
    KAssignment { Target: KName assigned } => assigned.Name == variable,
    KCall { Callee: KName called } when this.Scope.FindFunction(called.Name) is { } local => local.ByReference.Contains(variable),
    KName named => this.Scope.Find(named.Name) is { Local.Type.Kind: IrTypeKind.Function },
    _ => false
  });

  private static IEnumerable<KNode> WithDescendants(KNode node) => KotlinAstWalker.Descendants(node).Select(pair => pair.Node).Prepend(node);

  /// <summary>
  /// The operands of a call of a member to evaluate into locals before it (#4590): each variable a later operand, or the lambda of
  /// the call, assigns, since the library's members read their operands where they use them. Where an operand before such a
  /// variable assigns it as well, all up to it.
  /// </summary>
  private List<KExpression> ReadBefore(KCall call)
    => call.Callee is KMember { Safe: false } ? this.ReadBefore(Operands(call), call.Trailing) : [];

  private List<KExpression> ReadBefore(IReadOnlyList<KExpression> operands, KExpression? last) {
    var later = last is null ? operands : [.. operands, last];
    bool Assigned(int index, int from, int to) => operands[index] is KName name && Enumerable.Range(from, to - from).Any(at => this.Changes(later[at], name.Name));
    var read = Enumerable.Range(0, operands.Count)
      .Where(index => operands[index] is KName name && this.Scope.Find(name.Name) is { Mutable: true } && Assigned(index, index + 1, later.Count)).ToList();
    return read.Any(index => Assigned(index, 0, index)) ? [.. operands.Take(read[^1] + 1)] : [.. read.Select(index => operands[index])];
  }

  /// <summary>
  /// Whether an operand before an <c>in</c> in its statement and a part of the test, the one thing that may be held in front of
  /// the statement, could tell which of them runs first (#4544).
  /// </summary>
  private bool FollowsInOrder(KBinary test) => !this._weighing && this._earlierOperands.TryGetValue(test, out var earlier)
    && earlier.Any(operand => !operand.Decides && !this.IsSettled(operand) && Operands(test).Any(part => this.OrderMatters(operand.Value, part)));

  /// <summary>
  /// <c>xs[i]++</c>, <c>--xs[i]</c> of a list (#4829): the list and the index evaluated once, the element read, its step stored,
  /// wrapping as Kotlin's <c>inc</c> does. The statements go to <paramref name="into"/>.
  /// </summary>
  /// <param name="index">The element.</param>
  /// <param name="increment">Whether it is <c>++</c>.</param>
  /// <param name="postfix">Whether the value is the one before the step.</param>
  /// <param name="used">Whether the value is read.</param>
  /// <param name="into">The statements.</param>
  /// <returns>The value of the step, or the element it stored where nothing reads it.</returns>
  private IrExpr ElementStep(KIndex index, bool increment, bool postfix, bool used, List<IrStmt> into)
    => this.After(this.ReadBefore([index.Receiver, index.Index], null), () => this.ElementStepped(index, increment, postfix, used, into));

  private IrExpr ElementStepped(KIndex index, bool increment, bool postfix, bool used, List<IrStmt> into) {
    var list = this.Value(this.Expression(index.Receiver, null));
    var element = list.Type.Element!;
    if (!element.IsNumeric || element == IrType.U16 || index.Rest.Count > 0)
      throw Refuse(KotlinFrontend.Scalar, index, $"the step of an element of {this.An(list)} is outside the imported subset");

    list = this.Once(list, "collection");
    var place = this.Once(this.Coerce(this.Expression(index.Index, IrType.I32), IrType.I32, index.Index), "index");
    var old = this.ListElement(list, place);
    if (used && postfix)
      old = this.Copy(old, "old");

    var wide = element.IsInteger && element.Bits < 32 ? IrType.I32 : element;
    IrExpr one = element.IsFloat ? new IrConst(element, element == IrType.F32 ? IrOperators.Bits(element, 1f) : IrOperators.Bits(element, 1d)) : new IrConst(wide, 1);
    IrExpr next = new IrBinary(increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, Widen(old, wide), one);
    if (wide != element)
      next = new IrConvert(element, next);

    if (used && !postfix)
      next = this.Copy(next, "next");

    this.Flush(into);
    into.Add(new IrExprStmt(this.ListStore(list, place, next)));
    return postfix ? old : next;
  }

  /// <summary>The step of an element of a list as a value: its statements run where it stands.</summary>
  private IrExpr ElementStep(KIndex index, bool increment, bool postfix) {
    var outer = this._pending.ToList();
    this._pending.Clear();
    try {
      var body = new List<IrStmt>();
      var value = this.ElementStep(index, increment, postfix, true, body);
      return new IrBlockValue(new IrBlock(body), value);
    } finally {
      this._pending.InsertRange(0, outer);
    }
  }

  /// <summary>Whether an index is one of a list, whose elements are no place of the IR's step.</summary>
  private bool IsListElement(KExpression target) => target is KIndex index && this.ProbedType(index.Receiver) is { IsList: true };

}
