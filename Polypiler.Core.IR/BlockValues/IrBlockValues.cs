using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Takes the block values out of a module as a target writes them (#1994); legalization runs it, with
/// the forms the target's profile has, so the optimizer before it sees the block values themselves. A
/// block value the statement evaluates first, before anything else of it, has its body run as statements
/// in front of the statement, which every target writes. Any other, under <c>&amp;&amp;</c>, <c>||</c>,
/// <c>?:</c>, in a loop's condition or after another operand, takes a form the target has: with
/// <see cref="IrBlockValueForms.Lambda"/> the call of a lambda made where it stands, which runs the body
/// and returns the value only when the source evaluates it, the locals the body declares the lambda's.
/// A target that has <see cref="IrBlockValueForms.Assignments"/> as well keeps a block value of assignments
/// for that form, and lowers the block values inside it where they stand (#2602).
/// A block value no form of the target writes stays, and <see cref="Refusals"/> names it.
/// </summary>
public static class IrBlockValues {

  /// <summary>The code of a block value the target has no form for.</summary>
  public const string Code = "PLY0102";

  /// <summary>
  /// A construct of a function that legalization left and the target has no form for: a block value that does
  /// not run first in its statement, or an alternative (ADR 0400) that was not selected. The arguments are the
  /// function, the target and the construct.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unwritten = new(Code, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}': {1} has no form yet for {2}", "ir.blockvalue.form");

  /// <summary>The construct <see cref="Unwritten"/> names for a block value.</summary>
  public const string BlockValueConstruct = "a statement inside an expression that does not run first in its statement";

  /// <summary>The module without the block values the forms write; the module itself when it has none.</summary>
  /// <param name="module">The module.</param>
  /// <param name="forms">The forms the target writes besides the statements in front of the statement.</param>
  /// <returns>The module whose functions hold no block value the forms write.</returns>
  public static IrModule Lower(IrModule module, IrBlockValueForms forms) {
    ArgumentNullException.ThrowIfNull(module);
    if (!module.Functions.Any(Holds))
      return module;

    return module with { Functions = [.. module.Functions.Select(function => Lower(function, forms))] };
  }

  /// <summary>The function without the block values the forms write; the function itself when it has none.</summary>
  /// <param name="function">The function.</param>
  /// <param name="forms">The forms the target writes besides the statements in front of the statement.</param>
  /// <returns>The function, which holds no block value the forms write.</returns>
  public static IrFunction Lower(IrFunction function, IrBlockValueForms forms) {
    ArgumentNullException.ThrowIfNull(function);
    if (!Holds(function))
      return function;

    var lowering = new Lowering(forms, Shared(function.Body));
    var body = lowering.Block(function.Body);
    return function with { Locals = [.. function.Locals.Concat(lowering.Spills).Where(local => !lowering.Moved.Contains(local))], Body = body };
  }

  /// <summary>Whether a function holds a block value, in a lambda of it too.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when it holds one.</returns>
  public static bool Holds(IrFunction function) => IrTree.Nodes(function.Body).OfType<IrBlockValue>().Any();

  /// <summary>
  /// Every variable the block values of a body read or write: an analysis that follows the statements
  /// of the body but not those inside its expressions assumes nothing of them, as of the variables a
  /// lambda captures.
  /// </summary>
  /// <param name="body">The body of a function.</param>
  /// <returns>The variables; empty when the body holds no block value.</returns>
  public static HashSet<IrLocal> Named(IrBlock body) {
    ArgumentNullException.ThrowIfNull(body);
    var named = new HashSet<IrLocal>();
    foreach (var value in IrTree.Nodes(body).OfType<IrBlockValue>()) {
      named.UnionWith(IrTree.Nodes(value).OfType<IrLocalRef>().Select(reference => reference.Local));
      named.UnionWith(IrTree.Nodes(value).OfType<IrBind>().Select(bind => bind.Local));
      named.UnionWith(IrTree.Nodes(value).OfType<IrLambda>().SelectMany(lambda => lambda.Captures));
      named.UnionWith(Written(value.Body));
    }

    return named;
  }

  /// <summary>The variables the statements of a block write or declare, in its nested blocks too.</summary>
  private static IEnumerable<IrLocal> Written(IrStmt statement) {
    IEnumerable<IrLocal?> own = statement switch {
      IrDeclare declare => [declare.Local],
      IrAssign assign => [assign.Local],
      IrFor loop => loop.PerIteration,
      IrForEachCollection loop => [loop.Element, loop.Value],
      IrForEachSequence loop => [loop.Element],
      IrUsing scope => [scope.Resource],
      IrTry attempt => attempt.Catches.Select(clause => clause.Local),
      _ => []
    };
    var inner = statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements);
    return own.OfType<IrLocal>().Concat(inner.SelectMany(Written));
  }

  /// <summary>
  /// The variables a statement run in front of an operand may change while the operand holds its old value: those it
  /// assigns or declares, those an expression of it assigns, and those a lambda in it writes (#4303).
  /// </summary>
  private static IEnumerable<IrLocal> Changed(IrStmt statement) => Written(statement).Concat(IrTree.Nodes(statement).SelectMany(node => node switch {
    IrBind bind => [bind.Local],
    IrStep { Target: IrLocalRef target } => [target.Local],
    IrBlockValue block => Written(block.Body),
    IrLambda lambda => Written(lambda.Body),
    _ => (IEnumerable<IrLocal>)[]
  }));

  /// <summary>
  /// The variables of a body that a call or a store through a reference may change without naming them: those a lambda
  /// captures and writes, and those a reference is taken of.
  /// </summary>
  private static HashSet<IrLocal> Shared(IrBlock body) => [.. IrTree.Nodes(body).SelectMany(node => node switch {
    IrLambda lambda => Changed(lambda.Body).Intersect(lambda.Captures),
    IrRef { Place: IrLocalRef place } => [place.Local],
    _ => (IEnumerable<IrLocal>)[]
  })];

  /// <summary>One refusal per function of a module that still holds a block value, which the target named has no form for.</summary>
  /// <param name="module">The module, as legalization left it.</param>
  /// <param name="target">The name of the target language.</param>
  /// <returns>The refusals; empty when no function holds a block value.</returns>
  public static IReadOnlyList<Diagnostic> Refusals(IrModule module, string target) => Refusals(module, target, IrBlockValueForms.None);

  /// <summary>One refusal per function of a module that holds a block value none of the forms the target has writes where it stands.</summary>
  /// <param name="module">The module, as legalization left it.</param>
  /// <param name="target">The name of the target language.</param>
  /// <param name="forms">The forms the target writes a block value in where it stands.</param>
  /// <returns>The refusals; empty when every block value left is one the forms write.</returns>
  public static IReadOnlyList<Diagnostic> Refusals(IrModule module, string target, IrBlockValueForms forms) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. module.Functions.Where(function => IrTree.Nodes(function.Body).OfType<IrBlockValue>().Any(value => !Writes(value, forms)))
      .Select(function => Diagnostic.Create(Unwritten, null, function.Name, target, BlockValueConstruct))];
  }

  /// <summary>Whether a form writes a block value where it stands; the lambda form writes every one, legalization made them lambdas.</summary>
  private static bool Writes(IrBlockValue value, IrBlockValueForms forms)
    => forms.HasFlag(IrBlockValueForms.Assignments) && IsAssignments(value);

  /// <summary>
  /// Whether the body of a block value only declares variables, assigns them and evaluates expressions, in
  /// nested blocks too: what <see cref="IrBlockValueForms.Assignments"/> writes as one expression.
  /// </summary>
  /// <param name="value">The block value.</param>
  /// <returns><see langword="true"/> when every statement of its body is one of those.</returns>
  public static bool IsAssignments(IrBlockValue value) {
    ArgumentNullException.ThrowIfNull(value);
    return value.Body.Statements.All(Assigns);
  }

  private static bool Assigns(IrStmt statement) => statement switch {
    IrBlock block => block.Statements.All(Assigns),
    IrDeclare or IrAssign or IrExprStmt => true,
    _ => false
  };

  private sealed class Lowering(IrBlockValueForms forms, HashSet<IrLocal> shared) {

    /// <summary>The locals the bodies made lambdas declare, which are no longer the function's.</summary>
    public HashSet<IrLocal> Moved { get; } = [];

    /// <summary>The temporaries of the function or lambda being lowered that hold an operand evaluated in front of a statement.</summary>
    public List<IrLocal> Spills { get; private set; } = [];

    /// <summary>How many temporaries the function has, so that each has a name of its own.</summary>
    private int _spilled;

    public IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements)
        this.Statement(statement, statements);

      return block with { Statements = statements };
    }

    /// <summary>A statement, after the bodies of the block values it evaluates first.</summary>
    private void Statement(IrStmt statement, List<IrStmt> into) {
      if (statement is IrBlock nested) {
        into.Add(this.Block(nested));
        return;
      }

      var expressions = IrTree.Expressions(statement).ToList();
      // A loop's condition and an exception filter are evaluated again and again, or not at all: nothing
      // of them runs in front of the statement.
      if (expressions.Count > 0 && statement is not (IrWhile or IrDoWhile or IrFor or IrTry)) {
        expressions[0] = this.Hoisted(expressions[0], into);
        // An operand that only reads a variable no body in front writes, or a constant, gives the same
        // value after them and cannot fail: the next operand's block values run in front as well
        // (this._h = [...h] stores into the object of 'this' what the copy loop made).
        for (var index = 1; index < expressions.Count; ++index) {
          var front = new List<IrStmt>();
          var hoisted = this.Hoisted(expressions[index], front);
          var written = this.ChangedBy(front);
          if (!expressions.Take(index).All(operand => Stable(operand, written)))
            break;

          into.AddRange(front);
          expressions[index] = hoisted;
        }
      }

      var blocks = IrTree.Blocks(statement).Select(this.Block).ToList();
      into.Add(IrTree.With(statement, [.. expressions.Select(this.Expression)], blocks));
    }

    /// <summary>The variables statements run in front may change: none where there are none.</summary>
    private HashSet<IrLocal> ChangedBy(List<IrStmt> front) => front.Count == 0 ? [] : [.. shared, .. front.SelectMany(Changed)];

    /// <summary>Whether an operand is a constant or reads a variable the statements run in front of it do not write.</summary>
    private static bool Stable(IrExpr operand, HashSet<IrLocal> written) => operand switch {
      IrConst or IrStrConst => true,
      IrLocalRef reference => !written.Contains(reference.Local),
      _ => false
    };

    /// <summary>An expression whose block values on the path evaluated first have their bodies run in front of the statement.</summary>
    private IrExpr Hoisted(IrExpr expression, List<IrStmt> into) {
      if (expression is IrBlockValue block) {
        foreach (var inner in block.Body.Statements)
          this.Statement(inner, into);

        return this.Hoisted(block.Value, into);
      }

      var operands = IrTree.Operands(expression);
      if (operands.Count == 0 || expression is IrLambda)
        return expression;

      // The first operand is evaluated first and always, whatever the node does with the others.
      var hoisted = new List<IrExpr>(operands);
      hoisted[0] = this.Hoisted(operands[0], into);
      if (!Ordered(expression))
        return IrTree.With(expression, hoisted);

      // A call or a construction evaluates every argument, left to right: the block values of a later one
      // run in front as well, after the arguments before it, each held in a temporary unless it is a constant
      // or a variable those bodies do not write ({ input: fill(...), expected: [...].concat(...) }).
      for (var index = 1; index < hoisted.Count; ++index) {
        var front = new List<IrStmt>();
        var operand = this.Hoisted(hoisted[index], front);
        if (front.Count == 0) {
          hoisted[index] = operand;
          continue;
        }

        var written = this.ChangedBy(front);
        var held = Enumerable.Range(0, index).Where(before => !Stable(hoisted[before], written)).ToList();
        if (held.Any(before => hoisted[before] is IrRef))
          break;

        foreach (var before in held) {
          var spill = new IrLocal($"$spill{this._spilled++}", hoisted[before].Type);
          this.Spills.Add(spill);
          into.Add(new IrDeclare(spill, this.Expression(hoisted[before])));
          hoisted[before] = new IrLocalRef(spill);
        }

        into.AddRange(front);
        hoisted[index] = operand;
      }

      return IrTree.With(expression, hoisted);
    }

    /// <summary>
    /// Whether a node evaluates all its operands, left to right, before it does anything else: a call, a construction, an
    /// operator other than <c>&amp;&amp;</c> and <c>||</c>, a concatenation (#4303), and a call of a function value, which
    /// checks its callee only after its arguments (#3744). A method of a struct is not, as a
    /// temporary of its receiver would be a copy the method changes.
    /// </summary>
    private static bool Ordered(IrExpr expression) => expression switch {
      IrCall or IrNew or IrStructNew or IrCollection or IrInvoke or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.StrConcat } => true,
      IrMethodCall call => call.Target is not { Type.IsStruct: true },
      IrBinary binary => binary.Op is not (IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr),
      _ => false
    };

    /// <summary>An expression whose block values are calls of lambdas, and whose lambdas hold none.</summary>
    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrBlockValue block when forms.HasFlag(IrBlockValueForms.Lambda) && !(forms.HasFlag(IrBlockValueForms.Assignments) && IsAssignments(block)):
          return this.Called(block);
        case IrBlockValue block when forms.HasFlag(IrBlockValueForms.Lambda):
          // Written as one expression where it stands: the block values inside it take the lambda form.
          return block with { Body = this.InPlace(block.Body), Value = this.Expression(block.Value) };
        case IrBlockValue:
          return expression;
        case IrLambda lambda:
          return this.Lambda(lambda);
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

    /// <summary>A block whose expressions have their block values made calls of lambdas where they stand, nothing run in front.</summary>
    private IrBlock InPlace(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.InPlace)] };

    private IrStmt InPlace(IrStmt statement) => statement is IrBlock nested
      ? this.InPlace(nested)
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.InPlace)]);

    /// <summary>A lambda whose body holds no block value; the locals its body's block values declare move to the lambdas made of them.</summary>
    private IrLambda Lambda(IrLambda lambda) {
      if (!IrTree.Nodes(lambda.Body).OfType<IrBlockValue>().Any())
        return lambda;

      var outer = this.Spills;
      this.Spills = [];
      var body = this.Block(lambda.Body);
      var spills = this.Spills;
      this.Spills = outer;
      return lambda with { Locals = [.. lambda.Locals.Concat(spills).Where(local => !this.Moved.Contains(local))], Body = body };
    }

    /// <summary>The call of a lambda that runs the body of a block value and returns its value.</summary>
    private IrInvoke Called(IrBlockValue block) {
      // The bodies of the block values it evaluates first are its own statements now: their locals are the lambda's too.
      var body = this.Block(block.Body);
      var declared = Declared(body).Distinct().ToList();
      this.Moved.UnionWith(declared);
      // A value of no type stands only where a statement evaluates it first, and runs in front of it.
      var value = this.Expression(block.Value);
      var lambda = IrLambda.Of([], value.Type, declared, body with { Statements = [.. body.Statements, new IrReturn(value)] });
      return new IrInvoke(value.Type, lambda, []);
    }

    /// <summary>
    /// The locals a block declares, in its nested blocks too, but not in the lambdas in it: those of
    /// its declarations and those its statements bind, the variables of a loop, a resource and a catch.
    /// </summary>
    private static IEnumerable<IrLocal> Declared(IrStmt statement) {
      IEnumerable<IrLocal?> own = statement switch {
        IrDeclare declare => [declare.Local],
        IrForEachCollection loop => [loop.Element, loop.Value],
        IrForEachSequence loop => [loop.Element],
        IrUsing { IsDeclaration: true } scope => [scope.Resource],
        IrTry attempt => attempt.Catches.Select(clause => clause.Local),
        _ => []
      };
      foreach (var local in own.OfType<IrLocal>())
        yield return local;

      foreach (var block in IrTree.Blocks(statement))
        foreach (var inner in block.Statements.SelectMany(Declared))
          yield return inner;
    }

  }

}
