using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Variables that hand an array parameter and new arrays back and forth (a merge sort's ping-pong of
/// source and target), which Rust cannot borrow: each variable is the position of its array instead, 0 for
/// the parameter and <c>n</c> for the <c>n</c>th new array of a local list that holds them. A read, a write
/// and the length go to the parameter or to the list's element as the position says, so the caller's array
/// is written exactly where the source writes it; two of them are the same array where their positions are equal.
/// </summary>
/// <remarks>
/// A function is rewritten only where every use of such a variable is one of those - an element read, written
/// or stepped as a statement, the length, the identity of one of them and another or the parameter, a declaration or
/// an assignment of the parameter, another of them or a new array - and where some variable takes the array of
/// another, the parameter is not assigned and no lambda names them. Any other function stays as it is.
/// </remarks>
internal static class ArraySlots {

  /// <summary>The module with every function that hands an array parameter and new arrays back and forth rewritten.</summary>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(Function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Function(IrFunction function) {
    foreach (var parameter in function.Parameters.Where(parameter => parameter.Type.IsArray && !parameter.IsReference))
      if (Slots.Of(function, parameter) is { } rewritten)
        function = rewritten;

    return function;
  }

  private sealed class Slots {

    private readonly IrLocal _parameter;
    private readonly HashSet<IrLocal> _group;
    private readonly Dictionary<IrLocal, IrLocal> _positions = [];
    private readonly IrLocal _list;
    private bool _failed;

    private Slots(IrLocal parameter, HashSet<IrLocal> group) {
      this._parameter = parameter;
      this._group = group;
      foreach (var local in group)
        this._positions[local] = new IrLocal(local.Name + "At", IrType.I32);
      this._list = new IrLocal(parameter.Name + "Slots", IrType.List(parameter.Type));
    }

    /// <summary>The function rewritten for the variables of one parameter, or <see langword="null"/> where it is not one to rewrite.</summary>
    public static IrFunction? Of(IrFunction function, IrLocal parameter) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      if (statements.Any(statement => statement is IrAssign assign && assign.Local == parameter))
        return null;

      // The variables of the parameter's type given the parameter, one another or a new array, grown to a fixpoint.
      var group = new HashSet<IrLocal>();
      var givenOther = false;
      for (var changed = true; changed;) {
        changed = false;
        foreach (var (local, value) in Assignments(statements).Where(pair => pair.Local.Type == parameter.Type && !pair.Local.IsReference && !group.Contains(pair.Local)))
          if (value is IrLocalRef reference && (reference.Local == parameter || group.Contains(reference.Local))) {
            group.Add(local);
            changed = true;
          }
      }

      if (group.Count == 0)
        return null;

      foreach (var (local, value) in Assignments(statements).Where(pair => group.Contains(pair.Local))) {
        if (value is IrLocalRef { Local: var other } && group.Contains(other))
          givenOther = true;
        else if (value is not (IrLocalRef or IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }) || value is IrLocalRef { Local: var source } && source != parameter && !group.Contains(source))
          return null;
      }

      // A step of an element is rewritten as a statement of its own only.
      var steps = statements.OfType<IrExprStmt>().Select(statement => statement.Expression).OfType<IrStep>().ToHashSet(ReferenceEqualityComparer.Instance);
      if (!givenOther || !Assignments(statements).Any(pair => group.Contains(pair.Local) && pair.Value is not IrLocalRef)
          || IrTree.Nodes(function.Body).OfType<IrLambda>().Any(lambda => lambda.Captures.Any(group.Contains))
          || IrTree.Nodes(function.Body).OfType<IrStep>().Any(step => step.Target is IrArrayLoad { Array: IrLocalRef { Local: var stepped } } && group.Contains(stepped) && !steps.Contains(step)))
        return null;

      var slots = new Slots(parameter, group);
      var body = slots.Block(function.Body);
      if (slots._failed || IrTree.Nodes(body).Any(node => node is IrLocalRef reference && group.Contains(reference.Local)))
        return null;

      return function with {
        Locals = [.. function.Locals.Where(local => !group.Contains(local)), .. slots._positions.Values, slots._list],
        Body = new IrBlock([new IrDeclare(slots._list, new IrCollection(IrCollectionOp.ListOf, slots._list.Type, [])), .. body.Statements])
      };
    }

    private static IEnumerable<(IrLocal Local, IrExpr Value)> Assignments(IEnumerable<IrStmt> statements) {
      foreach (var statement in statements)
        if (statement is IrDeclare { Initializer: { } initializer } declare)
          yield return (declare.Local, initializer);
        else if (statement is IrAssign assign)
          yield return (assign.Local, assign.Value);
    }

    private bool Named(IrExpr value) => value is IrLocalRef reference && this._group.Contains(reference.Local);

    private bool Member(IrExpr value) => this.Named(value) || value is IrLocalRef reference && reference.Local == this._parameter;

    /// <summary>The position of a variable of the group, or 0 of the parameter.</summary>
    private IrExpr Position(IrExpr value) => this.Named(value) ? new IrLocalRef(this._positions[((IrLocalRef)value).Local]) : new IrConst(IrType.I32, 0);

    private IrExpr IsParameter(IrExpr array) => new IrBinary(IrBinaryOp.Equal, this.Position(array), new IrConst(IrType.I32, 0));

    /// <summary>The new array a position names: the element of the list one before it.</summary>
    private IrExpr Made(IrExpr array)
      => new IrCollection(IrCollectionOp.ListGet, this._parameter.Type, [new IrLocalRef(this._list), new IrBinary(IrBinaryOp.Subtract, this.Position(array), new IrConst(IrType.I32, 1))]);

    private IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statement)]);

    private IEnumerable<IrStmt> Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock inner:
          return [this.Block(inner)];
        case IrDeclare { Initializer: { } value } declare when this._group.Contains(declare.Local):
          return this.Given(value, position => new IrDeclare(this._positions[declare.Local], position));
        case IrDeclare { Initializer: null } declare when this._group.Contains(declare.Local):
          return [new IrDeclare(this._positions[declare.Local], new IrConst(IrType.I32, 0))];
        case IrAssign assign when this._group.Contains(assign.Local):
          return this.Given(assign.Value, position => new IrAssign(this._positions[assign.Local], position));
        case IrStore store when this.Named(store.Array):
          return [new IrIf(this.IsParameter(store.Array),
            new IrBlock([new IrStore(new IrLocalRef(this._parameter), this.Expression(store.Index), this.Expression(store.Value))]),
            new IrBlock([new IrStore(this.Made(store.Array), this.Expression(store.Index), this.Expression(store.Value))]))];
        case IrExprStmt { Expression: IrStep { Target: IrArrayLoad load } step } when this.Named(load.Array):
          return [new IrIf(this.IsParameter(load.Array),
            new IrBlock([new IrExprStmt(step with { Target = new IrArrayLoad(new IrLocalRef(this._parameter), this.Expression(load.Index)) })]),
            new IrBlock([new IrExprStmt(step with { Target = new IrArrayLoad(this.Made(load.Array), this.Expression(load.Index)) })]))];
        default:
          var blocks = IrTree.Blocks(statement).Select(this.Block).ToList();
          var expressions = IrTree.Expressions(statement).Select(this.Expression).ToList();
          return [IrTree.With(statement, expressions, blocks)];
      }
    }

    /// <summary>A variable given a value: the parameter's position, another's, or the position of a new array added to the list.</summary>
    private IEnumerable<IrStmt> Given(IrExpr value, System.Func<IrExpr, IrStmt> take) {
      if (this.Member(value))
        return [take(this.Position(value))];

      return [new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(this._list), this.Expression(value)])),
        take(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(this._list)]))];
    }

    private IrExpr Expression(IrExpr expression) => AliasSpecialization.Rewrite(new IrBlock([new IrExprStmt(expression)]), this.Node) is { Statements: [IrExprStmt { Expression: var rewritten }] } ? rewritten : expression;

    private IrExpr Node(IrExpr node) {
      switch (node) {
        case IrArrayLoad load when this.Named(load.Array):
          return new IrConditional(this.IsParameter(load.Array), new IrArrayLoad(new IrLocalRef(this._parameter), load.Index), new IrArrayLoad(this.Made(load.Array), load.Index));
        case IrArrayLength length when this.Named(length.Array):
          return new IrConditional(this.IsParameter(length.Array), new IrArrayLength(new IrLocalRef(this._parameter)), new IrArrayLength(this.Made(length.Array)));
        case IrReferenceEquals same when this.Member(same.Left) && this.Member(same.Right):
          return new IrBinary(IrBinaryOp.Equal, this.Position(same.Left), this.Position(same.Right));
        default:
          if (IrTree.Operands(node).Any(this.Named))
            this._failed = true;
          return node;
      }
    }

  }

}
