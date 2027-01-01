using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Variables that hand an array parameter and new arrays back and forth (a merge sort's ping-pong of
/// source and target), which Rust cannot borrow: each variable is the position of its array instead, 0 for
/// the parameter, <c>-k</c> for the <c>k</c>th other parameter of its type it is given (compression/bzip2.js's
/// <c>src</c> and <c>dst</c> of <c>sa</c> and <c>scratch</c>, #3163) and <c>n</c> for the <c>n</c>th new array of a
/// local list that holds them. A read, a write and the length go to the parameter or to the list's element as the
/// position says, so the caller's array is written exactly where the source writes it; two of them are the same
/// array where their positions are equal.
/// </summary>
/// <remarks>
/// A function is rewritten only where every use of such a variable is one of those - an element read, written
/// or stepped as a statement, the length, the identity of one of them and another or the parameter, a declaration or
/// an assignment of the parameter, another of them or a new array - and where some variable takes the array of
/// another, the parameter is not assigned and no lambda names them. Positions of two parameters are compared only where
/// every call gives them two arrays (<see cref="DistinctArguments"/>) and the function writes through the variables, so that a
/// caller outside borrows two as well: one array under two positions would compare as two. Any other function stays as it is.
/// </remarks>
internal static class ArraySlots {

  /// <summary>The module with every function that hands an array parameter and new arrays back and forth rewritten.</summary>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(function => Function(module, function)).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Function(IrModule module, IrFunction function) {
    foreach (var parameter in function.Parameters.Where(parameter => parameter.Type.IsArray && !parameter.IsReference))
      if (Slots.Of(module, function, parameter) is { } rewritten)
        function = rewritten;

    return function;
  }

  private sealed class Slots {

    private readonly IrLocal _parameter;
    private readonly List<IrLocal> _others;
    private readonly bool _made;
    private readonly HashSet<IrLocal> _group;
    private readonly Dictionary<IrLocal, IrLocal> _positions = [];
    private readonly IrLocal _list;
    private bool _failed;
    private bool _compared;
    private bool _written;

    private Slots(IrFunction function, IrLocal parameter, List<IrLocal> others, bool made, HashSet<IrLocal> group) {
      this._parameter = parameter;
      this._others = others;
      this._made = made;
      this._group = group;
      // A variable of the source may have the name already, and one name and type is one variable.
      var taken = function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(System.StringComparer.Ordinal);
      foreach (var local in group)
        this._positions[local] = new IrLocal(Free(local.Name + "At", taken), IrType.I32);
      this._list = new IrLocal(Free(parameter.Name + "Slots", taken), IrType.List(parameter.Type));
    }

    private static string Free(string name, HashSet<string> taken) {
      var free = name;
      for (var number = 2; !taken.Add(free); ++number)
        free = name + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
      return free;
    }

    /// <summary>The function rewritten for the variables of one parameter, or <see langword="null"/> where it is not one to rewrite.</summary>
    public static IrFunction? Of(IrModule module, IrFunction function, IrLocal parameter) {
      var statements = ArrayOwnership.Statements(function.Body).ToList();
      if (statements.Any(statement => statement is IrAssign assign && assign.Local == parameter))
        return null;

      // The other parameters of its type a variable may be given, never assigned themselves. Two parameters are rewritten
      // once, from the first of them.
      var index = function.Parameters.ToList().IndexOf(parameter);
      var candidates = function.Parameters.Where(other => other != parameter && other.Type == parameter.Type && !other.IsReference
        && !statements.Any(statement => statement is IrAssign assign && assign.Local == other)).ToHashSet();

      // The variables of the parameter's type given the parameter, one another, another parameter of its type or a new array, grown to a fixpoint.
      var group = new HashSet<IrLocal>();
      var others = new List<IrLocal>();
      var givenOther = false;
      for (var changed = true; changed;) {
        changed = false;
        foreach (var (local, value) in Assignments(statements).Where(pair => pair.Local.Type == parameter.Type && !pair.Local.IsReference && !group.Contains(pair.Local)
            && !function.Parameters.Contains(pair.Local)))
          if (value is IrLocalRef reference && (reference.Local == parameter || group.Contains(reference.Local))) {
            group.Add(local);
            changed = true;
          }
        // A parameter given to a variable of the group joins it as one of the arrays its variables may hold.
        foreach (var (local, value) in Assignments(statements).Where(pair => group.Contains(pair.Local)))
          if (value is IrLocalRef { Local: var given } && candidates.Contains(given) && !others.Contains(given)) {
            if (function.Parameters.ToList().IndexOf(given) < index)
              return null;
            others.Add(given);
            changed = true;
          }
      }

      if (group.Count == 0)
        return null;

      foreach (var (local, value) in Assignments(statements).Where(pair => group.Contains(pair.Local))) {
        if (value is IrLocalRef { Local: var other } && group.Contains(other))
          givenOther = true;
        else if (value is not (IrLocalRef or IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf })
            || value is IrLocalRef { Local: var source } && source != parameter && !group.Contains(source) && !others.Contains(source))
          return null;
      }

      // A step of an element is rewritten as a statement of its own only.
      var steps = statements.OfType<IrExprStmt>().Select(statement => statement.Expression).OfType<IrStep>().ToHashSet(ReferenceEqualityComparer.Instance);
      var made = Assignments(statements).Any(pair => group.Contains(pair.Local) && pair.Value is not IrLocalRef);
      if (!givenOther || !made && others.Count == 0
          || IrTree.Nodes(function.Body).OfType<IrLambda>().Any(lambda => lambda.Captures.Any(group.Contains))
          || IrTree.Nodes(function.Body).OfType<IrStep>().Any(step => step.Target is IrArrayLoad { Array: IrLocalRef { Local: var stepped } } && group.Contains(stepped) && !steps.Contains(step)))
        return null;

      var slots = new Slots(function, parameter, others, made, group);
      var body = slots.Block(function.Body);
      if (slots._failed || IrTree.Nodes(body).Any(node => node is IrLocalRef reference && group.Contains(reference.Local)))
        return null;

      // One array given as two of the parameters is one array under two positions.
      if (slots._compared && others.Count > 0
          && !(slots._written && DistinctArguments.Of(module, function, [index, .. others.Select(other => function.Parameters.ToList().IndexOf(other))])))
        return null;

      // Without a new array no list holds any: the positions are those of the parameters alone.
      return made
        ? function with {
          Locals = [.. function.Locals.Where(local => !group.Contains(local)), .. slots._positions.Values, slots._list],
          Body = new IrBlock([new IrDeclare(slots._list, new IrCollection(IrCollectionOp.ListOf, slots._list.Type, [])), .. body.Statements])
        }
        : function with { Locals = [.. function.Locals.Where(local => !group.Contains(local)), .. slots._positions.Values], Body = body };
    }

    private static IEnumerable<(IrLocal Local, IrExpr Value)> Assignments(IEnumerable<IrStmt> statements) {
      foreach (var statement in statements)
        if (statement is IrDeclare { Initializer: { } initializer } declare)
          yield return (declare.Local, initializer);
        else if (statement is IrAssign assign)
          yield return (assign.Local, assign.Value);
    }

    private bool Named(IrExpr value) => value is IrLocalRef reference && this._group.Contains(reference.Local);

    private bool Member(IrExpr value) => this.Named(value) || value is IrLocalRef reference && (reference.Local == this._parameter || this._others.Contains(reference.Local));

    /// <summary>The position of a variable of the group, 0 of the parameter, <c>-k</c> of the <c>k</c>th other parameter.</summary>
    private IrExpr Position(IrExpr value) => this.Named(value) ? new IrLocalRef(this._positions[((IrLocalRef)value).Local])
      : new IrConst(IrType.I32, value is IrLocalRef { Local: var other } && this._others.IndexOf(other) is var at and >= 0 ? -(at + 1) : 0);

    /// <summary>
    /// What a variable's array gives, as its position says: the parameter's, each other parameter's in turn, then the new array's;
    /// the last parameter's where there is no new array.
    /// </summary>
    private T Chosen<T>(IrExpr array, System.Func<IrExpr, T> of, System.Func<IrExpr, T, T, T> choose) {
      List<IrExpr> places = [new IrLocalRef(this._parameter), .. this._others.Select(other => (IrExpr)new IrLocalRef(other))];
      var result = this._made ? of(this.Made(array)) : of(places[^1]);
      var last = this._made ? places.Count - 1 : places.Count - 2;
      for (var at = last; at >= 0; --at)
        result = choose(new IrBinary(IrBinaryOp.Equal, this.Position(array), new IrConst(IrType.I32, at == 0 ? 0 : -at)), of(places[at]), result);
      return result;
    }

    private IrExpr ChosenValue(IrExpr array, System.Func<IrExpr, IrExpr> of)
      => this.Chosen(array, of, (test, then, otherwise) => new IrConditional(test, then, otherwise));

    /// <summary>A write, to the array the position names: every array a variable may hold is written as far as Rust knows.</summary>
    private IrStmt ChosenStatement(IrExpr array, System.Func<IrExpr, IrStmt> of) {
      this._written = true;
      return this.Chosen(array, of, (test, then, otherwise) => new IrIf(test, new IrBlock([then]), new IrBlock([otherwise])));
    }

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
          return [this.ChosenStatement(store.Array, place => new IrStore(place, this.Expression(store.Index), this.Expression(store.Value)))];
        case IrExprStmt { Expression: IrStep { Target: IrArrayLoad load } step } when this.Named(load.Array):
          return [this.ChosenStatement(load.Array, place => new IrExprStmt(step with { Target = new IrArrayLoad(place, this.Expression(load.Index)) }))];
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
          return this.ChosenValue(load.Array, place => new IrArrayLoad(place, load.Index));
        case IrArrayLength length when this.Named(length.Array):
          return this.ChosenValue(length.Array, place => new IrArrayLength(place));
        case IrReferenceEquals same when this.Member(same.Left) && this.Member(same.Right):
          this._compared = true;
          return new IrBinary(IrBinaryOp.Equal, this.Position(same.Left), this.Position(same.Right));
        default:
          if (IrTree.Operands(node).Any(this.Named))
            this._failed = true;
          return node;
      }
    }

  }

}
