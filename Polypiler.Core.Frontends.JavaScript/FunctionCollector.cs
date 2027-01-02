using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>A function of the source file that the import considers. Two candidates are equal only when they are the same one.</summary>
/// <param name="name">The name of the function: of the declaration, or of the property that holds it.</param>
/// <param name="anchor">The node the function starts with, which its JSDoc comment precedes: the declaration, the <c>export</c> or the property.</param>
/// <param name="function">The function itself.</param>
internal sealed class Candidate(string name, Node anchor, IFunction function) {

  /// <summary>The name of the function.</summary>
  public string Name { get; } = name;

  /// <summary>The node the JSDoc comment precedes and diagnostics about the whole function point at.</summary>
  public Node Anchor { get; } = anchor;

  /// <summary>The function itself.</summary>
  public IFunction Function { get; } = function;

  /// <summary>Whether the function has a <c>$</c> in its name the source does not write: an accessor and a method of its class would share one (#4778), or a base class has a private member of the name (#4762).</summary>
  public bool IsMoved { get; init; }

  /// <summary>Whether the function is a property of an object literal rather than a declaration.</summary>
  public bool IsProperty { get; init; }

  /// <summary>The variable the object literal of a property is assigned to, through which its functions call each other.</summary>
  public string? Owner { get; init; }

  /// <summary>Whether the source file itself makes the function visible to others.</summary>
  public bool IsPublic { get; init; }

  /// <summary>The text of the JSDoc comment right before the function, or <see langword="null"/>.</summary>
  public string? Documentation { get; init; }

  /// <summary>
  /// The JSDoc comment right before a function declaration inside a function, or <see langword="null"/> (#2916): it states no
  /// contract, as every call is known, and says only what an array holds whose elements no call and no store decides.
  /// </summary>
  public string? ArrayHints { get; init; }

  /// <summary>Why the function cannot be imported whatever its body is, or <see langword="null"/>.</summary>
  public string? Problem { get; set; }

  /// <summary>The class the function is a member of, or <see langword="null"/> for a function of the module.</summary>
  public ClassModel? Class { get; init; }

  /// <summary>What the function is to its class.</summary>
  public MemberKind Member { get; init; }

  /// <summary>Whether a member is static: called on the class, without <c>this</c>.</summary>
  public bool IsStatic { get; init; }

  /// <summary>The method of a base class this method replaces, or <see langword="null"/>.</summary>
  public Candidate? Overrides { get; set; }

  /// <summary>
  /// Of an int32 copy (#3410, #3405), the fields of its parameters that it reads as integers of [0, <see cref="JavaScriptFrontend.Bound"/>]:
  /// its guard tests that they hold such integers, which nothing in the copy can change. Each is the index of the parameter and the key.
  /// </summary>
  public IReadOnlySet<(int Parameter, string Key)> Bounded { get; init; } = new HashSet<(int, string)>();

  /// <summary>
  /// The method of a base class of the same key this method hides, as it takes another number of parameters
  /// (#2371): a call that may reach it through the base class is refused where it is lowered, or <see langword="null"/>.
  /// </summary>
  public Candidate? Hides { get; set; }

  /// <summary>
  /// The alternative of a JSDoc union each parameter of a specialisation takes (#2744), by name, which stands for the union the comment
  /// states; <see langword="null"/> for a function that is no specialisation.
  /// </summary>
  public IReadOnlyDictionary<string, string>? Alternatives { get; init; }

  /// <summary>Whether the function is a setter of a BigInt that takes a Number <c>n</c> as well, and as <c>BigInt(n)</c> (#4775).</summary>
  public bool TakesNumber { get; set; }

  /// <summary>Whether a method of a class derived from this one's replaces it.</summary>
  public bool IsOverridden { get; set; }

  /// <summary>The field of a base class a getter or a setter replaces (#1402), or <see langword="null"/>.</summary>
  public ClassField? OverridesField { get; set; }

  /// <summary>The key of a member as the source spells it, with <c>#</c> when it is private.</summary>
  public string Key { get; init; } = "";

  /// <summary>
  /// The constant key a copy binds a parameter to (#2955): its name and the string every call of the copy passes there, which a
  /// computed member <c>o[name]</c> of the copy reads as <c>o.key</c>; <see langword="null"/> for a function that is no such copy.
  /// </summary>
  public (string Parameter, string Key)? BoundKey { get; init; }

  /// <summary>The function a nested function stands in - an arrow, a function expression or a function declaration inside a function - or <see langword="null"/>.</summary>
  public FunctionModel? Parent { get; init; }

  /// <summary>Whether the function stands inside another one: it is lowered as a lambda of that one.</summary>
  public bool IsNested => this.Parent is not null;

  /// <summary>The variables of the functions around a nested function that its body sees, by name.</summary>
  public IReadOnlyDictionary<string, Variable>? Scope { get; init; }

  /// <summary>
  /// The class whose object <c>this</c> is in the body: that of a method or a constructor, and of the
  /// function an arrow stands in; <see langword="null"/> where <c>this</c> is no object of a class.
  /// </summary>
  public ClassModel? ThisClass => this.Parent is { } parent
    ? this.Function is ArrowFunctionExpression ? parent.Candidate.ThisClass : null
    : this.IsStatic ? null : this.Class;

  /// <summary>Whether a value of this function has been made: its shape exists.</summary>
  public bool HasShape => this._shape is not null;

  private FunctionShape? _shape;

  /// <summary>The shape of the function values that are this function.</summary>
  public FunctionShape Shape => this._shape ??= new FunctionShape(this);

}

/// <summary>
/// Finds the functions of a file - its function declarations, exported or not, the declarations
/// directly inside the one immediately invoked function that wraps the file, and the function-valued
/// properties of an object literal that stands in either place, also of a literal inside it - and the
/// constants that enclose them: a <c>const</c> of a number or of a table of numbers.
/// </summary>
internal sealed partial class FunctionCollector(string source, List<Comment> comments) {

  private readonly List<Candidate> _candidates = [];
  private readonly List<ModuleConstant> _constants = [];
  private readonly HashSet<string> _escaped = [];
  private readonly HashSet<string> _exported = new(System.StringComparer.Ordinal);
  private readonly List<Variable> _globals = [];
  private readonly List<EnumObject> _enums = [];

  /// <summary>
  /// The names a CommonJS or UMD module hands out as the values of <c>module.exports</c> or its factory's result (#3783), which the link
  /// found; empty for any other file.
  /// </summary>
  public IReadOnlyCollection<string> Exports { get; init; } = [];

  /// <summary>Every name the file exports, of an ES module or handed out by a CommonJS or UMD module, once <see cref="Collect"/> ran (#3783).</summary>
  public IReadOnlyCollection<string> ExportedNames => this._exported;

  /// <summary>
  /// The enum objects of the scope that encloses the functions, in source order, and the objects of
  /// numbers that are not ones. A name that two of them share, or one of them and a function, names none.
  /// </summary>
  public IReadOnlyList<EnumObject> EnumObjects
    => this._enums.Where(named => this._enums.Count(other => other.Name == named.Name) == 1 && !this._candidates.Exists(candidate => candidate.Name == named.Name)).ToList();

  /// <summary>
  /// The variables of the module, in source order: every <c>let</c> and <c>var</c> at the top level of
  /// the file, and every <c>const</c> there of an array that is no constant table - one whose elements
  /// the file writes or that is not a list of numbers. A name that two of them share, or one of them
  /// and a function, names none.
  /// </summary>
  public IReadOnlyList<Variable> Globals {
    get {
      var tables = this.Constants.Select(constant => constant.Name).ToHashSet();
      return this._globals.Where(global => this._globals.Count(other => other.Name == global.Name) == 1
        && !tables.Contains(global.Name)
        && !this._candidates.Exists(candidate => candidate.Name == global.Name)).ToList();
    }
  }

  /// <summary>
  /// The constants of the scope that encloses the functions, in source order. A name that two
  /// constants share, or a constant and a function, names no constant. Nor does a table that the
  /// file does anything with but read an element or the length: handed on, given another name or
  /// stored into, it need not be the list its declaration shows.
  /// </summary>
  public IReadOnlyList<ModuleConstant> Constants
    => this._constants.Where(constant => this._constants.Count(other => other.Name == constant.Name) == 1
      && !this._candidates.Exists(candidate => candidate.Name == constant.Name)
      && !(constant.Type.Kind == JsKind.Array && this._escaped.Contains(constant.Name))).ToList();

  /// <summary>
  /// Notes every name the file uses as anything but the array of an element read or of a length:
  /// <c>T[i]</c> and <c>T.length</c> leave a table what it is, <c>T[i] = …</c>, <c>T[i]++</c>,
  /// <c>f(T)</c>, <c>U = T</c> and <c>T.fill(0)</c> do not. A local of the same name counts as
  /// well, which errs on the safe side.
  /// </summary>
  private void Escapes(Node node, Node? parent, Node? grandparent) {
    if (node is Identifier { Name: var name }) {
      var read = parent is MemberExpression member && member.Object == node
        && (member.Computed || source[member.Property.Start..member.Property.End] == "length")
        && !(grandparent is AssignmentExpression assignment && assignment.Left == member)
        && grandparent is not UpdateExpression
        && !(grandparent is CallExpression call && call.Callee == member);
      var named = parent is VariableDeclarator declarator && declarator.Id == node
        || parent is MemberExpression { Computed: false } owner && owner.Property == node
        || parent is Property { Computed: false } property && property.Key == node;
      if (!read && !named)
        this._escaped.Add(name);
    }

    foreach (var child in node.ChildNodes)
      this.Escapes(child, node, parent);
  }

  public List<Candidate> Collect(Program program) {
    PrivateNames.Resolve(program);
    this.Escapes(program, null, null);
    this._errorNameObserved = ErrorNameObserved(program);
    // An exported table is no constant: an importer may store into it, as into any array it is given (#3783).
    this._exported.UnionWith(Exported(program).Concat(this.Exports));
    this._escaped.UnionWith(this._exported);
    this._classNames.UnionWith(ClassNames(program));
    this.ReadInFunctions(program, null, false);
    this.ReadByState(program);
    // A file that exports nothing is a script, whose declarations are all visible to whoever loads it.
    var isScript = !program.Body.Any(statement => statement is ExportNamedDeclaration or ExportDefaultDeclaration or ExportAllDeclaration);
    var constructors = ConstructorFunctions(program);
    this._created.UnionWith(Created(program));
    this._named.UnionWith(Named(program));
    foreach (var statement in program.Body) {
      if (this.ClassOf(statement, isScript, constructors))
        continue;

      switch (statement) {
        case FunctionDeclaration declaration:
          this.Add(new Candidate(declaration.Id!.Name, declaration, declaration) { IsPublic = isScript && declaration.Location.Start.Line >= this.EntryLine, Documentation = this.Documentation(declaration) });
          break;
        case ExportNamedDeclaration { Declaration: FunctionDeclaration declaration }:
          // The comment stands before the export or, less usually, between the export and the function.
          this.Add(new Candidate(declaration.Id!.Name, statement, declaration) { IsPublic = true, Documentation = this.Documentation(statement) ?? this.Documentation(declaration) });
          break;
        default:
          this.Objects(statement);
          this.Constant(statement);
          this.Global(statement);
          this.Enum(statement, isScript);
          break;
      }
    }

    // A variable exported by name is exported as well as one exported where it is declared (#3783).
    var exported = this._exported;
    // One the module gives no value as it loads is undefined to an importer until a function assigns it, which no member of its type is.
    foreach (var global in this._globals.Where(global => exported.Contains(global.Name)))
      global.IsExported = !(global.IsUninitialized && !program.Body.Any(statement => ModuleState.Assigns(statement, global.Name))) && !Outdated(program, global.Name);
    for (var index = 0; index < this._constants.Count; ++index)
      if (exported.Contains(this._constants[index].Name))
        this._constants[index] = this._constants[index] with { Constant = this._constants[index].Constant with { IsPublic = true } };

    this.Prototypes(program);
    for (var index = 0; index < this._enums.Count; ++index)
      if (exported.Contains(this._enums[index].Name) && this._enums[index].Declaration is VariableDeclarator { Init: { } value })
        this._enums[index] = EnumObject.Of(this._enums[index].Name, this._enums[index].Declaration, value, true)!;

    var wrappers = program.Body.Select(Wrapped).OfType<FunctionBody>().ToList();
    if (wrappers.Count == 1) {
      foreach (var statement in wrappers[0].Body) {
        // A function of the wrapper is a helper of the file: nothing outside can call it.
        if (statement is FunctionDeclaration helper)
          this.Add(new Candidate(helper.Id!.Name, helper, helper) { Documentation = this.Documentation(helper) });

        this.Objects(statement);
        this.Constant(statement);
        this.Enum(statement, false);
      }
    }

    this.Initialize(program);
    this.Early(program);
    return this._candidates.OrderBy(candidate => candidate.Anchor.Start).ToList();
  }

  /// <summary>The statements at the top level that do something when the module is loaded, in source order (#1365).</summary>
  public IReadOnlyList<Statement> Effects { get; private set; } = [];

  /// <summary>The statement at the top level that throws whenever the module is loaded, or <see langword="null"/>: the module never finishes loading (#2822).</summary>
  public Statement? Throwing { get; private set; }

  /// <summary>The function of the effects, which the module runs once when it is loaded, or <see langword="null"/> for a module without any.</summary>
  public Candidate? Initializer { get; private set; }

  /// <summary>
  /// Gathers the statements of the top level that are no declaration - a call, an <c>if</c>, a loop, a
  /// variable of an object or a computed value - into one function, which the module runs once when it
  /// is loaded: the registration of what it defines, as the Cipher algorithms do, or the program of a
  /// script. A variable it declares is a local of that function. A module without variables of its own
  /// runs them as well: a call, a throw or a write does something without any state (#3710). Left out
  /// are a statement that can neither be observed nor throw - it reads only names the file has declared by
  /// then, compares them strictly, negates, tests their type or voids them - a pure definition of the file's
  /// functions, as <c>module.exports = { f() { … } }</c>, and a call of a name the file declares nowhere,
  /// <c>Register(f)</c>, which hands what the file defines to a host the translation has none of; each
  /// such call is named in a caveat (<see cref="HostCalls"/>). A module that throws at its top level never finishes loading, and nothing
  /// behind that statement runs (#2822).
  /// </summary>
  private void Initialize(Program program) {
    this.Throwing = program.Body.FirstOrDefault(statement => statement is ThrowStatement || statement is BlockStatement { Body: var block } && block.LastOrDefault() is ThrowStatement);
    var declared = program.Body.SelectMany(Declared).ToHashSet();
    var held = this._constants.Select(constant => constant.Name).Concat(this._globals.Select(global => global.Name)).Concat(this._aliases.Keys)
      // An object of numbers that is no enum and that no function reads is an object of the initializer, which may write it (#3710).
      .Concat(this._enums.Where(named => named.Problem is null || this._readInFunctions.Contains(named.Name)).Select(named => named.Name)).Concat(this._candidates.Select(candidate => candidate.Owner).OfType<string>()).ToHashSet();
    // The statements that read a name, and the names that have their value where a statement stands: a function and a var from the
    // start, a const, a let and a class once their declaration ran - before it, reading one throws.
    var readers = program.Body.Where(statement => statement is not (FunctionDeclaration or ClassDeclaration))
      .SelectMany(statement => Nodes(statement).OfType<Identifier>().Select(read => (read.Name, Statement: statement))).ToLookup(read => read.Name, read => read.Statement);
    var ready = program.Body.Where(IsHoisted).SelectMany(Declared).ToHashSet();
    var effects = new List<Statement>();
    foreach (var statement in program.Body.Where(statement => this.Throwing is null || statement.Start <= this.Throwing.Start)) {
      if (IsEffect(statement) && !(Inert(statement, declared, ready) && !ReadElsewhere(statement)) && !(this.Defines(statement) && Pure(statement)) && !HandsOut(statement, declared, ready) && !this.Hands(statement, declared))
        effects.Add(statement);

      ready.UnionWith(Declared(statement));
    }

    this.Effects = effects;
    if (this.Effects.Count == 0)
      return;

    var (first, last) = (this.Effects[0], this.Effects[^1]);
    var range = Acornima.Range.From(first.Start, last.End);
    var location = SourceLocation.From(first.Location.Start, last.Location.End, first.Location.SourceFile);
    var body = new FunctionBody(NodeList.From(this.Effects), true) { Range = range, Location = location };
    var function = new FunctionExpression(null, NodeList.From<Node>([]), body, false, false) { Range = range, Location = location };
    var name = "initialize";
    for (var suffix = 1; this._candidates.Exists(candidate => candidate.Name == name) || held.Contains(name); ++suffix)
      name = $"initialize{suffix}";

    this.Initializer = new Candidate(name, first, function);
    this._candidates.Add(this.Initializer);
    return;

    // Whether another statement of the top level, no function or class, reads a variable a declaration declares: then it stays.
    bool ReadElsewhere(Statement statement)
      => statement is VariableDeclaration && Declared(statement).Any(name => readers[name].Any(reader => reader != statement));

    bool IsEffect(Statement statement) => statement switch {
      FunctionDeclaration or ClassDeclaration or Directive or EmptyStatement or ImportDeclaration or ExportNamedDeclaration or ExportDefaultDeclaration or ExportAllDeclaration => false,
      VariableDeclaration declaration => !declaration.Declarations.Select(declarator => declarator.Id).OfType<Identifier>().Any(id => held.Contains(id.Name)),
      // A function invoked on the spot that declares no function or class runs as the module loads: it fills a table (#2572).
      // A TypeScript-style enum stays refused by name.
      _ => !this.ClassStatements.Contains(statement) && (Wrapped(statement) is not { } wrapped || !wrapped.Body.Any(inner => inner is FunctionDeclaration or ClassDeclaration))
        && Lowering.TypeScriptEnum(statement) is null
    };
  }

  /// <summary>The calls at the top level of names the file declares nowhere, which the module leaves to its host (#3710).</summary>
  public List<CallExpression> HostCalls { get; } = [];

  /// <summary>
  /// Whether a statement can neither be observed nor throw: an empty block, an <c>if</c> or an expression of literals and names
  /// that have their value under <c>!</c>, <c>void</c>, <c>typeof</c>, <c>===</c>, <c>!==</c>, <c>&amp;&amp;</c>, <c>||</c> and
  /// <c>?:</c>, a variable of one, a literal of them and an empty <c>new Map()</c>. A name the file
  /// declares nowhere or further down throws, a member may run a getter and any other operator may convert an object.
  /// </summary>
  private static bool Inert(Node node, HashSet<string> declared, HashSet<string> ready) => node switch {
    BlockStatement block => block.Body.All(inner => Inert(inner, declared, ready)),
    EmptyStatement => true,
    IfStatement test => Inert(test.Test, declared, ready) && Inert(test.Consequent, declared, ready) && (test.Alternate is null || Inert(test.Alternate, declared, ready)),
    ExpressionStatement { Expression: var expression } => Inert(expression, declared, ready),
    Acornima.Ast.Literal => true,
    Identifier { Name: var name } => ready.Contains(name) || !declared.Contains(name) && name is "undefined" or "NaN" or "Infinity",
    UnaryExpression { Operator: Operator.LogicalNot or Operator.Void or Operator.TypeOf, Argument: var argument } => Inert(argument, declared, ready),
    BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality } compared => Inert(compared.Left, declared, ready) && Inert(compared.Right, declared, ready),
    LogicalExpression logical => Inert(logical.Left, declared, ready) && Inert(logical.Right, declared, ready),
    ConditionalExpression conditional => Inert(conditional.Test, declared, ready) && Inert(conditional.Consequent, declared, ready) && Inert(conditional.Alternate, declared, ready),
    // A variable of such a value, a literal of them and an empty collection of the language: making them does nothing, nor
    // does taking a property of a literal without accessors, which is there or undefined.
    VariableDeclaration declaration => declaration.Declarations.All(declarator => (declarator.Init is null || Inert(declarator.Init, declared, ready))
      && (declarator.Id is Identifier || declarator is { Id: ObjectPattern pattern, Init: ObjectExpression }
        && pattern.Properties.All(member => member is Property { Computed: false, Value: Identifier }))),
    ArrayExpression list => list.Elements.All(element => element is not null and not SpreadElement && Inert(element, declared, ready)),
    ObjectExpression literal => literal.Properties.All(member => member is Property { Computed: false, Kind: PropertyKind.Init } property && Inert(property.Value, declared, ready)),
    NewExpression { Callee: Identifier { Name: "Map" or "Set" or "WeakMap" or "WeakSet" or "Object" } made, Arguments.Count: 0 } => !declared.Contains(made.Name),
    // Freezing a literal nothing else holds is making it (#3710).
    CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [ObjectExpression or ArrayExpression] } frozen
      => !declared.Contains("Object") && Inert(frozen.Arguments[0], declared, ready),
    _ => false
  };

  /// <summary>
  /// Whether a statement only hands out names that have their value, <c>module.exports = { f }</c> or <c>exports.f = f</c>, which the
  /// link of a module takes out and a file imported alone still holds (#4161); behind a probe of the environment it is the same.
  /// </summary>
  private static bool HandsOut(Node node, HashSet<string> declared, HashSet<string> ready) => node switch {
    BlockStatement block => block.Body.All(inner => HandsOut(inner, declared, ready)),
    IfStatement { Alternate: null } test => Probe(test.Test, declared) && HandsOut(test.Consequent, declared, ready),
    ExpressionStatement { Expression: var expression } => HandsOut(expression, declared, ready),
    AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: false } target } assigned
      => (IsModuleExports(target, declared) || IsModuleExports(target.Object, declared) || target.Object is Identifier { Name: "exports" } && !declared.Contains("exports"))
        && (Inert(assigned.Right, declared, ready) || HandsOut(assigned.Right, declared, ready)),
    _ => false
  };

  /// <summary>Whether a node is <c>module.exports</c> of the host, not of a variable of the file.</summary>
  private static bool IsModuleExports(Node node, HashSet<string> declared)
    => node is MemberExpression { Computed: false, Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" } } && !declared.Contains("module");

  /// <summary>Whether a test only asks for the <c>module</c> of the host: <c>typeof module !== 'undefined'</c>, <c>module.exports</c> or both.</summary>
  private static bool Probe(Node node, HashSet<string> declared) => node switch {
    LogicalExpression { Operator: Operator.LogicalAnd } both => Probe(both.Left, declared) && Probe(both.Right, declared),
    BinaryExpression { Operator: Operator.StrictInequality or Operator.Inequality, Left: UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier { Name: "module" } }, Right: StringLiteral { Value: "undefined" } } => !declared.Contains("module"),
    _ => IsModuleExports(node, declared)
  };

  /// <summary>Whether a statement holds a function the file takes.</summary>
  private bool Defines(Node statement)
    => this._candidates.Exists(candidate => statement.Start <= candidate.Function.Start && candidate.Function.End <= statement.End);

  /// <summary>
  /// Whether a statement does nothing but define: it stores, declares or returns literals of functions, values and names, or
  /// invokes on the spot a function of nothing else, as the shapes of a file's functions do. A function it holds does not run.
  /// </summary>
  private static bool Pure(Node node) => node switch {
    ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: Identifier or MemberExpression { Computed: false } } assigned } => Pure(assigned.Right),
    ExpressionStatement { Expression: CallExpression { Callee: IFunction wrapper, Arguments: var given } } => given.All(Pure) && Pure(wrapper.Body),
    FunctionBody body => body.Body.All(Pure),
    BlockStatement block => block.Body.All(Pure),
    VariableDeclaration declaration => declaration.Declarations.All(declarator => declarator.Init is null || Pure(declarator.Init)),
    ReturnStatement returned => returned.Argument is null || Pure(returned.Argument),
    Directive or EmptyStatement or FunctionDeclaration or IFunction or Acornima.Ast.Literal or Identifier or ThisExpression => true,
    ObjectExpression literal => literal.Properties.All(member => member is Property { Computed: false } property && Pure(property.Value)),
    ArrayExpression list => list.Elements.All(element => element is null || Pure(element)),
    MemberExpression { Computed: false, Object: var owner } => Pure(owner),
    ConditionalExpression conditional => Pure(conditional.Test) && Pure(conditional.Consequent) && Pure(conditional.Alternate),
    // The probes of the environment a wrapper exports through, if (typeof module !== 'undefined' && module.exports) module.exports = O;
    IfStatement test => Pure(test.Test) && Pure(test.Consequent) && (test.Alternate is null || Pure(test.Alternate)),
    LogicalExpression logical => Pure(logical.Left) && Pure(logical.Right),
    BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality } compared => Pure(compared.Left) && Pure(compared.Right),
    UnaryExpression { Operator: Operator.TypeOf or Operator.LogicalNot } type => Pure(type.Argument),
    _ => false
  };

  /// <summary>
  /// Whether a statement is a call of a name the file declares nowhere at its top level, the registration with a host; it is
  /// taken note of. A function of the language or a timer is none, nor is a call whose arguments call, store or count: node runs them.
  /// </summary>
  private bool Hands(Statement statement, HashSet<string> declared) {
    if (statement is not ExpressionStatement { Expression: CallExpression { Callee: Identifier { Name: var called } } call } || declared.Contains(called) || _ownFunctions.Contains(called) || call.Arguments.Any(Acts))
      return false;

    this.HostCalls.Add(call);
    return true;

    static bool Acts(Node node) => node is CallExpression or AssignmentExpression or UpdateExpression or AwaitExpression or UnaryExpression { Operator: Operator.Delete }
      || node is not IFunction && node.ChildNodes.Any(Acts);
  }

  /// <summary>The functions of the language and the timers of node, which run what they are handed: no host the file registers with (#3710).</summary>
  private static readonly HashSet<string> _ownFunctions = [
    "Array", "BigInt", "Boolean", "Date", "Error", "Function", "Number", "Object", "RegExp", "String", "Symbol",
    "decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent", "escape", "eval", "isFinite", "isNaN", "parseFloat", "parseInt", "unescape",
    "queueMicrotask", "setImmediate", "setInterval", "setTimeout"
  ];

  /// <summary>Whether what a statement declares is there before the first statement runs: a function, a <c>var</c> and an import.</summary>
  private static bool IsHoisted(Statement statement) => statement is FunctionDeclaration or ImportDeclaration or VariableDeclaration { Kind: VariableDeclarationKind.Var }
    or ExportNamedDeclaration { Declaration: FunctionDeclaration or VariableDeclaration { Kind: VariableDeclarationKind.Var } };

  /// <summary>The names a statement of the top level declares.</summary>
  private static IEnumerable<string> Declared(Statement statement) => statement switch {
    ExportNamedDeclaration { Declaration: Declaration inner } => Declared(inner),
    ImportDeclaration imported => imported.Specifiers.Select(specifier => specifier.Local.Name),
    FunctionDeclaration { Id: { } id } => [id.Name],
    ClassDeclaration { Id: { } id } => [id.Name],
    VariableDeclaration declaration => declaration.Declarations.SelectMany(declarator => Nodes(declarator.Id)).OfType<Identifier>().Select(id => id.Name),
    _ => []
  };

  /// <summary>A node and every node below it.</summary>
  private static IEnumerable<Node> Nodes(Node node) => node.ChildNodes.SelectMany(Nodes).Prepend(node);

  /// <summary>Takes the enum objects a <c>const</c> declares, exported where the file exports the declaration or is a script.</summary>
  private void Enum(Statement statement, bool isScript) {
    var exported = statement is ExportNamedDeclaration;
    var declaration = statement is ExportNamedDeclaration { Declaration: VariableDeclaration inner } ? inner : statement as VariableDeclaration;
    if (declaration is not { Kind: VariableDeclarationKind.Const })
      return;

    foreach (var declarator in declaration.Declarations)
      if (declarator is { Id: Identifier { Name: var name }, Init: { } value } && !name.Contains('$') && EnumObject.Of(name, declarator, value, exported || isScript) is { } named)
        this._enums.Add(named);
  }

  /// <summary>Takes the constants a <c>const</c> declares with a number, a list of numbers or a typed array of listed numbers.</summary>
  private void Constant(Statement statement) {
    var declaration = statement is ExportNamedDeclaration { Declaration: VariableDeclaration exported } ? exported : statement as VariableDeclaration;
    if (declaration is not { Kind: VariableDeclarationKind.Const })
      return;

    foreach (var declarator in declaration.Declarations)
      if (declarator is { Id: Identifier { Name: var name }, Init: { } value } && !name.Contains('$') && (ConstantOf(name, value) ?? this.Alias(name, value)) is { } constant)
        this._constants.Add(constant with { Declaration = declarator });
  }

  /// <summary>
  /// A <c>const</c> that names a constant of a number, a truth value or a string declared before it, <c>const FOLD = N</c>
  /// (#2663): a constant of the same value. A table is left out: two names of one array share its elements, which two
  /// constants do not.
  /// </summary>
  private ModuleConstant? Alias(string name, Node value)
    => value is Identifier { Name: var other } && this._constants.Where(constant => constant.Name == other).ToList() is [{ Type.Kind: not JsKind.Array } named]
      ? new ModuleConstant(name, named.Type, named.Constant with { Name = name })
      : null;

  /// <summary>
  /// Takes the variables a declaration at the top level of the file declares: those of a <c>let</c> or
  /// a <c>var</c>, and those of a <c>const</c> that holds an array, a computed value or an object a function reads. An exported one is taken as well,
  /// read or not: it is a member of the translation (#3783).
  /// </summary>
  private void Global(Statement statement) {
    var exported = statement is ExportNamedDeclaration;
    var declaration = statement is ExportNamedDeclaration { Declaration: VariableDeclaration inner } ? inner : statement as VariableDeclaration;
    if (declaration is null)
      return;

    foreach (var declarator in declaration.Declarations) {
      if (declarator.Id is not Identifier { Name: var name } id || name.Contains('$'))
        continue;

      var constant = declaration.Kind == VariableDeclarationKind.Const;
      // A const that names a const array of the module declared before it, const GF256_BYTE_MUL = GF256_MUL, is that variable:
      // two names of one array, which a write through either changes for both (#3810).
      if (constant && !exported && declarator.Init is Identifier { Name: var other } && this.Aliased(other) is { } named) {
        this._aliases[name] = new(name, named, declarator);
        continue;
      }

      // A const a function reads that new makes - a parameter set of a class of the file - is state the module makes when it loads (#2752).
      if (constant && !IsArray(declarator.Init) && !this.IsComputed(name, declarator)
          && !(declarator.Init is NewExpression { Callee: Identifier { Name: var made } } && this._classNames.Contains(made) && (this._readInFunctions.Contains(name) || this._exported.Contains(name))))
        continue;

      // An object a var or let of the top level makes with new, which no function names, is a local of the module's initializer,
      // which makes it when the module loads, as a const of one is: no initializer of a variable of the module makes objects (#2506).
      if (!constant && !exported && declarator.Init is NewExpression && !IsArray(declarator.Init) && !this._readInFunctions.Contains(name))
        continue;

      this._globals.Add(new Variable(name, id, false) {
        IsGlobal = true,
        IsConstant = constant,
        IsUninitialized = declarator.Init is null,
        Initializer = declarator.Init,
        IsExported = exported,
        Spelling = declaration.Declarations.Count == 1 ? JsDoc.TypeSpelling(this.Documentation(statement)) : null
      });
    }
  }

  /// <summary>
  /// The names an ES module exports, where it declares them or by name, of variables and values (#3783): <c>export const T = …</c>,
  /// <c>export { T }</c>, <c>export default T</c>.
  /// </summary>
  private static IEnumerable<string> Exported(Program program)
    => Bound(program).Concat(Defaults(program).Select(export => ((Identifier)export.Declaration).Name));

  /// <summary>The names whose bindings an ES module exports, live: an importer reads what the module holds then.</summary>
  private static IEnumerable<string> Bound(Program program)
    => program.Body.OfType<ExportNamedDeclaration>().Where(export => export.Declaration is null && export.Source is null)
      .SelectMany(export => export.Specifiers).Select(specifier => specifier.Local).OfType<Identifier>().Select(identifier => identifier.Name)
      .Concat(program.Body.OfType<ExportNamedDeclaration>().Select(export => export.Declaration).OfType<VariableDeclaration>()
        .SelectMany(declaration => declaration.Declarations).Select(declarator => declarator.Id).OfType<Identifier>().Select(identifier => identifier.Name));

  /// <summary>
  /// The names whose value the file hands out as it is at the export (#3783): those a CommonJS or UMD module hands out and those of
  /// <c>export default x</c>, unless the module exports the binding itself as well.
  /// </summary>
  public IReadOnlyCollection<string> CopiedNames(Program program)
    => [.. this.Exports, .. Defaults(program).Select(export => ((Identifier)export.Declaration).Name).Except(Bound(program))];

  /// <summary>The exports <c>export default x</c> of a name.</summary>
  private static IEnumerable<ExportDefaultDeclaration> Defaults(Program program)
    => program.Body.OfType<ExportDefaultDeclaration>().Where(export => export.Declaration is Identifier);

  /// <summary>Whether the module gives a variable another value after <c>export default</c> handed out the one it had.</summary>
  private static bool Outdated(Program program, string name)
    => !Bound(program).Contains(name) && Defaults(program).FirstOrDefault(export => ((Identifier)export.Declaration).Name == name) is { } export
      && program.Body.Any(statement => statement.Start > export.Start && ModuleState.Assigns(statement, name));

  private readonly Dictionary<string, ModuleAlias> _aliases = new(System.StringComparer.Ordinal);

  /// <summary>The const array of the module a name declared so far names: one a const declares with an array, or an alias of one.</summary>
  private Variable? Aliased(string name)
    => this._aliases.TryGetValue(name, out var aliased) ? aliased.Variable
      : this._globals.LastOrDefault(global => global.Name == name) is { IsConstant: true, Initializer: var made } named && IsArray(made) ? named : null;

  /// <summary>
  /// The consts of the module that name a const array of it declared before them, in source order (#3810). A name that a variable, a
  /// constant or a function of the module has as well names no alias.
  /// </summary>
  public IReadOnlyList<ModuleAlias> Aliases {
    get {
      var taken = this.Constants.Select(constant => constant.Name).Concat(this._globals.Select(global => global.Name)).Concat(this._candidates.Select(candidate => candidate.Name)).ToHashSet();
      var globals = this.Globals;
      return [.. this._aliases.Values.Where(alias => !taken.Contains(alias.Name) && globals.Contains(alias.Variable)).OrderBy(alias => alias.Declaration.Start)];
    }
  }

  /// <summary>The names of the classes the file declares, wherever it declares them (#2752).</summary>
  private readonly HashSet<string> _classNames = [];

  private static IEnumerable<string> ClassNames(Node node)
    => (node is ClassDeclaration { Id: { Name: var name } } ? [name] : System.Array.Empty<string>()).Concat(node.ChildNodes.SelectMany(ClassNames));

  /// <summary>The names a function of the file reads, which a top-level <c>const</c> of them has to be state of the module for.</summary>
  private readonly HashSet<string> _readInFunctions = [];

  /// <summary>The paths of the functions objects hold that a <c>new</c> calls, <c>OpCodes._BitStream</c> (#2521).</summary>
  private readonly HashSet<string> _created = [];

  /// <summary>The keys the program names a property by, <c>o.key</c>, but where it gives an object a function by that key (#2521).</summary>
  private readonly HashSet<string> _named = [];

  private static IEnumerable<string> Named(Node node) {
    var nodes = new Stack<Node>([node]);
    while (nodes.TryPop(out var current)) {
      if (current is MemberExpression { Computed: false, Property: Identifier { Name: var key } })
        yield return key;

      // The key of a definition, o.key = function (…) { … }, is no use of it; its object and its function are looked at all the same.
      if (current is AssignmentExpression { Left: MemberExpression { Computed: false } defined, Right: FunctionExpression function }) {
        nodes.Push(defined.Object);
        nodes.Push(function);
        continue;
      }

      foreach (var child in current.ChildNodes)
        nodes.Push(child);
    }
  }

  /// <summary>The paths <c>new</c> calls through an object, <c>new A.B(…)</c> and <c>new A.B.C(…)</c>, anywhere in the program.</summary>
  private static IEnumerable<string> Created(Node node)
    => (node is NewExpression { Callee: MemberExpression path } && Path(path) is { } created ? [created] : System.Array.Empty<string>())
      .Concat(node.ChildNodes.SelectMany(Created));

  /// <summary>The dotted path a member expression of names spells, <c>A.B.C</c>, or <see langword="null"/>.</summary>
  internal static string? Path(Expression expression) => expression switch {
    Identifier { Name: var name } => name,
    MemberExpression { Computed: false, Object: var inner, Property: Identifier { Name: var property } } when Path(inner) is { } outer => $"{outer}.{property}",
    _ => null
  };

  /// <summary>
  /// Notes every name the initializer of a variable of the top level reads whose name a function reads, until no more are
  /// found (#2666): <c>const GF = build(); const EXP = GF[0];</c> with a function reading <c>EXP</c> makes <c>GF</c> state of the
  /// module as well, which the module's initializer gives its value before <c>EXP</c>'s, rather than a local of the initializer
  /// that no variable of the module can read.
  /// </summary>
  private void ReadByState(Program program) {
    var declarators = program.Body.Select(statement => statement is ExportNamedDeclaration { Declaration: VariableDeclaration exported } ? exported : statement as VariableDeclaration)
      .OfType<VariableDeclaration>().SelectMany(declaration => declaration.Declarations).Where(declarator => declarator is { Id: Identifier, Init: not null }).ToList();
    for (var count = -1; count != this._readInFunctions.Count;) {
      count = this._readInFunctions.Count;
      foreach (var declarator in declarators.Where(declarator => this._readInFunctions.Contains(((Identifier)declarator.Id).Name)))
        this.ReadInFunctions(declarator.Init!, declarator, true);
    }
  }

  /// <summary>Notes every name read inside a function: not a key of a member or of a property, which names no variable.</summary>
  private void ReadInFunctions(Node node, Node? parent, bool inside) {
    if (inside && node is Identifier { Name: var name }
        && !(parent is MemberExpression { Computed: false } member && member.Property == node)
        && !(parent is Property { Computed: false } property && property.Key == node && !property.Shorthand))
      this._readInFunctions.Add(name);

    foreach (var child in node.ChildNodes)
      this.ReadInFunctions(child, node, inside || node is IFunction);
  }

  /// <summary>
  /// Whether a top-level <c>const</c> is a value the module computes when it is loaded (#1410): a call,
  /// an object a class of the file makes with <c>new</c>, a <c>new Map()</c> or <c>new Set()</c> (#2787) - no other built-in and no Array -, an operation, a template or a key of another value - no literal or table, which are constants, no
  /// enum object, object, function, class or <c>require</c> - that a function of the file reads. It is then
  /// a read-only variable of the module, which its initializer gives its value once, in source order; one
  /// that only the top level reads stays a local of the module's initializer.
  /// </summary>
  private bool IsComputed(string name, VariableDeclarator declarator)
    => (declarator.Init is CallExpression or BinaryExpression or LogicalExpression or ConditionalExpression or MemberExpression or TemplateLiteral or UnaryExpression or BigIntLiteral
      || declarator.Init is NewExpression { Callee: Identifier { Name: not ("WeakMap" or "WeakSet" or "Date" or "RegExp" or "Promise" or "Object" or "Error" or "TypeError" or "RangeError") } } && !IsArray(declarator.Init))
      && declarator.Init is not CallExpression { Callee: Identifier { Name: "require" } }
      && ConstantOf(name, declarator.Init) is null
      && EnumObject.Of(name, declarator, declarator.Init, false) is null
      // An exported one is state of the module whoever reads it (#3783).
      && (this._readInFunctions.Contains(name) || this._exported.Contains(name));

  /// <summary>Whether an initializer is an array: a list, a new typed array, or a new <c>Array</c> the top level fills (#2500).</summary>
  private static bool IsArray(Node? value)
    => value is ArrayExpression || value is NewExpression { Callee: Identifier { Name: var constructor } } && (constructor == "Array" || TypeInference.TypedArrays.ContainsKey(constructor));

  /// <summary>
  /// The string a literal text spells: a string literal, a template without substitutions, or the
  /// concatenation of such texts with <c>+</c>, as a long table is written over several lines (#2377);
  /// <see langword="null"/> for any other node.
  /// </summary>
  private static string? Text(Node node) => node switch {
    StringLiteral literal => literal.Value,
    TemplateLiteral { Expressions.Count: 0, Quasis: [{ Value.Cooked: { } cooked }] } => cooked,
    BinaryExpression { Operator: Operator.Addition } sum when Text(sum.Left) is { } left && Text(sum.Right) is { } right => left + right,
    _ => null
  };

  private static ModuleConstant? ConstantOf(string name, Node value) {
    // A string, and a list of strings, which is a table of strings.
    if (Text(value) is { } text)
      return new ModuleConstant(name, JsType.String, IrModuleConst.OfStrings(name, IrType.String, [text]));

    if (value is ArrayExpression { Elements.Count: > 0 } texts && texts.Elements.Select(item => item is null ? null : Text(item)).ToList() is var strings && !strings.Contains(null))
      return new ModuleConstant(name, JsType.ArrayOf(JsType.String, true), IrModuleConst.OfStrings(name, IrType.Array(IrType.String), [.. strings.Select(item => item!)]));

    // A truth value, which a flag of the module is (#2533).
    if (value is BooleanLiteral flag)
      return new ModuleConstant(name, JsType.Boolean, new IrModuleConst(name, IrType.Bool, [flag.Value ? 1 : 0]));

    if (Literal(value) is { } scalar)
      // A BigInt beyond 64 bits is no constant of the IR: a global holds it.
      return scalar.Type.Ir is { IsBigInt: false } type ? new ModuleConstant(name, scalar.Type, new IrModuleConst(name, type, [Encode(scalar, type)!.Value])) : null;

    // A typed array of listed numbers holds them as its elements do; a list holds them as they are.
    var typed = value is NewExpression { Callee: Identifier { Name: var constructor }, Arguments: [ArrayExpression] } && TypeInference.TypedArrays.TryGetValue(constructor, out var stated) ? stated : null;
    if ((value is NewExpression creation ? typed is null ? null : creation.Arguments[0] : value) is not ArrayExpression { Elements.Count: > 0 } list)
      return null;

    var items = list.Elements.Select(item => item is null ? null : Literal(item)).ToList();
    if (items.Contains(null))
      return null;

    // The elements of a table of listed numbers keep the range of the numbers, which nothing writes (#2732).
    var joined = items.Select(item => item!.Value.Type).Aggregate(JsType.Join);
    var element = typed ?? joined.Ir;
    var values = items.Select(item => element is null ? null : Encode(item!.Value, element)).ToList();
    return values.Contains(null) ? null : new ModuleConstant(name, JsType.ArrayOf(typed is null ? joined : JsType.Of(element!), false), new IrModuleConst(name, IrType.Array(element!), values.Select(item => item!.Value).ToList()));
  }

  /// <summary>A numeric or <c>BigInt</c> literal, negated or not: its type and its value.</summary>
  private static (JsType Type, double Number, System.Numerics.BigInteger Big)? Literal(Node node) => node switch {
    NumericLiteral number => (JsType.Literal(number.Value), number.Value, default),
    BigIntLiteral big => (JsType.BigLiteral(big.Value), 0, big.Value),
    UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral number } => (JsType.Literal(-number.Value), -number.Value, default),
    UnaryExpression { Operator: Operator.UnaryNegation, Argument: BigIntLiteral big } => (JsType.BigLiteral(-big.Value), 0, -big.Value),
    _ => null
  };

  /// <summary>
  /// A literal as a constant of a type carries it, converted the way a store into a typed array
  /// converts; <see langword="null"/> when the literal is of the other kind than the type.
  /// </summary>
  private static long? Encode((JsType Type, double Number, System.Numerics.BigInteger Big) literal, IrType type) {
    if (type.IsLong != (literal.Type.Kind == JsKind.BigInt))
      return null;

    if (type.IsLong)
      return (long)(ulong)(literal.Big & ulong.MaxValue);

    return type.IsFloat ? IrOperators.Bits(type, literal.Number) : IrOperators.Wrap(type, IrOperators.ToWord(IrType.I32, literal.Number));
  }

  /// <summary>The body of the function a statement invokes on the spot, as <c>(function () { … })()</c> does.</summary>
  private static FunctionBody? Wrapped(Statement statement)
    => statement is ExpressionStatement { Expression: CallExpression { Callee: IFunction wrapper } } ? wrapper.Body as FunctionBody : null;

  /// <summary>Takes the functions of an object literal that a statement declares, assigns or returns.</summary>
  private void Objects(Statement statement) {
    switch (statement) {
      case ExportNamedDeclaration { Declaration: VariableDeclaration exported }:
        this.Objects(exported);
        break;
      case VariableDeclaration declaration:
        foreach (var declarator in declaration.Declarations)
          if (declarator.Init is ObjectExpression initializer)
            this.Properties(initializer, (declarator.Id as Identifier)?.Name);

        break;
      case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Right: ObjectExpression assigned } assignment }:
        this.Properties(assigned, (assignment.Left as Identifier)?.Name);
        break;
      case ReturnStatement { Argument: ObjectExpression returned }:
        this.Properties(returned, null);
        break;
    }
  }

  private void Properties(ObjectExpression literal, string? owner) {
    foreach (var member in literal.Properties) {
      // The functions of a literal inside the literal are reached through the property that holds it.
      if (member is Property { Computed: false, Key: Identifier { Name: var inner }, Value: ObjectExpression nested })
        this.Properties(nested, owner is null ? null : $"{owner}.{inner}");

      if (member is not Property { Value: IFunction function } property)
        continue;

      var named = property is { Computed: false, Key: Identifier };
      // A function of an object that a new calls and that assigns properties of this is a constructor function (#2521).
      if (named && owner is not null && function is FunctionExpression constructor && this._created.Contains($"{owner}.{((Identifier)property.Key).Name}")
          && AssignsThis(constructor.Body)) {
        this.ObjectConstructor(owner, ((Identifier)property.Key).Name, property, constructor);
        continue;
      }

      var problem = !named ? "a computed or quoted property name"
        : property.Kind == PropertyKind.Get ? "a getter"
        : property.Kind == PropertyKind.Set ? "a setter"
        : function is ArrowFunctionExpression ? "an arrow function"
        : null;
      this.Add(new Candidate(named ? ((Identifier)property.Key).Name : source[property.Key.Start..property.Key.End], property, function) {
        IsProperty = true,
        Owner = owner,
        // A function of an object a required file declares is a helper of that file, as a function it declares is.
        IsPublic = property.Location.Start.Line >= this.EntryLine,
        Documentation = this.Documentation(property),
        Problem = problem
      });
    }
  }

  /// <summary>
  /// Adds a function. A name that two functions share names neither: JavaScript would run the later
  /// declaration, and a module of the IR has one function per name.
  /// </summary>
  private void Add(Candidate candidate) {
    foreach (var earlier in this._candidates.Where(earlier => earlier.Name == candidate.Name)) {
      earlier.Problem ??= $"a second function named {candidate.Name}";
      candidate.Problem ??= $"a second function named {candidate.Name}";
    }

    this._candidates.Add(candidate);
  }

  /// <summary>The <c>/** … */</c> comment that ends right before a node, with nothing but white space between the two.</summary>
  private string? Documentation(Node node) {
    var index = comments.FindLastIndex(comment => comment.End <= node.Start);
    if (index < 0)
      return null;

    var comment = comments[index];
    var text = source[comment.Start..comment.End];
    return comment.Kind == CommentKind.Block && text.StartsWith("/**", System.StringComparison.Ordinal) && string.IsNullOrWhiteSpace(source[comment.End..node.Start])
      ? text
      : null;
  }

}

/// <summary>A <c>const</c> of the module that names a <c>const</c> array of it, <c>const GF256_BYTE_MUL = GF256_MUL</c> (#3810).</summary>
/// <param name="Name">The name.</param>
/// <param name="Variable">The variable of the array it names.</param>
/// <param name="Declaration">Its declarator, before which the name has no value yet.</param>
internal sealed record ModuleAlias(string Name, Variable Variable, Node Declaration);
