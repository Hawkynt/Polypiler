using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// What the stores of a field prove of the objects it holds (#4165): <c>this.algorithm.SupportedKeySizes</c> of the instance of a
/// cipher reads a property only the class of block ciphers has, of a field the framework states as an <c>Algorithm</c>. Every
/// object of the instance's class gets the field from the constructor of its class, which stores the algorithm it is given, of a
/// parameter stated as the cipher's algorithm; where every store that can reach an object of the class stores an object of the
/// class that has the property, the read is one of that class and cannot trap.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The program, whose stores of a field <see cref="Stored"/> looks at; none leaves nothing proven.</summary>
  public Program? Program { get; init; }

  /// <summary>The stores of a field by key, of the program and of each class; <see langword="null"/> where a store of the key cannot be seen.</summary>
  private readonly Dictionary<string, FieldStores?> _stores = [];

  /// <summary>
  /// Whether every object the field <paramref name="read"/> reads, <c>holder.key</c>, is one of <paramref name="below"/> or none
  /// (#4165): for each class at or below the holder's class that the module may hold objects of, the last store the constructor
  /// nearest it in its lineage makes of the key at its top level stores one of <paramref name="below"/>, and so does every other
  /// store that can reach an object of the class - in a method of the class or of one above it, or of an object that is not
  /// <c>this</c>. A store of a value whose class is not known, or one of the key the program makes in a way not seen here, proves
  /// nothing.
  /// </summary>
  private bool Stored(Expression read, ClassModel below) {
    if (read is not MemberExpression { Computed: false, Property: Identifier { Name: var key } } field || types.Of(field.Object).Class is not { } holder
        || this.StoresOf(key) is not { } stores)
      return false;

    foreach (var type in types.Classes.Values.Where(type => type.Lineage.Contains(holder) && this.MayHold(type))) {
      var lineage = type.Lineage.ToList();
      var nearest = lineage.FindIndex(ancestor => stores.Last.ContainsKey(ancestor));
      if (nearest < 0 || !this.Fits(stores.Last[lineage[nearest]], below, lineage, nearest))
        return false;

      var overwritten = lineage.Skip(nearest).ToHashSet();
      foreach (var store in stores.All) {
        var context = stores.Context.GetValueOrDefault(store.Assignment);
        if (context is { IsTop: true } && overwritten.Contains(context.Class))
          continue;
        if (context is not null && store.Assignment.Left is MemberExpression { Object: ThisExpression } && !lineage.Contains(context.Class))
          continue;
        if (!this.Fits(store, below, lineage, -1))
          return false;
      }
    }

    return true;
  }

  /// <summary>
  /// Whether a store stores an object of <paramref name="below"/>, or of a class below it, or null; where it is the store of a
  /// constructor of the class at <paramref name="at"/> of <paramref name="lineage"/>, a parameter it stores is followed down the
  /// calls of <c>super</c> to what the constructor of the class gives.
  /// </summary>
  private bool Fits(FieldStore store, ClassModel below, List<ClassModel> lineage, int at)
    => this.ClassOf(store.Assignment.Right, store.Function, lineage, at) is { } stored && stored.Lineage.Contains(below);

  /// <summary>
  /// The class of what an expression of a function gives, or <see langword="null"/> where it is not known: <c>this</c>, an object
  /// made with <c>new</c>, a parameter or a local by its type; a parameter of the constructor of a class above the class at
  /// <paramref name="at"/> by what the constructor below passes for it to <c>super</c>, where the constructor does not reassign it.
  /// </summary>
  private ClassModel? ClassOf(Expression value, Candidate? function, List<ClassModel> lineage, int at) {
    switch (value) {
      case ThisExpression when function is not null:
        return function.Class;
      case NewExpression { Callee: Identifier { Name: var made } }:
        return types.Classes.GetValueOrDefault(made);
      case Identifier { Name: var name } when function is not null:
        if (at > 0 && function == lineage[at].Constructor && Passed(function, name, lineage, at) is var (passed, caller, from))
          return this.ClassOf(passed, caller, lineage, from);

        var model = types.ModelOf(function);
        return model.Parameters.Concat(model.Locals).FirstOrDefault(variable => variable.Name == name)?.Type.Class;
      default:
        return null;
    }
  }

  /// <summary>
  /// What the nearest constructor below the class at <paramref name="at"/> passes to <c>super</c> for the parameter of a name of
  /// the constructor of the class, which the constructor never assigns; <see langword="null"/> where no constructor below has one
  /// call of <c>super</c> at its top that passes the parameter by position.
  /// </summary>
  private static (Expression Passed, Candidate Caller, int At)? Passed(Candidate constructor, string name, List<ClassModel> lineage, int at) {
    var position = constructor.Function.Params.ToList().FindIndex(parameter => parameter is Identifier { Name: var named } && named == name);
    if (position < 0 || FieldStores.Assigns(constructor.Function.Body, name))
      return null;

    var from = lineage.FindLastIndex(at - 1, type => type.Constructor is not null);
    if (from < 0 || lineage[from].Constructor is not { Function.Body: BlockStatement body } caller)
      return null;

    var calls = body.Body.OfType<ExpressionStatement>().Select(statement => statement.Expression).OfType<CallExpression>().Where(call => call.Callee is Super).ToList();
    return calls is [{ Arguments: var arguments }] && position < arguments.Count && arguments.Take(position + 1).All(argument => argument is not SpreadElement)
      ? (arguments[position], caller, from) : null;
  }

  /// <summary>The stores of a key, found once; <see langword="null"/> where the program may store it in a way not looked at here.</summary>
  private FieldStores? StoresOf(string key) {
    if (this._stores.TryGetValue(key, out var known))
      return known;

    return this._stores[key] = this.Program is null ? null : FieldStores.Of(this.Program, key, types.Classes.Values);
  }

  /// <summary>A store of the key, of the function of a class it is in where it is in one.</summary>
  private sealed record FieldStore(AssignmentExpression Assignment, Candidate? Function);

  /// <summary>Where a store is: the class whose member makes it, and whether it is a statement at the top of its constructor.</summary>
  private sealed record StoreContext(ClassModel Class, bool IsTop);

  /// <summary>The stores of one key in a program.</summary>
  private sealed class FieldStores {

    /// <summary>Every store of the key, with the member of a class that makes it.</summary>
    public List<FieldStore> All { get; } = [];

    /// <summary>Where each store made by a member of a class is.</summary>
    public Dictionary<AssignmentExpression, StoreContext> Context { get; } = [];

    /// <summary>The last store of the key to <c>this</c> at the top of the constructor of each class that makes one.</summary>
    public Dictionary<ClassModel, FieldStore> Last { get; } = [];

    /// <summary>The stores of a key of a program, or <see langword="null"/> where one may not be seen.</summary>
    public static FieldStores? Of(Program program, string key, IEnumerable<ClassModel> classes) {
      var stores = new FieldStores();
      var owners = new Dictionary<AssignmentExpression, Candidate>();
      foreach (var type in classes.Where(type => !type.IsLibrary))
        foreach (var member in type.Members.Append(type.Constructor).OfType<Candidate>()) {
          foreach (var node in Within(member.Function.Body, false))
            if (node is AssignmentExpression assignment && Of(assignment, key))
              owners[assignment] = member;

          if (member != type.Constructor || member.Function.Body is not BlockStatement body)
            continue;

          foreach (var statement in body.Body)
            if (statement is ExpressionStatement { Expression: AssignmentExpression { Left: MemberExpression { Object: ThisExpression } } top } && Of(top, key)) {
              stores.Context[top] = new StoreContext(type, true);
              stores.Last[type] = new FieldStore(top, member);
            }
        }

      foreach (var node in Within(program, true))
        switch (node) {
          // Object.assign, Object.defineProperty and Reflect store keys a store expression does not name.
          case CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" or "Reflect" }, Property: Identifier { Name: "assign" or "defineProperty" or "defineProperties" or "set" } } }:
            return null;
          case AssignmentExpression { Left: MemberExpression { Computed: true, Object: ThisExpression, Property: not (StringLiteral or NumericLiteral) } }:
            return null;
          // A pattern, [this.a, this.b] = pair, or the target of a loop stores what no assignment of the key shows.
          case AssignmentExpression { Left: ArrayPattern or ObjectPattern } pattern when Within(pattern.Left, true).Any(part => part is MemberExpression { Computed: false, Property: Identifier { Name: var name } } && name == key):
            return null;
          case ForInStatement { Left: MemberExpression } or ForOfStatement { Left: MemberExpression }:
            return null;
          case AssignmentExpression assignment when Of(assignment, key):
            if (assignment.Operator != Operator.Assignment)
              return null;

            var owner = owners.GetValueOrDefault(assignment);
            if (owner is not null && !stores.Context.ContainsKey(assignment))
              stores.Context[assignment] = new StoreContext(owner.Class!, false);
            stores.All.Add(new FieldStore(assignment, owner));
            break;
        }

      return stores;
    }

    /// <summary>Whether a body assigns a variable of a name anywhere, a function nested in it included.</summary>
    public static bool Assigns(Node body, string name)
      => Within(body, true).Any(node => node is AssignmentExpression { Left: Identifier { Name: var assigned } } && assigned == name
        || node is UpdateExpression { Argument: Identifier { Name: var updated } } && updated == name
        || node is AssignmentExpression { Left: ArrayPattern or ObjectPattern } pattern && Within(pattern.Left, true).Any(part => part is Identifier { Name: var bound } && bound == name));

    /// <summary>Whether an assignment stores the key of an object.</summary>
    private static bool Of(AssignmentExpression assignment, string key) => assignment.Left is MemberExpression { Computed: false, Property: Identifier { Name: var name } } && name == key;

    /// <summary>
    /// The nodes of a body, with <paramref name="nested"/> those of a function or class nested in it, whose <c>this</c> is another,
    /// and without them otherwise; arrows, whose <c>this</c> is that of the body, are looked into.
    /// </summary>
    private static IEnumerable<Node> Within(Node root, bool nested) {
      var pending = new Stack<Node>([root]);
      while (pending.TryPop(out var node)) {
        yield return node;
        if (!nested && node != root && node is FunctionDeclaration or FunctionExpression or ClassDeclaration or ClassExpression)
          continue;

        foreach (var child in node.ChildNodes)
          pending.Push(child);
      }
    }
  }
}
