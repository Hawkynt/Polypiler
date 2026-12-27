using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Spans over new memory that stay in their function (#3736): <c>Span&lt;int&gt; t = stackalloc int[64]</c> is an
/// <c>int[]</c>. A view is an object around an array, a first element and a length; where it is all of an array nothing
/// else names and only its elements, its length, a fill or a part of it are asked for, the array alone does.
/// </summary>
internal sealed class JvmWholeViews {

  /// <summary>What the name of such an array begins with, which no name of a source does.</summary>
  private const string Prefix = "#array ";

  /// <summary>The views that are arrays, and those arrays. Two blocks may each hold a local of one name and type: the emitter tells them apart as objects, and so does this.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _arrays;

  private JvmWholeViews(IEnumerable<IrLocal> views)
    => this._arrays = views.ToDictionary<IrLocal, IrLocal, IrLocal>(view => view, view => new IrLocal(Prefix + view.Name, ArrayOf(view.Type)), ReferenceEqualityComparer.Instance);

  /// <summary>The module with those spans as arrays.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(Rewritten).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  private static IrFunction Rewritten(IrFunction function) {
    var views = function.Locals.Where(local => local.Type is { IsView: true, IsVolatile: false }).ToHashSet<IrLocal>(ReferenceEqualityComparer.Instance);
    if (views.Count > 0)
      new Uses(views).Block(function.Body);

    return views.Count == 0 ? function : new JvmWholeViews(views).Function(function);
  }

  private static IrType ArrayOf(IrType view) => IrType.Array(view.Element!);

  /// <summary>Whether a value is a view of all of an array it makes.</summary>
  private static bool Makes(IrExpr value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } => true,
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }] } => true,
    IrConditional choice => Makes(choice.WhenTrue) && Makes(choice.WhenFalse),
    _ => false
  };

  /// <summary>Whether an operation asks its view for no more than its array has.</summary>
  private static bool IsOfArray(IrExpr operation) => operation is IrArrayLoad or IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.Slice or IrIntrinsicOp.ViewFill };

  /// <summary>Takes from a set of views each one that has a use or a value an array does not do for.</summary>
  private sealed class Uses(HashSet<IrLocal> views) {

    public void Block(IrBlock block) {
      foreach (var statement in block.Statements)
        this.Statement(statement);
    }

    private void Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock inner:
          this.Block(inner);
          return;
        case IrDeclare declaration:
          this.Write(declaration.Local, declaration.Initializer);
          return;
        case IrAssign assignment:
          this.Write(assignment.Local, assignment.Value);
          return;
        case IrStore { Array: IrLocalRef } store:
          this.Expression(store.Index);
          this.Expression(store.Value);
          return;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Expression(expression);
      foreach (var block in IrTree.Blocks(statement))
        this.Block(block);
    }

    private void Write(IrLocal local, IrExpr? value) {
      if (value is null || !Makes(value))
        views.Remove(local);
      if (value is not null)
        this.Expression(value);
    }

    private void Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef mention:
          views.Remove(mention.Local);
          return;
        case IrLambda lambda:
          views.ExceptWith(lambda.Captures);
          return;
        case IrBind bind:
          views.Remove(bind.Local);
          break;
        case IrBlockValue value:
          this.Block(value.Body);
          break;
      }

      var operands = IrTree.Operands(expression);
      foreach (var operand in IsOfArray(expression) && operands[0] is IrLocalRef ? operands.Skip(1) : operands)
        this.Expression(operand);
    }

  }

  // --------------------------------------------------------- The arrays

  private IrFunction Function(IrFunction function) => function with { Locals = [.. function.Locals.Select(this.Local)], Body = this.Block(function.Body) };

  private IrLocal Local(IrLocal local) => this._arrays.GetValueOrDefault(local, local);

  private IrBlock Block(IrBlock block) => new([.. block.Statements.Select(this.Statement)]);

  private IrStmt Statement(IrStmt statement) => statement switch {
    IrBlock block => this.Block(block),
    IrDeclare { Initializer: { } value } declaration when this._arrays.TryGetValue(declaration.Local, out var array) => declaration with { Local = array, Initializer = this.Made(value) },
    IrAssign assignment when this._arrays.TryGetValue(assignment.Local, out var array) => assignment with { Local = array, Value = this.Made(assignment.Value) },
    _ => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)])
  };

  /// <summary>The array of a value that <see cref="Makes"/> one.</summary>
  private IrExpr Made(IrExpr value) => value switch {
    IrConditional choice => new IrConditional(this.Expression(choice.Condition), this.Made(choice.WhenTrue), this.Made(choice.WhenFalse)) { Origins = choice.Origins },
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } memory => new IrNewArray(ArrayOf(memory.Type), this.Expression(memory.Arguments[0])) { Origins = memory.Origins },
    _ => this.Expression(((IrIntrinsic)value).Arguments[0])
  };

  private IrExpr Expression(IrExpr expression) {
    switch (expression) {
      case IrLocalRef mention:
        return this._arrays.TryGetValue(mention.Local, out var array) ? new IrLocalRef(array) { Origins = mention.Origins } : mention;
      case IrLambda:
        return expression;
      case IrBlockValue value:
        return value with { Body = this.Block(value.Body), Value = this.Expression(value.Value) };
    }

    IReadOnlyList<IrExpr> operands = [.. IrTree.Operands(expression).Select(this.Expression)];
    return expression is IrIntrinsic intrinsic && IsOfArray(intrinsic) && operands[0].Type.IsArray ? OnArray(intrinsic, operands) : IrTree.With(expression, operands);
  }

  /// <summary>An operation on a view as the one on its array.</summary>
  private static IrExpr OnArray(IrIntrinsic operation, IReadOnlyList<IrExpr> operands) => operation.Op switch {
    IrIntrinsicOp.ViewLength => new IrArrayLength(operands[0]) { Origins = operation.Origins },
    IrIntrinsicOp.Slice => operation with { Op = IrIntrinsicOp.ViewOf, Arguments = operands },
    _ => operation with { Op = IrIntrinsicOp.ArrayFill, Arguments = operands }
  };

}
