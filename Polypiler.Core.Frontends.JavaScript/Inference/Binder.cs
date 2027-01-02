using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Reads the body of one function once, before any type is known: it gives every identifier the
/// variable or constant it names and lists how values reach the variables, the result and the
/// parameters of the functions called. It refuses nothing. What the subset does not have it leaves
/// alone, and the lowering, which meets the constructs in source order, names the first one.
/// <para>
/// The scoping is the lowering's: a declaration lives until its block ends, also a <c>var</c>, and a
/// name declared while it is visible is a second declaration.
/// </para>
/// </summary>
internal sealed partial class Binder(FunctionModel model, List<Candidate> candidates, IReadOnlyDictionary<string, ModuleConstant> constants, string source) {

  private readonly Dictionary<string, Variable> _scope = [];
  private List<string> _declared = [];

  /// <summary>The names the scope has from the functions around a nested function, which a declaration of its own may hide.</summary>
  private readonly HashSet<string> _inherited = [];

  /// <summary>The variables of the functions around that a declaration of the body hides, by name, until its block ends.</summary>
  private readonly Dictionary<string, Variable> _hidden = [];

  /// <summary>The declarations of the function that hid another so far.</summary>
  private int _shadowCount;

  /// <summary>The variables of the function each inner block's declarations hide, by the list of names the block declares (#2374).</summary>
  private readonly Dictionary<List<string>, List<(string Name, Variable Hidden)>> _shadows = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The variables of the <c>for (var …)</c> loops that ended, by name, with the names of the block around the loop
  /// (#3685): a var is one of the whole function, so the block names it after the loop, until the block ends. A later
  /// declaration of the name in the block, or in one inside it, is an assignment to the same variable.
  /// </summary>
  private readonly Dictionary<string, (Variable Counter, List<string> Around)> _ended = [];

  /// <summary>The callee of the call being read, which is no use of a function as a value.</summary>
  private Node? _callee;

  /// <summary>Makes the candidate of a function nested in the body and binds it, with the variables it sees.</summary>
  public System.Func<FunctionModel, IFunction, string, IReadOnlyDictionary<string, Variable>, Candidate>? Nest { get; init; }

  /// <summary>The variables of the module, which every name of a function that no local or parameter hides names.</summary>
  public IReadOnlyDictionary<string, Variable> Globals { get; init; } = new Dictionary<string, Variable>();

  /// <summary>The copy of a function each call the import gave one calls, by the callee of the call.</summary>
  public IReadOnlyDictionary<CallSite, Candidate> Redirects { get; init; } = new Dictionary<CallSite, Candidate>();

  /// <summary>The classes of the file by name, which a name that nothing else of the function names names.</summary>
  public IReadOnlyDictionary<string, ClassModel> Classes { get; init; } = new Dictionary<string, ClassModel>();

  /// <summary>The class a name names: one of the file, where no local, parameter, variable or constant of its name hides it.</summary>
  public ClassModel? ClassNamed(Node node) => node switch {
    Identifier { Name: var name } when !this._scope.ContainsKey(name) && !this.Globals.ContainsKey(name) && !constants.ContainsKey(name)
      => this.Classes.GetValueOrDefault(name),
    // A constructor function an object holds is named by its path, new OpCodes._BitStream(…) (#2521).
    MemberExpression member when FunctionCollector.Path(member) is { } path && !this._scope.ContainsKey(path[..path.IndexOf('.')])
      => this.Classes.Values.FirstOrDefault(type => type.Path == path),
    _ => null
  };

  /// <summary>
  /// A branch of an <c>if</c> whose test is <c>Array.isArray</c> of a variable, alone or under !, and the flows of it, which run
  /// only where the test comes out as <paramref name="side"/> (#2650): a branch the type of the variable decides against is
  /// not lowered, so what it does reaches nothing.
  /// </summary>
  private void Guarded(Expression test, bool side, Statement branch) {
    var first = model.Flows.Count;
    this.Body(branch);
    if (KindTest(test, side) is not { } guard)
      return;

    for (var index = first; index < model.Flows.Count; ++index)
      model.Flows[index] = model.Flows[index] with { Guards = [.. model.Flows[index].Guards, guard] };
  }

  /// <summary>
  /// What a test of what a parameter of a specialisation is gives (#2744): <c>typeof data === 'string'</c> of the alternative it takes,
  /// under !, &amp;&amp; and ||; <see langword="null"/> where it is not decided so.
  /// </summary>
  private bool? Taken(Expression test) => test switch {
    UnaryExpression { Operator: Operator.LogicalNot, Argument: var negated } => !this.Taken(negated),
    // Decided by its left operand, or by the right one where the left is decided as well: an undecided left one runs, effects and all.
    LogicalExpression { Operator: Operator.LogicalAnd } both => this.Taken(both.Left) switch {
      false => false,
      true => this.Taken(both.Right),
      _ => null
    },
    LogicalExpression { Operator: Operator.LogicalOr } either => this.Taken(either.Left) switch {
      true => true,
      false => this.Taken(either.Right),
      _ => null
    },
    // The parameter itself as a test: an array or an object that cannot be null is always true.
    Identifier tested when this.Alternative(tested) is { Kind: JsKind.Array or JsKind.Record or JsKind.Object or JsKind.Map or JsKind.Set, IsAbsent: false } => true,
    // A string, a number and the like are neither an Array nor a view; whether an array is one of the two its type does not say.
    CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" or "ArrayBuffer" } holder, Property: Identifier { Name: "isArray" or "isView" } }, Arguments: [Identifier tested] }
      when !this._scope.ContainsKey(holder.Name) && this.Alternative(tested) is { Kind: JsKind.String or JsKind.Number or JsKind.Boolean or JsKind.BigInt } => false,
    BinaryExpression { Operator: Operator.StrictEquality or Operator.Equality or Operator.StrictInequality or Operator.Inequality } compared
      when (this.TypeOf(compared.Left, compared.Right) ?? this.TypeOf(compared.Right, compared.Left)) is { } equal
      => compared.Operator is Operator.StrictEquality or Operator.Equality ? equal : !equal,
    _ => null
  };

  /// <summary>Whether <c>typeof</c> of a parameter a specialisation takes an alternative for gives a string literal; <see langword="null"/> for any other pair.</summary>
  private bool? TypeOf(Expression operand, Expression text) => (operand, text) switch {
    (UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier tested }, StringLiteral { Value: var name }) when this.Alternative(tested) is { } type && TypeName(type) is { } named
      => named == name,
    // The length of an array or a string that cannot be null is a number.
    (UnaryExpression { Operator: Operator.TypeOf, Argument: MemberExpression { Computed: false, Object: Identifier tested, Property: Identifier { Name: "length" } } }, StringLiteral { Value: var name })
      when this.Alternative(tested) is { Kind: JsKind.Array or JsKind.String, IsAbsent: false }
      => name == "number",
    _ => null
  };

  /// <summary>The type of the alternative a specialisation takes for the parameter a name reads, or <see langword="null"/> for any other name.</summary>
  private JsType? Alternative(Identifier name)
    => model.Bindings.GetValueOrDefault(name) is Variable { IsParameter: true, Declared: { } type } parameter && model.Candidate.Alternatives?.ContainsKey(parameter.Name) == true ? type : null;

  /// <summary>What <c>typeof</c> gives of every value of a type, or <see langword="null"/> where values of the type differ in it.</summary>
  private static string? TypeName(JsType type) => type switch {
    { MayBeUndefined: true } => null,
    { Kind: JsKind.Array or JsKind.Record or JsKind.Object or JsKind.Map or JsKind.Set } => "object",
    { MayBeNull: true } => null,
    { Kind: JsKind.String } => "string",
    { Kind: JsKind.Number } => "number",
    { Kind: JsKind.Boolean } => "boolean",
    { Kind: JsKind.BigInt } => "bigint",
    _ => null
  };

  /// <summary>
  /// The variable <c>Array.isArray</c> or a comparison of its <c>typeof</c> with a kind tests and the side the branch needs, through any !;
  /// <see langword="null"/> for any other test.
  /// </summary>
  private KindGuard? KindTest(Expression test, bool side) => test switch {
    UnaryExpression { Operator: Operator.LogicalNot, Argument: var negated } => this.KindTest(negated, !side),
    CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" } holder, Property: Identifier { Name: "isArray" } }, Arguments: [Identifier tested] }
      when !this._scope.ContainsKey(holder.Name) && model.Bindings.GetValueOrDefault(tested) is Variable variable => new KindGuard(variable, side),
    BinaryExpression { Operator: Operator.StrictEquality or Operator.Equality or Operator.StrictInequality or Operator.Inequality } comparison
      when (Typeof(comparison.Left, comparison.Right) ?? Typeof(comparison.Right, comparison.Left)) is var (tested, kind)
        && model.Bindings.GetValueOrDefault(tested) is Variable variable
      => new KindGuard(variable, side == (comparison.Operator is Operator.StrictEquality or Operator.Equality), kind.Kind, kind.Member),
    // The truth of a variable, and an && or || of tests (#2912): the false side of an && runs where any of its tests fails, the
    // true side of an || where any holds. A test of a part that is no kind test decides nothing of an "any", and leaves "all" to the others.
    Identifier tested when model.Bindings.GetValueOrDefault(tested) is Variable variable => new KindGuard(variable, side, Truth: true),
    LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } both => this.Joined(both, side),
    _ => null
  };

  /// <summary>The guard of an <c>&amp;&amp;</c> or <c>||</c> of tests on a side: all of its parts' guards, or any of them; <see langword="null"/> where it decides nothing.</summary>
  private KindGuard? Joined(LogicalExpression both, bool side) {
    var all = side == (both.Operator == Operator.LogicalAnd);
    var parts = new[] { this.KindTest(both.Left, side), this.KindTest(both.Right, side) };
    if (all)
      return parts.OfType<KindGuard>().ToList() is { Count: > 0 } known ? new KindGuard(known[0].Tested, true, Parts: known, All: true) : null;

    return parts is [{ } left, { } right] ? new KindGuard(left.Tested, true, Parts: [left, right]) : null;
  }

  /// <summary>
  /// The name of <c>typeof name</c>, or of <c>typeof name.length</c> (#2912), beside a string literal, the literal's text and the
  /// member; <see langword="null"/> for anything else.
  /// </summary>
  private static (Identifier Tested, (string Kind, string? Member) Kind)? Typeof(Expression operand, Expression other) => (operand, other) switch {
    (UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier tested }, StringLiteral { Value: var kind }) => (tested, (kind, null)),
    (UnaryExpression { Operator: Operator.TypeOf, Argument: MemberExpression { Computed: false, Object: Identifier tested, Property: Identifier { Name: "length" } } }, StringLiteral { Value: var kind })
      => (tested, (kind, "length")),
    _ => null
  };

  /// <summary>The key <c>delete o.k</c> or <c>delete o['k']</c> removes (#3834), or <see langword="null"/>.</summary>
  public static string? DeletedKey(MemberExpression member) => KeyOf(member) ?? (member is { Computed: true, Property: StringLiteral { Value: var key } } ? key : null);

  /// <summary>The key of a member as the source spells it - a name, or <c>#name</c> for a private one - or <see langword="null"/> for a computed one.</summary>
  public static string? KeyOf(MemberExpression member) => member switch {
    { Computed: false, Property: Identifier { Name: var name } } => name,
    { Computed: false, Property: PrivateIdentifier { Name: var name } } => "#" + name,
    _ => null
  };

  /// <summary>
  /// For <c>a.push.apply(a, b)</c>, whose receiver and first argument are one reference - a name, or a
  /// field of <c>this</c> or of a name - the array pushed onto and the spread element-wise equivalent of
  /// <c>b</c>; <see langword="null"/> for any other call.
  /// </summary>
  public static (Node Receiver, SpreadElement Spread)? PushApply(CallExpression call)
    => call is { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "apply" }, Object: MemberExpression { Computed: false, Property: Identifier { Name: "push" }, Object: var receiver } }, Arguments: [var self, Expression values] }
      && SameReference(receiver, self)
      ? (receiver, new SpreadElement(values) { Range = values.Range, Location = values.Location }) : null;

  /// <summary>Whether two expressions name one place: the same name, <c>this</c>, or the same key of the same place.</summary>
  private static bool SameReference(Node first, Node second) => (first, second) switch {
    (Identifier a, Identifier b) => a.Name == b.Name,
    (ThisExpression, ThisExpression) => true,
    (MemberExpression a, MemberExpression b) => KeyOf(a) is { } key && key == KeyOf(b) && SameReference(a.Object, b.Object),
    _ => false
  };

  /// <summary>The static getter a member expression reads, <c>Class.key</c>, or <see langword="null"/> (#2494).</summary>
  public Candidate? StaticGetter(Node node)
    => node is MemberExpression { Computed: false } member && this.ClassNamed(member.Object) is { } owner && KeyOf(member) is { } key ? owner.Member(MemberKind.Getter, key, true) : null;

  /// <summary>The static field a member expression names, <c>Class.key</c>, or <see langword="null"/>.</summary>
  private Variable? StaticField(Node node)
    => node is MemberExpression member && this.ClassNamed(member.Object) is { } owner && KeyOf(member) is { } key && owner.Statics.TryGetValue(key, out var field) ? field : null;

  /// <summary>The enum objects of the file, which a name names that nothing else of its name hides.</summary>
  public IReadOnlyDictionary<string, EnumObject> Enums { get; init; } = new Dictionary<string, EnumObject>();

  /// <summary>
  /// Binds the initializers of the variables of the module, in source order. Each sees the variables
  /// declared before it and the constants; a later variable it names is in its temporal dead zone.
  /// </summary>
  public void BindInitializers(IReadOnlyList<Variable> globals, IReadOnlyDictionary<string, Variable>? aliases = null) {
    foreach (var global in globals) {
      if (global.Initializer is { } initializer) {
        this.Expression(initializer);
        model.Flows.Add(new Flow(FlowKind.Assign, initializer, global));
      }

      this._scope[global.Name] = global;
      // Another name of the variable names it from here on (#3810).
      foreach (var (alias, _) in (aliases ?? new Dictionary<string, Variable>()).Where(alias => alias.Value == global))
        this._scope.TryAdd(alias, global);
    }
  }

  /// <summary>The local, the parameter or else the variable of the module a name names in the current scope.</summary>
  private bool Lookup(string name, out Variable variable) {
    if (this._scope.TryGetValue(name, out variable!))
      return true;

    // The var of a loop the block ran before is what the loop left in it (#3685).
    if (this._ended.TryGetValue(name, out var ended)) {
      variable = ended.Counter;
      return true;
    }

    return !model.IsVar(name) && this.Globals.TryGetValue(name, out variable!);
  }

  /// <summary>The constant of the module a name names that <see cref="Lookup"/> found no variable for.</summary>
  private bool Constant(string name, out ModuleConstant constant) {
    constant = null!;
    return !model.IsVar(name) && constants.TryGetValue(name, out constant!);
  }

  /// <summary>Binds the parameters and the body.</summary>
  public void Bind() {
    // The fields a class declares with a value get it when its constructor starts, before its parameters are seen.
    if (model.Candidate is { Member: MemberKind.Constructor, Class: { } owner })
      foreach (var field in owner.Fields.Where(field => field.Start is not null)) {
        this.Expression(field.Start!);
        model.Flows.Add(new Flow(FlowKind.Assign, field.Start!, field.Variable));
      }

    // A nested function sees the variables of the functions around it, which its own may hide.
    foreach (var (name, outer) in model.Candidate.Scope ?? new Dictionary<string, Variable>()) {
      this._scope[name] = outer;
      this._inherited.Add(name);
    }

    foreach (var parameter in model.Parameters) {
      this._scope[parameter.Name] = parameter;
      this._inherited.Remove(parameter.Name);
    }

    // A computed default is a value the parameter takes, in the scope of the parameters (#2422).
    foreach (var parameter in model.Parameters.Where(parameter => parameter.Computed is not null)) {
      this.Expression(parameter.Computed!);
      model.Flows.Add(new Flow(FlowKind.Assign, parameter.Computed!, parameter));
    }

    // The concise body of an arrow is the value it returns.
    if (model.Candidate.Function.Body is Expression concise) {
      model.Flows.Add(new Flow(FlowKind.Return, concise));
      this.Expression(concise);
      return;
    }

    model.Vars = VarNames.Of(model.Candidate.Function.Body);
    var body = ((FunctionBody)model.Candidate.Function.Body).Body;
    var functions = this.Hoist(body);
    var rest = body.SkipWhile(this.IsPrologue).ToList();
    foreach (var statement in body.Take(body.Count - rest.Count))
      this.Statement(statement);

    // A read in the prologue is the coerced re-assignment itself, which is no use of its own.
    foreach (var parameter in model.Parameters.Where(parameter => parameter.Prologue is not null))
      parameter.Uses.Clear();

    this.Statements(rest);
    this.Bind(functions);
  }

  /// <summary>
  /// The function declarations of a block, each declared as a variable before anything of the block
  /// is read: a declaration is hoisted to the start of its block (ECMA-262 §10.2.11), so that the
  /// block may call it before it stands.
  /// </summary>
  private List<(FunctionDeclaration Function, Variable? Variable)> Hoist(IEnumerable<Statement> statements) {
    var found = new List<(FunctionDeclaration, Variable?)>();
    foreach (var function in statements.OfType<FunctionDeclaration>())
      found.Add((function, function.Id is { } id ? this.Declare(id, false, false) : null));

    return found;
  }

  /// <summary>Binds the hoisted function declarations of a block once the block is read: each sees every variable of the block.</summary>
  private void Bind(List<(FunctionDeclaration Function, Variable? Variable)> functions) {
    foreach (var (function, variable) in functions) {
      var nested = this.Nested(function, function.Id?.Name ?? "function");
      if (variable is not null && nested is not null)
        model.Flows.Add(new Flow(FlowKind.Assign, function, variable));
    }
  }

  /// <summary>The candidate of a function nested in the body, bound with the variables visible here.</summary>
  private Candidate? Nested(IFunction function, string name) {
    if (this.Nest is not { } nest)
      return null;

    var candidate = nest(model, function, name, new Dictionary<string, Variable>(this._scope));
    model.Nested[(Node)function] = candidate;
    return candidate;
  }

  /// <summary>
  /// Whether a statement at the start of the body re-assigns a parameter to itself coerced,
  /// <c>x = x | 0</c> or <c>x = x &gt;&gt;&gt; 0</c>, or computes it with a literal under <c>ToInt32</c>,
  /// <c>x &amp;= 31</c> (#2384): from there on the parameter is that integer, and only <c>ToInt32</c> or
  /// <c>ToUint32</c> of the value it was called with matters.
  /// </summary>
  private bool IsPrologue(Statement statement) {
    var (name, coercion) = statement switch {
      ExpressionStatement {
        Expression: AssignmentExpression {
          Operator: Operator.Assignment, Left: Identifier { Name: var target },
          Right: BinaryExpression { Operator: Operator.BitwiseOr or Operator.UnsignedRightShift, Left: Identifier { Name: var read }, Right: NumericLiteral { Value: 0 } } coerced
        }
      }
        when target == read => (target, (Node)coerced),
      ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.BitwiseAndAssignment or Operator.BitwiseOrAssignment or Operator.BitwiseXorAssignment, Left: Identifier { Name: var target }, Right: NumericLiteral } compound }
        => (target, compound),
      _ => (null, null)
    };
    if (name is null || !this._scope.TryGetValue(name, out var parameter) || parameter.Prologue is not null)
      return false;

    parameter.Prologue = (coercion is BinaryExpression { Operator: Operator.UnsignedRightShift } ? Coercion.Uint32 : Coercion.Int32, coercion!);
    return true;
  }

  private void Block(IEnumerable<Statement> statements) {
    var outer = this._declared;
    this._declared = [];
    var list = statements.ToList();
    var functions = this.Hoist(list);
    this.Statements(list);
    this.Bind(functions);
    this.Leave(outer);
  }

  /// <summary>Reads the statements of a block in their order, up to one behind which nothing runs.</summary>
  private void Statements(List<Statement> statements) {
    for (var index = 0; index < statements.Count; ++index) {
      this.Statement(statements[index]);
      if (!this.Closes(statements[index], statements.Skip(index + 1)))
        continue;

      model.Closing.Add(statements[index]);
      return;
    }
  }

  /// <summary>
  /// Whether what stands behind a statement of a block never runs (#4759): an <c>if</c> that the alternative of a specialisation
  /// decides, whose branch always leaves. A function or a <c>var</c> declared behind it is seen in front of it too, so such a rest is kept.
  /// </summary>
  private bool Closes(Statement statement, IEnumerable<Statement> rest)
    => statement is IfStatement conditional && model.Taken.TryGetValue(conditional, out var decided)
      && (decided ? conditional.Consequent : conditional.Alternate) is { } branch && Lowering.Ends(branch)
      && !rest.Any(behind => Lowering.Contains(behind, node => node is FunctionDeclaration or VariableDeclaration { Kind: VariableDeclarationKind.Var }));

  private void Leave(List<string> outer) {
    // The block that a loop's var outlived ends, and with it every name it has of one (#3685).
    foreach (var (name, _) in this._ended.Where(ended => ended.Value.Around == this._declared).ToList())
      this._ended.Remove(name);

    foreach (var name in this._declared) {
      this._scope.Remove(name);
      if (this._hidden.Remove(name, out var hidden)) {
        this._scope[name] = hidden;
        this._inherited.Add(name);
      }
    }

    // A variable of the function that a declaration of an inner block hid is visible again after the block (#2374).
    if (this._shadows.Remove(this._declared, out var shadowed))
      foreach (var (name, visible) in shadowed)
        this._scope[name] = visible;

    this._declared = outer;
  }

  private void Body(Statement statement) => this.Block(statement is BlockStatement block ? block.Body : [statement]);

  private void Statement(Statement statement) {
    switch (statement) {
      // A method the constructor function gives each instance is a member of the class, which the constructor does not run (#2521).
      case ExpressionStatement when model.Candidate is { Member: MemberKind.Constructor, Class: { } owner } && owner.Defining.Contains(statement):
        break;
      case ExpressionStatement or ForOfStatement when this.KeyLoop(statement):
        break;
      case BlockStatement block:
        this.Block(block.Body);
        break;
      case VariableDeclaration declaration:
        this.Declaration(declaration);
        break;
      case ExpressionStatement { Expression: YieldExpression produced } when model.Candidate.Function.Generator:
        // A yield that stands as a statement produces the next value of the generator (#1327).
        if (produced.Argument is not null) {
          this.Expression(produced.Argument);
          model.Flows.Add(new Flow(FlowKind.Yield, produced.Argument, Index: produced.Delegate ? 1 : 0));
        }

        break;
      case ExpressionStatement expression:
        this.Expression(expression.Expression);
        break;
      case IfStatement conditional:
        this.Test(conditional.Test);
        // The branch a specialisation's test of its own parameter rules out is not seen: it never runs, and is not lowered (#2744).
        var taken = this.Taken(conditional.Test);
        if (taken is { } decided)
          model.Taken[conditional] = decided;
        if (taken != false)
          this.Guarded(conditional.Test, true, conditional.Consequent);
        if (conditional.Alternate is not null && taken != true)
          this.Guarded(conditional.Test, false, conditional.Alternate);

        break;
      case WhileStatement loop:
        this.Test(loop.Test);
        this.Body(loop.Body);
        break;
      case DoWhileStatement loop:
        this.Body(loop.Body);
        this.Test(loop.Test);
        break;
      case ForStatement loop:
        var outer = this._declared;
        this._declared = [];
        if (loop.Init is VariableDeclaration declared)
          this.Declaration(declared);
        else if (loop.Init is not null)
          this.Expression(loop.Init);

        if (loop.Test is not null)
          this.Test(loop.Test);

        this.Body(loop.Body);
        if (loop.Update is not null)
          this.Expression(loop.Update);

        if (this.Counter(loop) is var (update, counter))
          model.Counters[update] = counter;

        this.Leave(outer);
        if (model.Vars.Outlive(loop))
          foreach (var id in ((VariableDeclaration)loop.Init!).Declarations.Select(declarator => (Identifier)declarator.Id))
            if (model.Bindings.GetValueOrDefault(id) is Variable ended && this._ended.TryAdd(id.Name, (ended, outer)))
              ended.Outlives = true;

        break;
      case SwitchStatement choice:
        this.Expression(choice.Discriminant);
        foreach (var section in choice.Cases) {
          if (section.Test is not null)
            this.Expression(section.Test);

          this.Block(section.Consequent);
        }

        break;
      case ForOfStatement loop:
        this.ForOf(loop);
        break;
      case ReturnStatement { Argument: null } when model.Candidate.Function.Generator:
        // return; ends a generator, which returns no value of its own.
        break;
      case ReturnStatement result:
        model.Flows.Add(new Flow(FlowKind.Return, result));
        if (result.Argument is not null)
          this.Expression(result.Argument);

        break;
      case ThrowStatement thrown:
        this.Expression(thrown.Argument);
        break;
      case TryStatement attempt:
        this.Try(attempt);
        break;
      case LabeledStatement labelled:
        // A label binds nothing: the statement it names is bound as it stands (#229).
        this.Statement(labelled.Body);
        break;
    }
  }

  /// <summary>
  /// A try: its blocks, and the binding of its catch, which holds an exception - an object of
  /// <c>Error</c> (<see cref="ErrorLibrary"/>) - and lives until the catch block ends.
  /// </summary>
  private void Try(TryStatement attempt) {
    this.Block(attempt.Block.Body);
    if (attempt.Handler is { } handler) {
      var outer = this._declared;
      this._declared = [];
      if (handler.Param is Identifier caught) {
        if (this._scope.ContainsKey(caught.Name) || this._ended.ContainsKey(caught.Name)) {
          model.Refused[caught] = $"a second declaration of {caught.Name}";
        } else if (this.Classes.Values.FirstOrDefault(type => type.Ir == Polypiler.Core.IR.IrExceptionClass.Exception) is { } error) {
          var variable = new Variable(caught.Name, caught, false) { Type = JsType.Object(error) };
          model.Locals.Add(variable);
          model.Bindings[caught] = variable;
          this._scope[caught.Name] = variable;
          this._declared.Add(caught.Name);
        }
      }

      foreach (var statement in handler.Body.Body)
        this.Statement(statement);

      this.Leave(outer);
    }

    if (attempt.Finalizer is { } finalizer)
      this.Block(finalizer.Body);
  }

  private void Declaration(VariableDeclaration declaration) {
    foreach (var declarator in declaration.Declarations) {
      // The initializer is read before the name exists, as the lowering reads it.
      if (declarator.Init is not null)
        this.Expression(declarator.Init);

      switch (declarator.Id) {
        case Identifier id when declaration.Kind == VariableDeclarationKind.Var && !this._scope.ContainsKey(id.Name) && this._ended.TryGetValue(id.Name, out var same):
          // Another var of the name is the variable the loop before left, which takes the value (#3685).
          model.Bindings[id] = same.Counter;
          model.Redeclared.Add(id);
          if (declarator.Init is not null)
            model.Flows.Add(new Flow(FlowKind.Assign, declarator.Init, same.Counter));

          break;
        case Identifier id when this.Declare(id, declaration, declarator.Init) is { } variable && declarator.Init is not null:
          model.Flows.Add(new Flow(FlowKind.Assign, declarator.Init, variable));
          // The one object a const made by new holds is what properties copied into it extend (#1388).
          if (variable.IsConstant && declarator.Init is NewExpression creation)
            variable.Creation = creation;

          break;
        case ObjectPattern pattern when declarator.Init is not null:
          // const { x, y } = p declares x and y, each with the value of its key; anything else in the pattern the lowering refuses.
          foreach (var property in pattern.Properties)
            if (TypeInference.Plain(property) is { Value: Identifier id } && this.Declare(id, declaration, declarator.Init) is { } part)
              model.Flows.Add(new Flow(FlowKind.Field, property, part, Source: declarator.Init));

          break;
        case ArrayPattern pattern when declarator.Init is not null:
          // const [a, , b] = s declares a and b, each with the element at its place; anything else in the pattern the lowering refuses (#2524).
          for (var at = 0; at < pattern.Elements.Count; ++at)
            if (pattern.Elements[at] is Identifier name && this.Declare(name, declaration, declarator.Init) is { } element)
              this.Element(name, declarator.Init, at, element);

          break;
      }
    }
  }

  /// <summary>
  /// The read of the element at a place of an array destructuring (#2524): <c>s[at]</c>, made up for the name the pattern
  /// has there, whose value it gives that name's variable.
  /// </summary>
  private void Element(Identifier name, Expression source, int at, Variable target) {
    var place = new NumericLiteral(at, at.ToString(System.Globalization.CultureInfo.InvariantCulture)) { Range = name.Range, Location = name.Location };
    var read = new MemberExpression(source, place, true, false) { Range = name.Range, Location = name.Location };
    model.Elements[name] = read;
    if (source is Identifier array && model.Bindings.GetValueOrDefault(array) is Variable used)
      used.UsedAsArray ??= read;

    model.Flows.Add(new Flow(FlowKind.Assign, read, target));
  }

  /// <summary>Declares a local, or records that the scoping rules refuse a second declaration of its name.</summary>
  private Variable? Declare(Identifier id, VariableDeclaration declaration, Node? initializer) {
    var variable = this.Declare(id, declaration.Kind == VariableDeclarationKind.Const, initializer is null, declaration.Kind != VariableDeclarationKind.Var);
    // The type a /** @type {T} */ before a declaration of one name states (#1416).
    if (variable is not null && declaration.Declarations.Count == 1 && this.Documentation(declaration) is { } comment)
      variable.Spelling = JsDoc.TypeSpelling(comment);

    return variable;
  }

  /// <summary>The <c>/** … */</c> comment that ends right before a node, with nothing but white space between the two, or <see langword="null"/>.</summary>
  private string? Documentation(Node node) => DocumentationOf(source, node);

  /// <summary>The <c>/** … */</c> comment in a source that ends right before a node, with nothing but white space between the two, or <see langword="null"/>.</summary>
  internal static string? DocumentationOf(string source, Node node) {
    var before = source[..node.Start].TrimEnd();
    var open = before.LastIndexOf("/**", System.StringComparison.Ordinal);
    return before.EndsWith("*/", System.StringComparison.Ordinal) && open >= 0 && before.IndexOf("*/", open + 3, System.StringComparison.Ordinal) == before.Length - 2
      ? before[open..] : null;
  }

  /// <summary>
  /// Declares a local, or records that the scoping rules refuse a second declaration of its name. A
  /// variable of a function around a nested one is hidden until the block of the declaration ends.
  /// </summary>
  private Variable? Declare(Identifier id, bool constant, bool uninitialized, bool blockScoped = false) {
    var shadow = 0;
    if (this._scope.TryGetValue(id.Name, out var visible)) {
      if (this._inherited.Remove(id.Name)) {
        this._hidden[id.Name] = visible;
      } else if (this._declared.Contains(id.Name) || !blockScoped) {
        model.Refused[id] = $"a second declaration of {id.Name}";
        return null;
      } else {
        // A let or const of an inner block hides a variable or a parameter of the function until the block ends (#2374).
        if (!this._shadows.TryGetValue(this._declared, out var shadowed))
          this._shadows[this._declared] = shadowed = [];

        shadowed.Add((id.Name, visible));
        shadow = ++this._shadowCount;
      }
    } else if (this._ended.ContainsKey(id.Name)) {
      // The variable a loop left is declared in front of that loop: only a let or const of an inner block is one beside it (#3685).
      if (!blockScoped) {
        model.Refused[id] = $"a second declaration of {id.Name}";
        return null;
      }

      shadow = ++this._shadowCount;
    }

    var variable = new Variable(id.Name, id, false) {
      IsConstant = constant,
      IsUninitialized = uninitialized,
      Shadow = shadow
    };
    model.Locals.Add(variable);
    model.Bindings[id] = variable;
    this._scope[id.Name] = variable;
    this._declared.Add(id.Name);
    return variable;
  }

  /// <summary>Reads the test of a statement, noting a variable that stands alone there.</summary>
  private void Test(Expression test) {
    if (test is Identifier tested)
      model.Tests.Add(tested);

    this.Expression(test);
  }

  /// <summary>Reads an expression. <paramref name="coercion"/> is what the place it stands in applies to its value.</summary>
  private void Expression(Node node, Coercion coercion = Coercion.None, Node? parent = null) {
    switch (node) {
      case Identifier identifier:
        this.Read(identifier, coercion, parent ?? identifier);
        break;
      case ArrowFunctionExpression or FunctionExpression:
        // A nested function: its body is bound as a function of its own, which sees the variables here.
        this.Nested((IFunction)node, parent is VariableDeclarator { Id: Identifier named } ? named.Name : "lambda");
        break;
      case IFunction or ClassExpression:
        // Nothing of the subset; what stands inside belongs to another scope.
        break;
      case ObjectExpression literal:
        // The values of an object literal are read where the literal stands; what else it holds the lowering refuses.
        foreach (var property in literal.Properties)
          if (TypeInference.Plain(property) is { } entry)
            this.Expression(entry.Value);

        break;
      case AssignmentExpression assignment:
        this.Assignment(assignment);
        break;
      case UpdateExpression { Argument: MemberExpression stepping } step when this.StaticField(stepping) is { } field:
        model.Bindings[stepping] = field;
        field.Uses.Add((Coercion.None, step));
        model.Flows.Add(new Flow(FlowKind.Step, step, field));
        break;
      case UpdateExpression { Argument: MemberExpression { Computed: false } property } step when KeyOf(property) is not null:
        this.Expression(property);
        model.Flows.Add(new Flow(FlowKind.FieldStep, step, Source: property.Object));
        break;
      case NewExpression creation when this.ClassNamed(creation.Callee) is { } created:
        foreach (var argument in creation.Arguments)
          this.Expression(argument);

        model.Made.Add(created);

        if (created.Initial is { } constructor) {
          if (!model.Callees.Contains(constructor))
            model.Callees.Add(constructor);

          for (var index = 0; index < creation.Arguments.Count; ++index)
            model.Flows.Add(new Flow(FlowKind.Argument, creation.Arguments[index], null, constructor, index));

          this.Omitted(model, creation, creation.Arguments.Count, constructor);
        }

        break;
      case MemberExpression member when this.StaticField(member) is { } field:
        model.Bindings[member] = field;
        field.Uses.Add((coercion, parent ?? member));
        break;
      case UpdateExpression step:
        if (step.Argument is Identifier stepped) {
          this.Read(stepped, Coercion.None, step);
          if (model.Bindings.GetValueOrDefault(stepped) is Variable variable)
            model.Flows.Add(new Flow(FlowKind.Step, step, variable));
        } else {
          this.Expression(step.Argument);
          if (this.Holder(step.Argument) is { } holder)
            model.Flows.Add(new Flow(FlowKind.StepElement, step, holder));
          else if (step.Argument is MemberExpression { Computed: true, Object: MemberExpression held } && KeyOf(held) is not null)
            model.Flows.Add(new Flow(FlowKind.FieldStepElement, step, Source: held));
        }

        break;
      case UnaryExpression { Operator: Operator.Delete, Argument: MemberExpression removed } deleted when DeletedKey(removed) is not null:
        this.Expression(removed.Object);
        model.Flows.Add(new Flow(FlowKind.Delete, deleted, Source: removed.Object));
        break;
      case UnaryExpression { Operator: Operator.BitwiseNot } complement:
        this.Expression(complement.Argument, Coercion.Int32, complement);
        break;
      case ConditionalExpression choice:
        this.Expression(choice.Test);
        // As with an if, the branch the alternative of a specialisation rules out never runs (#4759).
        var runs = this.Taken(choice.Test);
        if (runs is { } decided)
          model.Taken[choice] = decided;
        if (runs != false)
          this.Expression(choice.Consequent);
        if (runs != true)
          this.Expression(choice.Alternate);

        break;
      case LogicalExpression { Operator: Operator.NullishCoalescing, Left: Identifier coalesced } logical:
        this.Expression(coalesced);
        if (model.Bindings.GetValueOrDefault(coalesced) is Variable read)
          read.ComparedWithNull = true;

        this.Expression(logical.Right);
        break;
      case LogicalExpression logical:
        this.Expression(logical.Left);
        this.Expression(logical.Right);
        break;
      case BinaryExpression { Operator: Operator.InstanceOf } test when this.ClassNamed(test.Right) is not null:
        this.Expression(test.Left);
        break;
      case BinaryExpression { Operator: Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality } compared
          when IsAbsentLiteral(compared.Left) || IsAbsentLiteral(compared.Right):
        this.Expression(compared.Left, Coercion.None, compared);
        this.Expression(compared.Right, Coercion.None, compared);
        if ((IsAbsentLiteral(compared.Left) ? compared.Right : compared.Left) is Identifier tested && model.Bindings.GetValueOrDefault(tested) is Variable testedVariable) {
          var absent = IsAbsentLiteral(compared.Left) ? compared.Left : compared.Right;
          var loose = compared.Operator is Operator.Equality or Operator.Inequality;
          testedVariable.ComparedWithNull |= loose || absent is NullLiteral;
          testedVariable.ComparedWithUndefined |= loose || absent is not NullLiteral;
          testedVariable.ComparedWithAbsent = true;
        }
        break;
      case BinaryExpression binary:
        // The operands of a sum or a difference under ToInt32 or ToUint32 matter only modulo 2^32 (#2384).
        var (left, right) = binary.Operator is Operator.Addition or Operator.Subtraction && coercion is Coercion.Int32 or Coercion.Uint32 or Coercion.Modulo32 or Coercion.ModuloU32
          ? (TypeInference.Modulo(coercion), TypeInference.Modulo(coercion))
          : Operands(binary.Operator);
        this.Expression(binary.Left, left, binary);
        this.Expression(binary.Right, right, binary);
        break;
      case MemberExpression { Computed: false } held when !ReferenceEquals(held, this._callee) && this.Callee(held) is { IsProperty: true } property:
        // A function of an object of functions named where no call is: the function as a value (#1408).
        model.FunctionValues[held] = property;
        if (!model.Callees.Contains(property))
          model.Callees.Add(property);

        break;
      case MemberExpression member:
        this.Expression(member.Object);
        // An element or the length is taken; the name of the property is read from the source, whatever kind of name it is.
        // A method with a callback is one of an array as well (#1329), and so is one that grows or shrinks it in place (#2934).
        if (member.Object is Identifier array && model.Bindings.GetValueOrDefault(array) is Variable used && !(member.Computed && this.IsKey(member.Property))
            && (member.Computed || source[member.Property.Start..member.Property.End] == "length"
              || (member.Property is Identifier { Name: var method } && (TypeInference.IsCallbackMethod(method) || method is "push" or "pop" or "shift" or "unshift" or "splice"))))
          used.UsedAsArray ??= member;

        if (member.Computed)
          this.Expression(member.Property);

        break;
      case CallExpression call when Inheritance.Of(call, model.Candidate.Class, this.ClassNamed) is { } inherited:
        if (inherited.Receiver is { } receiver)
          this.Expression(receiver);
        foreach (var argument in inherited.Arguments)
          this.Expression(argument);

        if (inherited.Member is { } reached) {
          if (!model.Callees.Contains(reached))
            model.Callees.Add(reached);

          for (var index = 0; index < inherited.Arguments.Count; ++index)
            model.Flows.Add(new Flow(FlowKind.Argument, inherited.Arguments[index], null, reached, index));

          this.Omitted(model, call, inherited.Arguments.Count, reached);
        }

        break;
      case CallExpression call:
        this.Call(call);
        break;
      default:
        foreach (var child in node.ChildNodes)
          this.Expression(child);

        break;
    }
  }

  /// <summary>Whether an expression is an absent value as the source spells it: <c>null</c>, <c>undefined</c> - unless a variable of that name hides it - or <c>void 0</c>.</summary>
  public bool IsAbsentLiteral(Node node) => node switch {
    NullLiteral => true,
    Identifier { Name: "undefined" } identifier => !this.Lookup("undefined", out _) && !constants.ContainsKey(identifier.Name),
    UnaryExpression { Operator: Operator.Void, Argument: Literal } => true,
    _ => false
  };

  /// <summary>The coercions a binary operator applies to its two operands.</summary>
  public static (Coercion Left, Coercion Right) Operands(Operator op) => op switch {
    Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd or Operator.LeftShift or Operator.RightShift => (Coercion.Int32, Coercion.Int32),
    Operator.UnsignedRightShift => (Coercion.Uint32, Coercion.Int32),
    _ => (Coercion.None, Coercion.None)
  };

  private void Read(Identifier identifier, Coercion coercion, Node use) {
    if (this.Lookup(identifier.Name, out var variable)) {
      model.Bindings[identifier] = variable;
      variable.Uses.Add((coercion, use));
    } else if (model.IsVar(identifier.Name)) {
      // Nothing of the file is what the name means: the lowering refuses it by its spelling.
      return;
    } else if (constants.TryGetValue(identifier.Name, out var constant)) {
      model.Bindings[identifier] = constant;
    } else if (!ReferenceEquals(identifier, this._callee) && candidates.Find(candidate => candidate is { IsProperty: false, Class: null } && candidate.Name == identifier.Name) is { } function) {
      // A function of the file named where no call is: the function as a value.
      model.FunctionValues[identifier] = function;
      if (!model.Callees.Contains(function))
        model.Callees.Add(function);
    } else if (this.Enums.TryGetValue(identifier.Name, out var named)) {
      model.Bindings[identifier] = named;
    }
  }

  /// <summary>Whether an expression is an assignment whose value is <c>null</c>, itself or at the end of a chain (#3711).</summary>
  public static bool AssignsNull(Node node)
    => node is AssignmentExpression { Operator: Operator.Assignment, Right: var value } && (value is NullLiteral || AssignsNull(value));

  private void Assignment(AssignmentExpression assignment) {
    var op = Compound(assignment.Operator);
    if (assignment.Operator == Operator.Assignment && AssignsNull(assignment.Right))
      model.NullLinks.Add(assignment.Right);

    switch (assignment.Left) {
      case Identifier target:
        if (this.Lookup(target.Name, out var variable)) {
          model.Bindings[target] = variable;
          if (op is { } compound) {
            variable.Uses.Add((Operands(compound).Left, assignment));
            model.Flows.Add(new Flow(FlowKind.Compound, assignment, variable));
          } else {
            model.Flows.Add(new Flow(FlowKind.Assign, assignment.Right, variable));
          }
        } else if (this.Constant(target.Name, out var constant)) {
          model.Bindings[target] = constant;
        }

        this.Expression(assignment.Right, op is { } applied ? Operands(applied).Right : Coercion.None, assignment);
        break;
      case ArrayPattern pattern when op is null:
        // [a, b] = s assigns a and b, each the element at its place, once s is read (#2524).
        this.Expression(assignment.Right);
        for (var at = 0; at < pattern.Elements.Count; ++at) {
          if (pattern.Elements[at] is not Identifier part)
            continue;

          if (this.Lookup(part.Name, out var assigned)) {
            model.Bindings[part] = assigned;
            this.Element(part, assignment.Right, at, assigned);
          } else if (this.Constant(part.Name, out var fixedValue)) {
            model.Bindings[part] = fixedValue;
          }
        }

        break;
      case MemberExpression element when this.StaticField(element) is { } field:
        model.Bindings[element] = field;
        if (op is { } combined) {
          field.Uses.Add((Operands(combined).Left, assignment));
          model.Flows.Add(new Flow(FlowKind.Compound, assignment, field));
        } else {
          model.Flows.Add(new Flow(FlowKind.Assign, assignment.Right, field));
        }

        this.Expression(assignment.Right);
        break;
      case MemberExpression { Computed: false, Object: Identifier truncated, Property: Identifier { Name: "length" } } length
          when this.Lookup(truncated.Name, out var resized):
        this.Expression(length);
        this.Expression(assignment.Right);
        model.Flows.Add(new Flow(FlowKind.Grow, assignment, resized));
        break;
      case MemberExpression { Computed: false, Object: MemberExpression truncatedField, Property: Identifier { Name: "length" } } fieldLength when KeyOf(truncatedField) is not null:
        this.Expression(fieldLength);
        this.Expression(assignment.Right);
        model.Flows.Add(new Flow(FlowKind.FieldGrow, assignment, Source: truncatedField));
        break;
      case MemberExpression { Computed: false } element when KeyOf(element) is not null:
        this.Expression(element);
        this.Expression(assignment.Right);
        model.Flows.Add(new Flow(FlowKind.FieldStore, assignment, Source: element.Object));
        break;
      case MemberExpression { Computed: true } keyed when this.IsKey(keyed.Property):
        // A store at the key of a key loop is the store into the field of that name, which the lowering checks (#1373).
        this.Expression(keyed);
        this.Expression(assignment.Right);
        if (keyed.Object is Identifier { Name: var stored } && this.Lookup(stored, out var copiedInto) && ((Identifier)keyed.Property).Name is var name
            && this._scope.TryGetValue(name, out var key) && key.KeysOf is { } source)
          model.Flows.Add(new Flow(FlowKind.KeyedStore, assignment, copiedInto, Source: source));

        break;
      case MemberExpression element:
        this.Expression(element);
        this.Expression(assignment.Right);
        if (this.Holder(element) is { } holder) {
          model.Flows.Add(new Flow(FlowKind.Store, assignment, holder));
          // A write at a[a.length] appends.
          if (element is { Object: Identifier { Name: var appended }, Property: MemberExpression { Computed: false, Object: Identifier { Name: var measured }, Property: Identifier { Name: "length" } } }
              && appended == measured)
            model.Flows.Add(new Flow(FlowKind.Grow, assignment, holder));
        } else if (element is { Computed: true, Object: MemberExpression { Computed: false } field } && KeyOf(field) is not null) {
          model.Flows.Add(new Flow(FlowKind.FieldElement, assignment, Source: field));
        } else if (element is { Computed: true, Object: MemberExpression { Computed: true, Object: Identifier rows } } && model.Bindings.GetValueOrDefault(rows) is Variable) {
          // A write into a row of a variable's rows may grow the row (#2513).
          model.Flows.Add(new Flow(FlowKind.ElementGrow, assignment, Source: rows));
        }

        break;
      default:
        this.Expression(assignment.Right);
        break;
    }
  }

  /// <summary>The variable that holds the array an element expression names, or <see langword="null"/>.</summary>
  private Variable? Holder(Node element)
    => element is MemberExpression { Computed: true, Object: Identifier array } ? model.Bindings.GetValueOrDefault(array) as Variable : null;

  /// <summary>The binary operator of a compound assignment; <see langword="null"/> for <c>=</c> and for what the subset does not have.</summary>
  public static Operator? Compound(Operator assignment) => assignment switch {
    Operator.AdditionAssignment => Operator.Addition,
    Operator.SubtractionAssignment => Operator.Subtraction,
    Operator.MultiplicationAssignment => Operator.Multiplication,
    Operator.DivisionAssignment => Operator.Division,
    Operator.RemainderAssignment => Operator.Remainder,
    Operator.BitwiseAndAssignment => Operator.BitwiseAnd,
    Operator.BitwiseOrAssignment => Operator.BitwiseOr,
    Operator.BitwiseXorAssignment => Operator.BitwiseXor,
    Operator.LeftShiftAssignment => Operator.LeftShift,
    Operator.RightShiftAssignment => Operator.RightShift,
    Operator.UnsignedRightShiftAssignment => Operator.UnsignedRightShift,
    Operator.ExponentiationAssignment => Operator.Exponentiation,
    _ => null
  };

  /// <summary>
  /// A <c>for…of</c>: the iterable is read, then the variable declared, whose values are the code
  /// points of a string; a variable iterated over is used as a string.
  /// </summary>
  private void ForOf(ForOfStatement loop) {
    this.Expression(loop.Right);
    if (loop.Right is Identifier iterated && model.Bindings.GetValueOrDefault(iterated) is Variable used)
      used.UsedAsString ??= loop;

    var outer = this._declared;
    this._declared = [];
    if (loop.Left is VariableDeclaration { Declarations: [{ Id: Identifier id }] } declaration && this.Declare(id, declaration, loop) is { } variable)
      model.Flows.Add(new Flow(FlowKind.Assign, loop, variable));

    // for (const [k, v] of m): the key and the value of every entry of a Map (#1328).
    if (loop.Left is VariableDeclaration { Declarations: [{ Id: ArrayPattern { Elements: [Identifier key, Identifier value] } }] } entries) {
      if (this.Declare(key, entries, loop) is { } keyVariable)
        model.Flows.Add(new Flow(FlowKind.Entry, loop, keyVariable, Index: 0));

      if (this.Declare(value, entries, loop) is { } valueVariable)
        model.Flows.Add(new Flow(FlowKind.Entry, loop, valueVariable, Index: 1));
    }

    this.Body(loop.Body);
    this.Leave(outer);
  }

  /// <summary>The methods only a string has among the values of the subset; calling one on a variable uses it as a string.</summary>
  public static readonly IReadOnlySet<string> StringMethods = new HashSet<string>(System.StringComparer.Ordinal) {
    "charCodeAt", "charAt", "codePointAt", "substring", "startsWith", "endsWith", "trim", "trimStart", "trimEnd",
    "padStart", "padEnd", "repeat", "replace", "replaceAll", "split", "localeCompare", "toUpperCase", "toLowerCase", "normalize"
  };

  private void Call(CallExpression call) {
    if (call.Callee is MemberExpression { Computed: false, Object: Identifier receiver, Property: Identifier { Name: var name } } access
        && StringMethods.Contains(name) && this._scope.TryGetValue(receiver.Name, out var text))
      text.UsedAsString ??= access;

    // Array.isArray(x) is what a function that requires an Array of x asks (#1374).
    if (call.Callee is MemberExpression { Computed: false, Object: Identifier { Name: "Array" } holder, Property: Identifier { Name: "isArray" } } && !this._scope.ContainsKey(holder.Name)
        && call.Arguments is [Identifier tested] && this._scope.TryGetValue(tested.Name, out var array))
      array.TestedAsArray ??= call;

    // So is x.concat(…): an Array has the method, no typed array has it (#2657).
    if (call.Callee is MemberExpression { Computed: false, Object: Identifier joined, Property: Identifier { Name: "concat" } } && this._scope.TryGetValue(joined.Name, out var head))
      head.TestedAsArray ??= call;

    // Number(s), parseFloat(s) and parseInt(s) parse their first argument, which is text (#1315).
    if (call.Callee is Identifier { Name: "Number" or "parseFloat" or "parseInt" } parser && !this._scope.ContainsKey(parser.Name) && this.Callee(parser) is null
        && call.Arguments is [Identifier argument, ..] && this._scope.TryGetValue(argument.Name, out var parsed))
      parsed.UsedAsString ??= call;

    this._callee = call.Callee;
    this.Expression(call.Callee);
    this._callee = null;
    // push, pop, shift, unshift and splice change the length of the array a variable holds, which makes it a list (#1328, #2488); the
    // searches of the IR are those of lists, so indexOf and includes make a list of a JavaScript Array as well.
    if (call.Callee is MemberExpression { Computed: false, Object: Identifier grown, Property: Identifier { Name: "push" or "pop" or "shift" or "unshift" or "splice" or "indexOf" or "includes" or "set" or "add" } }
        && model.Bindings.GetValueOrDefault(grown) is Variable list)
      model.Flows.Add(new Flow(FlowKind.Grow, call, list));

    // fill stores its value into every element of the Array a variable holds, so the elements take it as a store does (#2500); a method
    // of that name of an object is no such store, which only the types tell.
    if (call is { Callee: MemberExpression { Computed: false, Object: Identifier filled, Property: Identifier { Name: "fill" } }, Arguments.Count: > 0 }
        && model.Bindings.GetValueOrDefault(filled) is Variable filledArray)
      model.Flows.Add(new Flow(FlowKind.Fill, call, filledArray));

    // So does one of the Array a field holds, whose class only the types say (#4957).
    if (call is { Callee: MemberExpression { Computed: false, Object: MemberExpression { Computed: false } filledField, Property: Identifier { Name: "fill" } }, Arguments.Count: > 0 }
        && KeyOf(filledField) is not null)
      model.Flows.Add(new Flow(FlowKind.FieldFill, call, Source: filledField));

    // And one of an array an element of a variable or a field holds: the arrays it holds hold the value (#4957).
    if (call is { Callee: MemberExpression { Computed: false, Object: MemberExpression { Computed: true, Object: var filledHolder }, Property: Identifier { Name: "fill" } }, Arguments.Count: > 0 }
        && (filledHolder is Identifier filledRows && model.Bindings.GetValueOrDefault(filledRows) is Variable || filledHolder is MemberExpression { Computed: false } filledRowsField && KeyOf(filledRowsField) is not null))
      model.Flows.Add(new Flow(FlowKind.ElementFill, call, Source: filledHolder));

    // The same through a field, of this object or another, whose class only the types say (#1365).
    if (call.Callee is MemberExpression { Computed: false, Object: MemberExpression field, Property: Identifier { Name: "push" or "pop" or "shift" or "unshift" or "splice" or "indexOf" or "includes" or "set" or "add" } }
        && KeyOf(field) is not null)
      model.Flows.Add(new Flow(FlowKind.FieldGrow, call, Source: field));

    // The same of an array an element of a variable or a field holds: the arrays it holds are lists (#2532).
    if (call.Callee is MemberExpression { Computed: false, Object: MemberExpression { Computed: true, Object: var grownHolder }, Property: Identifier { Name: "push" or "pop" or "shift" or "unshift" or "splice" or "indexOf" or "includes" } }
        && (grownHolder is Identifier rows && model.Bindings.GetValueOrDefault(rows) is Variable || grownHolder is MemberExpression rowsField && KeyOf(rowsField) is not null))
      model.Flows.Add(new Flow(FlowKind.ElementGrow, call, Source: grownHolder));

    // a.push.apply(a, b) pushes the elements of b, as a.push(...b) does.
    if (PushApply(call) is { Receiver: var pushedOnto }) {
      if (pushedOnto is Identifier applied && model.Bindings.GetValueOrDefault(applied) is Variable appliedList)
        model.Flows.Add(new Flow(FlowKind.Grow, call, appliedList));
      else if (pushedOnto is MemberExpression appliedField && KeyOf(appliedField) is not null)
        model.Flows.Add(new Flow(FlowKind.FieldGrow, call, Source: appliedField));
    }

    // A method no Number has, called of a variable, says it is no Number (#2617).
    if (call.Callee is MemberExpression { Computed: false, Object: Identifier methodOwner, Property: Identifier { Name: not ("toString" or "toFixed" or "toPrecision" or "toExponential" or "toLocaleString" or "valueOf") } }
        && model.Bindings.GetValueOrDefault(methodOwner) is Variable called)
      called.CalledAsObject ??= call;

    var builtin = this.Builtin(call);
    for (var index = 0; index < call.Arguments.Count; ++index) {
      var coercion = builtin switch {
        "Math.imul" => Coercion.Int32,
        "Math.clz32" => Coercion.Uint32,
        // The value a DataView stores is converted as the method says: ToInt32 or ToUint32, then cut, or modulo 2^64; a number stays one.
        null when index == 1 && call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: var method } }
          && method.StartsWith("set", System.StringComparison.Ordinal) && JavaScriptIntegerApi.ViewType(method) is { } stored
          => stored.IsFloat ? Coercion.None : stored.IsLong ? (stored.IsSigned ? Coercion.Int64 : Coercion.Uint64) : stored.IsSigned ? Coercion.Int32 : Coercion.Uint32,
        _ => Coercion.None
      };
      this.Expression(call.Arguments[index], coercion, call);
    }

    // A method called on an object is one of the class of the object, which only the types say.
    if (builtin is null && this.Callee(call.Callee) is null && call.Callee is MemberExpression { Computed: false } invoked && KeyOf(invoked) is not null
        && this.ClassNamed(invoked.Object) is null) {
      for (var index = 0; index < call.Arguments.Count; ++index)
        model.Flows.Add(new Flow(FlowKind.MethodArgument, call.Arguments[index], null, null, index, call));

      // The parameters past the arguments are undefined, as those of a call of a function are (#2495, #2521).
      model.Flows.Add(new Flow(FlowKind.MethodArgument, call, null, null, call.Arguments.Count, call) { Missing = true });
    }

    // The callback of Array.from({ length: n }, f) takes the element and the index, which only the types say (#2392).
    if (builtin == "Array.from" && call.Arguments.Count == 2)
      model.Flows.Add(new Flow(FlowKind.MethodArgument, call.Arguments[1], null, null, 1, call));

    // A call of anything else that is no method is a call of a function value, whose functions the types say;
    // so is a call of a field that holds one, this._f(x), which only the types tell from a method (#1408).
    if (builtin is null && this.Callee(call.Callee) is null)
      model.Flows.Add(new Flow(FlowKind.Invoke, call));

    if (builtin is not null || this.Callee(call.Callee) is not { } callee)
      return;

    if (!model.Callees.Contains(callee))
      model.Callees.Add(callee);

    // An Array spread as the last argument gives its elements to the parameters from its place on (#2507).
    var spread = call.Arguments is [.., SpreadElement last] ? last : null;
    var positional = spread is null ? call.Arguments.Count : call.Arguments.Count - 1;
    for (var index = 0; index < positional; ++index)
      model.Flows.Add(new Flow(FlowKind.Argument, call.Arguments[index], null, callee, index, call));

    if (spread is not null) {
      for (var index = positional; index < callee.Function.Params.Count; ++index)
        model.Flows.Add(new Flow(FlowKind.Argument, spread, null, callee, index, call));

      return;
    }

    this.Omitted(model, call, call.Arguments.Count, callee, call);
  }

  /// <summary>
  /// The parameters past the arguments a call, a <c>new</c> or a <c>super</c> call gives: each is undefined, unless it has a literal
  /// default; a computed one replaces undefined in the function (#2422, #2495).
  /// </summary>
  private void Omitted(FunctionModel model, Node call, int given, Candidate callee, Node? source = null) {
    for (var index = given; index < callee.Function.Params.Count; ++index)
      if (callee.Function.Params[index] is not AssignmentPattern { Right: var value } || !TypeInference.IsLiteral(value))
        model.Flows.Add(new Flow(FlowKind.Argument, call, null, callee, index, source) { Missing = true });
  }

  /// <summary>
  /// The counter of a <c>for (let i = s; i &lt; b; i++)</c> - also <c>&lt;=</c>, <c>++i</c>, and <c>&gt;</c> or
  /// <c>&gt;=</c> with <c>i--</c> or <c>--i</c>, and <c>i += c</c> or <c>i -= c</c> by a positive integer literal (#3196) - whose
  /// variable nothing in the function writes but its declaration and the update, nested functions included (#2398);
  /// <see langword="null"/> for any other loop.
  /// </summary>
  private (Expression Update, LoopCounter Counter)? Counter(ForStatement loop) {
    if (loop is not {
      Init: VariableDeclaration { Declarations: [{ Id: Identifier declared, Init: { } start } declaration] } init,
      Test: BinaryExpression { Operator: Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual, Left: Identifier tested, Right: var bound } test,
      Update: { } update
    })
      return null;

    Identifier stepped;
    bool up;
    var by = 1L;
    if (update is UpdateExpression { Argument: Identifier incremented } stepping) {
      (stepped, up) = (incremented, stepping.Operator == Operator.Increment);
    } else if (update is AssignmentExpression { Operator: Operator.AdditionAssignment or Operator.SubtractionAssignment, Left: Identifier added, Right: NumericLiteral { Value: var amount } } compound
        && amount >= 1 && amount <= int.MaxValue && amount == Math.Floor(amount)) {
      (stepped, up, by) = (added, compound.Operator == Operator.AdditionAssignment, (long)amount);
    } else {
      return null;
    }

    if (up != test.Operator is Operator.LessThan or Operator.LessThanOrEqual)
      return null;

    var bindings = model.Bindings;
    if (bindings.GetValueOrDefault(declared) is not Variable counter || bindings.GetValueOrDefault(tested) != counter || bindings.GetValueOrDefault(stepped) != counter)
      return null;

    // A pattern counts as a write of every name in it, and a nested function as part of the body.
    bool Writes(Node target) => target is Identifier { Name: var name } ? name == declared.Name
      : target is not MemberExpression && target.ChildNodes.Any(Writes);
    bool Written(Node node) => (node != update && node switch {
      AssignmentExpression assignment => Writes(assignment.Left),
      UpdateExpression step => Writes(step.Argument),
      ForInStatement each => Writes(each.Left),
      ForOfStatement each => Writes(each.Left),
      VariableDeclarator other => other != declaration && other.Init is not null && Writes(other.Id),
      _ => false
    }) || node.ChildNodes.Any(Written);
    // A counter the loop declares with let is the loop's own: only the loop can write it, so a loop after it may reuse the name (#2431).
    var scope = init.Kind == VariableDeclarationKind.Var ? (Node)model.Candidate.Function.Body : loop;
    return Written(scope) ? null : (update, new LoopCounter(start, bound, up, test.Operator is Operator.LessThanOrEqual or Operator.GreaterThanOrEqual, counter, by));
  }

  /// <summary>
  /// The operation of JavaScript's own library a call names - <c>Math.imul</c>, <c>BigInt.asUintN</c>,
  /// <c>Number.isInteger</c>, <c>BigInt</c>, <c>isNaN</c> - or <see langword="null"/>. A local or a
  /// constant of the same name hides the library, and a function of the file hides a global function.
  /// </summary>
  public string? Builtin(CallExpression call) => call.Callee switch {
    Identifier { Name: "BigInt" } global when !model.Bindings.ContainsKey(global) => "BigInt",
    Identifier { Name: "isNaN" or "isFinite" } global when !model.Bindings.ContainsKey(global) && !candidates.Exists(candidate => !candidate.IsProperty && candidate.Name == global.Name)
      => global.Name,
    MemberExpression member => this.Library(member),
    _ => null
  };

  /// <summary>
  /// The property of a library object a member expression names - <c>Math.PI</c>, <c>Number.isNaN</c>,
  /// <c>BigInt.asIntN</c> - or <see langword="null"/>. A local or a constant of the same name hides the library.
  /// </summary>
  public string? Library(MemberExpression member) => member switch {
    { Computed: false, Object: Identifier { Name: "Math" or "Number" or "BigInt" or "String" } library, Property: Identifier property } when !model.Bindings.ContainsKey(library)
      => $"{library.Name}.{property.Name}",
    { Computed: false, Object: Identifier { Name: "Array" } array, Property: Identifier { Name: "isArray" or "from" } name } when !model.Bindings.ContainsKey(array) => $"Array.{name.Name}",
    { Computed: false, Object: Identifier { Name: "Object" } holder, Property: Identifier { Name: "freeze" } } when !model.Bindings.ContainsKey(holder) => "Object.freeze",
    { Computed: false, Object: Identifier { Name: var typed } holder, Property: Identifier { Name: "from" } } when TypeInference.TypedArrays.ContainsKey(typed) && !model.Bindings.ContainsKey(holder)
      => $"{typed}.from",
    { Computed: false, Object: Identifier { Name: "ArrayBuffer" } buffer, Property: Identifier { Name: "isView" } } when !model.Bindings.ContainsKey(buffer) => "ArrayBuffer.isView",
    // The clocks of the host (#2574): node's and the browser's performance.now, and Date.now.
    { Computed: false, Object: Identifier { Name: "performance" or "Date" } clock, Property: Identifier { Name: "now" } } when !model.Bindings.ContainsKey(clock) => $"{clock.Name}.now",
    // The secure random source of Web Crypto (#2687): crypto.getRandomValues, of the global object or as node's global crypto.
    { Computed: false, Object: var source, Property: Identifier { Name: "getRandomValues" } } when this.IsCrypto(source) => "crypto.getRandomValues",
    _ => null
  };

  /// <summary>Whether a node is the Web Crypto object of the host: <c>crypto</c>, or <c>globalThis.crypto</c> or <c>global.crypto</c>, where the file binds none of these names.</summary>
  private bool IsCrypto(Node node) => node switch {
    Identifier { Name: "crypto" } crypto => !model.Bindings.ContainsKey(crypto),
    MemberExpression { Computed: false, Optional: false, Object: Identifier { Name: "globalThis" or "global" } root, Property: Identifier { Name: "crypto" } } => !model.Bindings.ContainsKey(root),
    _ => false
  };

  /// <summary>
  /// The function a call names: a declaration by its name, a property through the variable its object
  /// literal is assigned to and the properties that lead to it. A local of the same name hides either.
  /// </summary>
  public Candidate? Callee(Node callee) {
    switch (callee) {
      case MemberExpression member when this.ClassNamed(member.Object) is { } owner && KeyOf(member) is { } key:
        return owner.Member(MemberKind.Method, key, true);
      case Identifier { Name: var name } identifier when !model.Bindings.ContainsKey(identifier):
        return this.Redirected(identifier) ?? candidates.Find(candidate => !candidate.IsProperty && candidate.Name == name);
      case MemberExpression { Computed: false, Property: Identifier { Name: var property } } member when Path(member.Object) is { } path && !model.Bindings.ContainsKey(path.Root):
        return this.Redirected(member) ?? candidates.Find(candidate => candidate.IsProperty && candidate.Owner == path.Text && candidate.Name == property);
      default:
        return null;
    }
  }
  /// <summary>The copy a call of this function calls, or the one every function that makes the call calls (#2647, #2839).</summary>
  private Candidate? Redirected(Node callee)
    => this.Redirects.GetValueOrDefault(new(callee, model.Candidate.Name)) ?? this.Redirects.GetValueOrDefault(new(callee));


  /// <summary>The dotted path an expression of identifiers and plain properties spells, with the identifier it starts at.</summary>
  private static (string Text, Identifier Root)? Path(Node node) => node switch {
    Identifier identifier => (identifier.Name, identifier),
    MemberExpression { Computed: false, Property: Identifier { Name: var name } } member when Path(member.Object) is { } owner => ($"{owner.Text}.{name}", owner.Root),
    _ => null
  };

}
