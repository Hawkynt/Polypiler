using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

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
  /// Whether every object the field <paramref name="read"/> reads, <c>holder.key</c>, or the constant that holds it, is of one of
  /// <paramref name="below"/> or none (#4165); so for a parameter of a constructor. For a field, for each class at or below the holder's class that the module may hold objects of,
  /// the last store the constructor nearest it in its lineage makes of the key at its top level stores one of
  /// <paramref name="below"/>, and so does every other store that can reach an object of the class - in a method of the class or
  /// of one above it, or of an object that is not <c>this</c>. A store of a value whose class is not known, or one of the key the
  /// program makes in a way not seen here, proves nothing.
  /// </summary>
  private bool Stored(Expression read, IReadOnlyCollection<ClassModel> below) {
    // A constant of the function holds what its initializer gives, /** @type {LakeKeyak} */ const alg = this.algorithm.
    if (read is Identifier && this._model.Bindings.GetValueOrDefault(read) is Variable { IsConstant: true } local
        && FieldStores.Within(this._model.Candidate.Function.Body, true).OfType<VariableDeclarator>().FirstOrDefault(declarator => declarator.Id == local.Declaration) is { Init: { } initializer })
      return this.Stored(initializer, below);

    // A parameter of a constructor holds what the constructor of each class at or below its class gives it, algorithm of the base of
    // two instances, each of which passes its own.
    if (read is Identifier && this._model.Candidate is { Class: { } owner } candidate && candidate == owner.Constructor
        && this._model.Bindings.GetValueOrDefault(read) is Variable parameter && this._model.Parameters.Contains(parameter))
      return types.Classes.Values.Where(type => type.Lineage.Contains(owner) && (this.Makes(type) || this.Outside(type))).All(type => {
        var line = type.Lineage.ToList();
        return this.ClassOf(read, candidate, line, line.IndexOf(owner)) is { } given && below.Any(given.Lineage.Contains);
      });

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
  /// Whether a store stores an object of one of <paramref name="below"/>, or of a class below one, or null; where it is the store of a
  /// constructor of the class at <paramref name="at"/> of <paramref name="lineage"/>, a parameter it stores is followed down the
  /// calls of <c>super</c> to what the constructor of the class gives.
  /// </summary>
  private bool Fits(FieldStore store, IReadOnlyCollection<ClassModel> below, List<ClassModel> lineage, int at)
    => this.ClassOf(store.Assignment.Right, store.Function, lineage, at) is { } stored && below.Any(stored.Lineage.Contains);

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
        var stated = model.Parameters.Concat(model.Locals).FirstOrDefault(variable => variable.Name == name)?.Type.Class;
        return at >= 0 && function == lineage[at].Constructor && this.Given(function, name, lineage, at) is { } given && (stated is null || given.Lineage.Contains(stated)) ? given : stated;
      default:
        return null;
    }
  }

  /// <summary>The names the program uses as values - anywhere but as what <c>new</c> makes, what a class extends or what a member is read of - found once.</summary>
  private HashSet<string>? _values;

  /// <summary>
  /// Whether outside code may make an object of a class (#4165): one the file exports or hands on as a value, or a global of a
  /// script. Every class of a CommonJS module or of a wrapper is written as public, but JavaScript's callers reach only those it
  /// hands on.
  /// </summary>
  private bool Outside(ClassModel type) {
    if (!type.IsPublic)
      return false;
    if (this.Program is null || type.Declaration is not (ClassDeclaration or ClassExpression) || type.Path is not null || types.Exported.Contains(type.Name))
      return true;
    if (this.Program.Body.Any(statement => statement == type.Declaration ? types.Exported.Count == 0
          : statement is ExportNamedDeclaration or ExportDefaultDeclaration && statement.ChildNodes.Contains(type.Declaration)))
      return true;

    this._values ??= [.. FieldStores.Within(this.Program, true).SelectMany(Values)];
    return this._values.Contains(type.Name);

    static IEnumerable<string> Values(Node parent) {
      foreach (var child in parent.ChildNodes)
        if (child is Identifier { Name: var name } && parent switch {
          NewExpression made => made.Callee != child,
          ClassDeclaration or ClassExpression => false,
          MemberExpression { Computed: false } => false,
          Property { Computed: false } property => property.Value == child,
          VariableDeclarator declarator => declarator.Id != child,
          _ => true
        })
          yield return name;
    }
  }

  /// <summary>
  /// The class of what the module gives a parameter of the constructor that makes objects of the class <paramref name="lineage"/>
  /// starts at, algorithm of <c>new DeoxysII128Instance(this, inverse)</c>: the nearest class every <c>new</c> of the program passes
  /// an object of. <see langword="null"/> where outside code may make one, a constructor below passes the value on, the constructor
  /// assigns the parameter, or the class of an argument is not known.
  /// </summary>
  private ClassModel? Given(Candidate constructor, string name, List<ClassModel> lineage, int at) {
    var position = constructor.Function.Params.ToList().FindIndex(parameter => parameter is Identifier { Name: var named } && named == name);
    if (this.Program is null || this.Outside(lineage[0]) || lineage.Take(at).Any(type => type.Constructor is not null) || position < 0 || FieldStores.Assigns(constructor.Function.Body, name))
      return null;

    var members = types.Classes.Values.Where(type => !type.IsLibrary).SelectMany(type => type.Members.Append(type.Constructor)).OfType<Candidate>().ToList();
    ClassModel? common = null;
    foreach (var made in FieldStores.Within(this.Program, true).OfType<NewExpression>().Where(made => made.Callee is Identifier { Name: var callee } && types.Classes.GetValueOrDefault(callee) == lineage[0])) {
      if (made.Arguments.Count <= position || made.Arguments.Take(position + 1).Any(argument => argument is SpreadElement))
        return null;

      var maker = members.FirstOrDefault(member => FieldStores.Within(member.Function.Body, false).Contains(made));
      if (this.ClassOf(made.Arguments[position], maker, [], -1) is not { } given)
        return null;

      common = common is null ? given : common.Lineage.FirstOrDefault(given.Lineage.Contains);
      if (common is null)
        return null;
    }

    return common;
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

  /// <summary>
  /// Whether node goes on to fail on what a read gives where it is <c>undefined</c>, with nothing done in between (#4165): the
  /// read is the object of a member read or call, <c>a.sizes.length</c>, or it initializes a constant that the next statement
  /// that does anything dereferences before anything else, <c>const s = a.sizes; let m = 0; for (let i = 0; i &lt; s.length; …)</c>.
  /// Its TypeError then comes at the read rather than there, which nothing can tell apart.
  /// </summary>
  private bool Dereferenced(MemberExpression read) {
    var body = this._model.Candidate.Function.Body;
    var parent = FieldStores.Within(body, true).FirstOrDefault(node => node.ChildNodes.Contains(read));
    if (parent is MemberExpression { Optional: false } outer && outer.Object == read)
      return !outer.Computed || outer.Property is Identifier or Acornima.Ast.Literal;
    if (parent is not VariableDeclarator { Id: Identifier constant } declarator || declarator.Init != read
        || this._model.Bindings.GetValueOrDefault(constant) is not Variable { IsConstant: true }
        || FieldStores.Within(body, true).FirstOrDefault(node => node is VariableDeclaration declaration && declaration.Declarations.Contains(declarator)) is not VariableDeclaration statement
        || FieldStores.Within(body, true).OfType<BlockStatement>().FirstOrDefault(block => block.Body.Contains(statement)) is not { } block)
      return false;

    foreach (var next in block.Body.SkipWhile(item => item != statement).Skip(1)) {
      if (Inert(next, constant.Name))
        continue;

      return Leading(next) is { } first && LeadsWith(first, constant.Name);
    }

    return false;
  }

  /// <summary>
  /// The truth of a read of a property only a class below has, of an object nothing proves to be one of it (#4165): node counts
  /// the undefined it reads of an object of another class as false, so the read counts as true only of an object of the class,
  /// and there as its value does - chc's <c>if (blockCipher.SupportedBlockSizes &amp;&amp; …)</c> of a cipher the registry finds. Where
  /// the file makes such an object, the read itself may be undefined (#2931).
  /// <see langword="null"/> for any other node.
  /// </summary>
  private IrExpr? BelowTruth(Node node) {
    if (node is not MemberExpression { Computed: false } member || Binder.KeyOf(member) is not { } key
        || types.Of(member.Object) is not { Kind: JsKind.Object, Class: { } owner } || owner.Field(key) is not null
        || owner.Member(MemberKind.Getter, key) is not null || owner.Member(MemberKind.Method, key) is not null || owner.Member(MemberKind.Setter, key) is not null
        || types.Declaring(owner, key) is not { } below || types.MadeAbove(owner, below) || this.Always(owner, [below]) || this.Stored(member.Object, [below]))
      return null;

    var (first, again) = this.Bound(this.Expression(member.Object));
    var read = this.Property(member, below, new IrCast(IrType.Object(below.Ir), again));
    return new IrBinary(IrBinaryOp.LogicalAnd, new IrTypeTest(first, IrType.Object(below.Ir)), this.Truth(new Typed(read, types.Of(member)), member));
  }

  /// <summary>Whether a statement does nothing node could tell: declarations of literals and of other variables, or nothing.</summary>
  private static bool Inert(Statement statement, string name) => statement switch {
    EmptyStatement => true,
    VariableDeclaration declaration => declaration.Declarations.All(declarator => declarator.Id is Identifier
      && (declarator.Init is null or Acornima.Ast.Literal || declarator.Init is Identifier { Name: var other } && other != name)),
    _ => false
  };

  /// <summary>The expression a statement evaluates first, after declarations that do nothing; <see langword="null"/> for any other statement.</summary>
  private static Expression? Leading(Statement statement) => statement switch {
    ExpressionStatement expression => expression.Expression,
    ReturnStatement { Argument: { } returned } => returned,
    VariableDeclaration { Declarations: [{ Id: Identifier, Init: { } initializer }, ..] } => initializer,
    IfStatement test => test.Test,
    WhileStatement loop => loop.Test,
    ForStatement { Init: null or VariableDeclaration, Test: { } test } loop when loop.Init is not VariableDeclaration declaration || Inert(declaration, "") => test,
    _ => null
  };

  /// <summary>Whether the first thing an expression does is to dereference a variable: read a member of it, nothing with an effect before.</summary>
  private static bool LeadsWith(Expression expression, string name) => expression switch {
    MemberExpression { Optional: false, Object: Identifier { Name: var read } } member => read == name && (!member.Computed || member.Property is Identifier or Acornima.Ast.Literal),
    MemberExpression { Optional: false } member => LeadsWith(member.Object, name),
    CallExpression { Optional: false } call => LeadsWith(call.Callee, name),
    // A logical operator may not evaluate its right side.
    LogicalExpression => false,
    BinaryExpression binary when binary.Left is Acornima.Ast.Literal || binary.Left is Identifier { Name: var left } && left != name => LeadsWith(binary.Right, name),
    BinaryExpression binary => LeadsWith(binary.Left, name),
    AssignmentExpression { Left: Identifier } assignment => LeadsWith(assignment.Right, name),
    _ => false
  };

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
    public static IEnumerable<Node> Within(Node root, bool nested) {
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
