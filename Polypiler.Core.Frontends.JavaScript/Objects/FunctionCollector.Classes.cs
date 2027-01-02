using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The classes of a file: ECMAScript 2015 classes, also with <c>extends</c> of a class of the file,
/// and constructor functions of ECMAScript 5 - a function declaration that assigns a property of
/// <c>this</c> or whose prototype the top level of the file gives methods
/// (<c>C.prototype.m = function …</c>), accessors (<c>Object.defineProperty(C.prototype, "p", { get, set })</c>)
/// or the prototype of another (<c>B.prototype = Object.create(C.prototype)</c>). Each member is a
/// candidate of its own, named <c>Class.member</c>, which no function of the module can be named.
/// </summary>
internal sealed partial class FunctionCollector {

  private readonly List<ClassModel> _classes = [];

  /// <summary>Whether something in the file may see the name an error gives itself (<see cref="ErrorNameObserved"/>).</summary>
  private bool _errorNameObserved;

  /// <summary>The classes of the file, in source order.</summary>
  public IReadOnlyList<ClassModel> Classes => [.. this._classes, .. this.EnumObjects.Select(named => named.Record).OfType<ClassModel>()];

  /// <summary>The native errors, which a class of the file may extend: <c>Error</c> only.</summary>
  public ErrorLibrary? Errors { get; init; }

  /// <summary>
  /// The first line of the entry file in a linked module graph (#1365); 0 for a file imported alone.
  /// A function the files it requires declare above that line is a helper of theirs: nothing outside
  /// the translation calls it, so its parameters take what the calls of the graph pass.
  /// </summary>
  public int EntryLine { get; init; }

  /// <summary>The statements of the top level that declare a class or give it a member, which are declarations to the check of module state.</summary>
  public HashSet<Node> ClassStatements { get; } = [];

  /// <summary>The names of the constructor functions of the file.</summary>
  private static HashSet<string> ConstructorFunctions(Program program) {
    var names = new HashSet<string>();
    foreach (var statement in program.Body) {
      if (PrototypeOwner(statement) is { } owner)
        names.Add(owner);

      // The class a constructor function's prototype is made from is one as well, whatever it declares.
      if (statement is ExpressionStatement { Expression: AssignmentExpression { Right: CallExpression { Arguments: [MemberExpression { Object: Identifier inherited, Property: Identifier { Name: "prototype" } }] } } }
          && PrototypeOwner(statement) is not null)
        names.Add(inherited.Name);

      if ((statement is ExportNamedDeclaration { Declaration: FunctionDeclaration exported } ? exported : statement as FunctionDeclaration) is { } function && AssignsThis(function.Body))
        names.Add(function.Id!.Name);
    }

    return names;
  }

  /// <summary>The class whose prototype a statement gives a member, <c>C.prototype.m = …</c> or <c>Object.defineProperty(C.prototype, …)</c>, or <see langword="null"/>.</summary>
  private static string? PrototypeOwner(Statement statement) => statement switch {
    ExpressionStatement { Expression: AssignmentExpression { Left: MemberExpression { Object: MemberExpression { Object: Identifier owner, Property: Identifier { Name: "prototype" } } } } } => owner.Name,
    ExpressionStatement { Expression: AssignmentExpression { Left: MemberExpression { Object: Identifier owner, Property: Identifier { Name: "prototype" } }, Right: CallExpression } } => owner.Name,
    ExpressionStatement { Expression: CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "defineProperty" } }, Arguments: [MemberExpression { Object: Identifier owner, Property: Identifier { Name: "prototype" } }, ..] } } => owner.Name,
    _ => null
  };

  /// <summary>Whether a body assigns a property of <c>this</c> outside the functions it declares, which have a <c>this</c> of their own.</summary>
  private static bool AssignsThis(Node node)
    => node is AssignmentExpression { Left: MemberExpression { Object: ThisExpression } }
      || node.ChildNodes.Any(child => child is not (FunctionExpression or FunctionDeclaration) && AssignsThis(child));

  /// <summary>The key of a member as the source spells it: a name, or <c>#name</c> for a private one.</summary>
  private static string? KeyOf(Node key) => key switch {
    Identifier identifier => identifier.Name,
    PrivateIdentifier hidden => PrivateNames.KeyOf(hidden),
    _ => null
  };

  /// <summary>Takes a statement that declares a class; says whether it was one.</summary>
  private bool ClassOf(Statement statement, bool isScript, HashSet<string> constructors) {
    switch (statement) {
      case ClassDeclaration declaration:
        this.Class(declaration, statement, isScript);
        return true;
      case ExportNamedDeclaration { Declaration: ClassDeclaration declaration }:
        this.Class(declaration, statement, true);
        return true;
      case FunctionDeclaration declaration when constructors.Contains(declaration.Id!.Name):
        this.ConstructorFunction(declaration, statement, isScript);
        return true;
      case ExportNamedDeclaration { Declaration: FunctionDeclaration declaration } when constructors.Contains(declaration.Id!.Name):
        this.ConstructorFunction(declaration, statement, true);
        return true;
      default:
        return false;
    }
  }

  /// <summary>The name of the function of a member: <c>Class.ctor</c>, <c>Class.get_key</c>, <c>Class.set_key</c> or <c>Class.key</c>.</summary>
  private static string MemberName(ClassModel owner, MemberKind kind, string key) => kind switch {
    MemberKind.Constructor => $"{owner.Name}.ctor",
    MemberKind.Getter => $"{owner.Name}.get_{ClassModel.MethodName(key)}",
    MemberKind.Setter => $"{owner.Name}.set_{ClassModel.MethodName(key)}",
    _ => $"{owner.Name}.{ClassModel.MethodName(key)}"
  };

  private Candidate Member(ClassModel owner, MemberKind kind, string key, bool isStatic, Node anchor, IFunction function) {
    // A module of the IR has one function per name: the method set_p beside the setter p moves (#4778).
    var name = MemberName(owner, kind, key);
    var isMoved = PrivateNames.IsOwned(key);
    for (; owner.Members.Exists(other => other.Name == name && (other.Member == MemberKind.Method) != (kind == MemberKind.Method)); name += "$")
      isMoved = true;

    var candidate = new Candidate(name, anchor, function) {
      Class = owner, Member = kind, Key = key, IsMoved = isMoved, IsStatic = isStatic, IsPublic = owner.IsPublic, Documentation = this.Documentation(anchor),
      Problem = function is ArrowFunctionExpression ? "an arrow function as a member" : null
    };
    this.Add(candidate);
    if (kind == MemberKind.Constructor)
      owner.Constructor = candidate;
    else
      owner.Members.Add(candidate);

    return candidate;
  }

  /// <summary>A static field: a variable of the module named <c>Class.key</c>, which the class owns.</summary>
  private void Static(ClassModel owner, string key, Node declaration, Node? initializer) {
    var variable = new Variable($"{owner.Name}.{ClassModel.IrName(key)}", declaration, false) {
      IsGlobal = true, Initializer = initializer, IsUninitialized = initializer is null, IsPrivate = key.StartsWith('#')
    };
    owner.Statics[key] = variable;
    this._globals.Add(variable);
  }

  /// <summary>An ECMAScript 2015 class: its constructor, methods, accessors, fields and static fields.</summary>
  private void Class(ClassDeclaration declaration, Node statement, bool isPublic) {
    // The name of a class the source writes stands behind the keyword; a class made for a table of tuples starts with its name.
    var owner = new ClassModel(declaration.Id!.Name, declaration) {
      IsPublic = isPublic, IsHelper = declaration.Location.Start.Line < this.EntryLine, IsMade = declaration.Id.Start == declaration.Start
    };
    this._classes.Add(owner);
    this.ClassStatements.Add(statement);
    if (declaration.SuperClass is Identifier { Name: var inherited })
      owner.BaseName = inherited;
    else if (declaration.SuperClass is { } other)
      owner.Problem = "extends " + source[other.Start..other.End];

    foreach (var element in declaration.Body.Body) {
      switch (element) {
        case MethodDefinition { Computed: false } method when KeyOf(method.Key) is { } key:
          var kind = method.Kind switch {
            PropertyKind.Constructor => MemberKind.Constructor,
            PropertyKind.Get => MemberKind.Getter,
            PropertyKind.Set => MemberKind.Setter,
            _ => MemberKind.Method
          };
          var candidate = this.Member(owner, kind, key, method.Static, method, (IFunction)method.Value);
          // A static getter is read as a static method is called (#2494); a static setter is refused.
          if (method.Static && kind is MemberKind.Setter)
            candidate.Problem ??= "a static setter";

          break;
        case PropertyDefinition { Computed: false, Static: true } field when KeyOf(field.Key) is { } key:
          this.Static(owner, key, field.Key, field.Value);
          break;
        case PropertyDefinition { Computed: false } field when KeyOf(field.Key) is { } key:
          // A field declared without a value holds undefined until something stores into it (#2375).
          owner.Fields.Add(new ClassField(key, new Variable(ClassModel.IrName(key), field.Key, false), field.Value) {
            IsDeclared = true,
            Undefined = field.Value is null ? new Identifier("undefined") { Range = field.Range, Location = field.Location } : null
          });
          break;
        case StaticBlock:
          owner.Problem ??= "a static block";
          break;
        // Explicit resource management is in no level a profile targets: a resource scope of JavaScript is a try ... finally.
        case MethodDefinition { Computed: true, Key: MemberExpression { Computed: false, Object: Identifier { Name: "Symbol" }, Property: Identifier { Name: "dispose" or "asyncDispose" } } key }:
          owner.Problem ??= $"a [{source[key.Start..key.End]}] method";
          break;
        default:
          owner.Problem ??= "a computed member name";
          break;
      }
    }

    // A class of its own with fields and no constructor has the empty one, which starts the fields (#2375).
    if (owner.Constructor is null && owner.BaseName is null && owner.Problem is null && owner.Fields.Count > 0) {
      var body = new FunctionBody(NodeList.From<Statement>([]), true) { Range = declaration.Range, Location = declaration.Location };
      this.Member(owner, MemberKind.Constructor, "constructor", false, declaration, new FunctionExpression(null, NodeList.From<Node>([]), body, false, false) { Range = declaration.Range, Location = declaration.Location });
    }

    if (owner.Constructor is { } constructor) {
      this.Initialized(owner, constructor.Function.Body, []);
      // A field the constructor assigns before anything else sees the object never reads undefined.
      var first = Leading(constructor.Function.Body);
      foreach (var field in owner.Fields.Where(field => field.Undefined is not null && first.Contains(field.Key)))
        field.Undefined = null;
    }
  }

  /// <summary>
  /// The keys the first statements of a constructor assign through <c>this</c>, <c>this.k = v</c>, before a
  /// statement other than such an assignment uses <c>this</c>, the value assigned included.
  /// </summary>
  private static HashSet<string> Leading(Node body) {
    var keys = new HashSet<string>();
    foreach (var statement in (body as FunctionBody)?.Body ?? []) {
      if (statement is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } target } assignment }
          && KeyOf(target.Property) is { } key && !UsesThis(assignment.Right)) {
        keys.Add(key);
        continue;
      }

      if (UsesThis(statement))
        break;
    }

    return keys;
  }

  /// <summary>Whether a node reads <c>this</c> or <c>super</c>, also in an arrow function inside it, which sees the same object.</summary>
  private static bool UsesThis(Node node)
    => node is ThisExpression or Super || node is not (FunctionExpression or FunctionDeclaration) && node.ChildNodes.Any(UsesThis);

  /// <summary>
  /// The fields a constructor assigns, and those the methods of the class it calls through <c>this</c>
  /// assign while it runs - <c>this._initializeTables()</c> - in the order of the calls, each method once (#2345).
  /// </summary>
  private void Initialized(ClassModel owner, Node body, HashSet<Candidate> visited) {
    this.Assigned(owner, body);
    foreach (var (called, kind) in Calls(body))
      if (owner.OwnMember(kind, called) is { } method && visited.Add(method) && method.Function.Body is { } run)
        this.Initialized(owner, run, visited);
  }

  /// <summary>
  /// The keys of the methods a body calls through <c>this</c>, <c>this.m(…)</c>, and of the setters it runs, <c>this.k = v</c>
  /// (#2644), outside any function inside it, in source order.
  /// </summary>
  private static IEnumerable<(string Key, MemberKind Kind)> Calls(Node node) {
    if (node is CallExpression { Callee: MemberExpression { Object: ThisExpression, Computed: false } callee } && KeyOf(callee.Property) is { } key)
      yield return (key, MemberKind.Method);

    if (node is AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } target } && KeyOf(target.Property) is { } set)
      yield return (set, MemberKind.Setter);

    foreach (var child in node.ChildNodes.Where(child => child is not (FunctionExpression or FunctionDeclaration or ArrowFunctionExpression)))
      foreach (var inner in Calls(child))
        yield return inner;
  }

  /// <summary>A constructor function of ECMAScript 5; its methods follow at the top level of the file.</summary>
  private void ConstructorFunction(FunctionDeclaration declaration, Node statement, bool isPublic) {
    var owner = new ClassModel(declaration.Id!.Name, declaration) { IsPublic = isPublic };
    this._classes.Add(owner);
    this.ClassStatements.Add(statement);
    this.Member(owner, MemberKind.Constructor, "constructor", false, statement, declaration);
    this.Defined(owner, declaration);
    this.Assigned(owner, declaration.Body);
  }

  /// <summary>
  /// A constructor function an object holds, <c>OpCodes._BitStream</c> (#2521): a class named after the property, which a
  /// <c>new</c> names by its path. Its methods are those it gives each instance.
  /// </summary>
  private void ObjectConstructor(string owner, string name, Property property, FunctionExpression function) {
    var type = new ClassModel(name, function) { IsPublic = property.Location.Start.Line >= this.EntryLine, Path = $"{owner}.{name}" };
    if (this.ClassNamed(name) is not null)
      type.Problem = $"a second class named {name}";

    this._classes.Add(type);
    this.Member(type, MemberKind.Constructor, "constructor", false, property, function);
    this.Defined(type, function);
    this.Assigned(type, function.Body);
  }

  /// <summary>
  /// The methods a constructor function gives each instance at the top of its body, <c>this.m = function (…) { … }</c> (#2521): a
  /// function that names no parameter and no variable of the constructor is the same for every instance, a method of the class.
  /// One that names them closes over the call that made the instance and stays a statement of the constructor.
  /// </summary>
  private void Defined(ClassModel owner, IFunction constructor) {
    var own = constructor.Params.OfType<Identifier>().Select(parameter => parameter.Name)
      .Concat(((BlockStatement)constructor.Body).Body.OfType<VariableDeclaration>().SelectMany(declaration => declaration.Declarations).Select(declarator => declarator.Id).OfType<Identifier>().Select(name => name.Name))
      .Concat(((BlockStatement)constructor.Body).Body.OfType<FunctionDeclaration>().Select(function => function.Id!.Name))
      .ToHashSet();
    foreach (var statement in ((BlockStatement)constructor.Body).Body)
      if (statement is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } member, Right: FunctionExpression method } }
          && KeyOf(member.Property) is { } key && !key.StartsWith('#') && owner.Members.All(other => other.Key != key)
          && !Names(method).Any(own.Contains)) {
        // A method a constructor function an object holds gives its instances, and that nothing names, is left out, whatever it
        // would need (#2521): the object's functions the module imports are those it calls.
        if (owner.Path is null || this._named.Contains(key))
          this.Member(owner, MemberKind.Method, key, false, statement, method);

        owner.Defining.Add(statement);
      }
  }

  /// <summary>Every name a function reads or writes, at any depth.</summary>
  private static IEnumerable<string> Names(Node node)
    => (node is Identifier { Name: var name } ? [name] : System.Array.Empty<string>()).Concat(node.ChildNodes.SelectMany(Names));

  /// <summary>
  /// The fields a constructor assigns through <c>this</c>, at any depth of its body but inside another
  /// function, in source order. <c>this.name = '…'</c> of a derived class is the name an error gives
  /// itself (<see cref="Lowering"/> drops it), no field. A JSDoc <c>@type</c> in front of the statement
  /// that assigns a field first states its type.
  /// </summary>
  private void Assigned(ClassModel owner, Node node, Node? statement = null) {
    if (owner.Defining.Contains(node))
      return;

    if (node is AssignmentExpression { Left: MemberExpression { Object: ThisExpression, Computed: false } member } assignment
        && KeyOf(member.Property) is { } key && owner.Field(key) is null && !(key == "name" && assignment.Right is StringLiteral && owner.BaseName is not null))
      owner.Fields.Add(new ClassField(key, new Variable(ClassModel.IrName(key), member.Property, false), null) {
        Stated = statement is null ? null : JsDoc.TypeSpelling(this.Documentation(statement))
      });

    foreach (var child in node.ChildNodes.Where(child => child is not (FunctionExpression or FunctionDeclaration or ArrowFunctionExpression)))
      this.Assigned(owner, child, node is ExpressionStatement ? node : null);
  }

  /// <summary>
  /// The members the top level of the file gives a constructor function: methods on its prototype,
  /// accessors defined on it, static methods and static fields on the function itself.
  /// </summary>
  private void Prototypes(Program program) {
    foreach (var statement in program.Body) {
      switch (statement) {
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: false } target, Right: var value } }
          when target.Object is MemberExpression { Object: Identifier { Name: var name }, Property: Identifier { Name: "prototype" } } && this.ClassNamed(name) is { } owner:
          this.ClassStatements.Add(statement);
          if (owner.Declaration is FunctionDeclaration && owner.BaseName is not null && KeyOf(target.Property) == "constructor" && value is Identifier { Name: var itself } && itself == name)
            break;

          if (owner.Declaration is ClassDeclaration || value is not FunctionExpression prototyped || KeyOf(target.Property) is not { } named)
            owner.Problem ??= "prototype mutation";
          else
            this.Member(owner, MemberKind.Method, named, false, statement, prototyped);

          break;
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: false, Object: Identifier { Name: var name }, Property: Identifier { Name: var member } } target, Right: var value } }
          when this.ClassNamed(name) is { Declaration: FunctionDeclaration or ClassDeclaration } owner && Settable(owner, member):
          this.ClassStatements.Add(statement);
          if (member == "prototype" && value is CallExpression {
            Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "create" } },
            Arguments: [MemberExpression { Object: Identifier { Name: var inherited }, Property: Identifier { Name: "prototype" } }]
          }
              && owner.BaseName is null && owner.Members.Count == 0)
            owner.BaseName = inherited;
          else if (member == "prototype")
            owner.Problem ??= owner.Members.Count > 0 ? "a method put on the prototype before Object.create replaces it" : "prototype mutation";
          else if (value is FunctionExpression function)
            this.Member(owner, MemberKind.Method, member, true, statement, function);
          else
            this.Static(owner, member, target.Property, value);

          break;
        case ExpressionStatement { Expression: CallExpression { Arguments: [_, StringLiteral { Value: var key }, ObjectExpression descriptor] } } when PrototypeOwner(statement) is { } name && this.ClassNamed(name) is { } owner:
          this.ClassStatements.Add(statement);
          foreach (var property in descriptor.Properties) {
            switch (property) {
              case Property { Computed: false, Key: Identifier { Name: "get" }, Value: FunctionExpression getter }:
                this.Member(owner, MemberKind.Getter, key, false, statement, getter);
                break;
              case Property { Computed: false, Key: Identifier { Name: "set" }, Value: FunctionExpression setter }:
                this.Member(owner, MemberKind.Setter, key, false, statement, setter);
                break;
              case Property { Computed: false, Key: Identifier { Name: "configurable" or "enumerable" } }:
                break;
              default:
                owner.Problem ??= "a property descriptor other than get, set, configurable and enumerable";
                break;
            }
          }

          break;
        case ExpressionStatement when PrototypeOwner(statement) is { } name && this.ClassNamed(name) is { } owner:
          this.ClassStatements.Add(statement);
          owner.Problem ??= "prototype mutation";
          break;
        case ExpressionStatement {
          Expression: CallExpression {
            Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "setPrototypeOf" } },
            Arguments: [var target, ..]
          }
        } when (target is MemberExpression { Object: Identifier changed } ? changed : target as Identifier) is { } chained && this.ClassNamed(chained.Name) is { } owner:
          this.ClassStatements.Add(statement);
          owner.Problem ??= "Object.setPrototypeOf";
          break;
      }
    }

    foreach (var statement in program.Body.Where(statement => !this.ClassStatements.Contains(statement)))
      this.HandedOn(statement);

    this.Hierarchy();
    this.Specialise();
    this.NumberSetters();
  }

  /// <summary>
  /// Marks every setter JSDoc states a BigInt of that takes a Number too, and does for it what it does for the BigInt of its value
  /// (#4775): its class gets a method of a Number beside the property. None where a class of the lineage or one below has a member
  /// of that method's name, nor for a setter that overrides one or is overridden, whose other implementations may tell the two apart.
  /// </summary>
  private void NumberSetters() {
    if (this._candidates.Exists(candidate => candidate.Name == "BigInt"))
      return;

    foreach (var owner in this._classes)
      foreach (var member in owner.Members.Where(member => member is { Member: MemberKind.Setter, IsStatic: false, IsOverridden: false, Overrides: null, OverridesField: null } && !member.Key.StartsWith('#'))) {
        var name = ClassModel.NumberSetterName(member.Key);
        member.TakesNumber = member.Function.Params is [Identifier { Name: var value }] && JsDoc.ParameterSpelling(member.Documentation, value) is "BigInt" or "bigint"
          && ConvertsNumber(member.Function, value)
          && !this._classes.Exists(other => (other.Lineage.Contains(owner) || owner.Lineage.Contains(other)) && (other.HasInstanceMember(name) || other.Statics.ContainsKey(name)));
      }
  }

  /// <summary>
  /// Whether a function does for a Number <c>n</c> what it does for <c>BigInt(n)</c>, as its first statement shows (#4775):
  /// <c>if (typeof v === 'number') v = BigInt(v);</c>, or <c>if (typeof v === 'number') this.k = BigInt(v);</c> whose other branch
  /// is <c>this.k = v</c>, behind a test for a BigInt or not. Nothing else runs before the conversion, which may throw.
  /// </summary>
  private static bool ConvertsNumber(IFunction function, string value) {
    if (function.Body is not FunctionBody { Body: [IfStatement first, ..] } || !IsTypeOf(first.Test, "number") || Assigned(first.Consequent) is not var (target, source)
        || source is not CallExpression { Callee: Identifier { Name: "BigInt" }, Arguments: [Identifier { Name: var converted }] } || converted != value)
      return false;

    if (target is Identifier { Name: var replaced })
      return replaced == value && first.Alternate is null;

    var other = first.Alternate is IfStatement second && IsTypeOf(second.Test, "bigint") ? second.Consequent : first.Alternate;
    return KeyOfThis(target) is { } key && other is not null && Assigned(other) is var (stored, kept)
      && KeyOfThis(stored) == key && kept is Identifier { Name: var given } && given == value;

    bool IsTypeOf(Expression test, string kind)
      => test is BinaryExpression { Operator: Operator.StrictEquality or Operator.Equality, Left: UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier { Name: var tested } }, Right: StringLiteral { Value: var text } }
        && tested == value && text == kind;

    static (Node Target, Expression Source)? Assigned(Statement branch) => branch switch {
      BlockStatement { Body: [var single] } => Assigned(single),
      ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment } assignment } => (assignment.Left, assignment.Right),
      _ => null
    };

    static string? KeyOfThis(Node target) => target is MemberExpression { Computed: false, Object: ThisExpression, Property: Identifier { Name: var key } } ? key : null;
  }

  /// <summary>
  /// Notes the classes a statement of the top level hands to other code, or gives a member in a way that declares none: any use
  /// of <c>C.prototype</c>, <c>C</c> as an argument or under another name, and a store into a property of it. A local of the
  /// name of a class counts as well, which errs on the safe side.
  /// </summary>
  private void HandedOn(Node node) {
    IEnumerable<Node?> handed = node switch {
      MemberExpression { Computed: false, Object: var owner, Property: Identifier { Name: "prototype" } } => [owner],
      CallExpression call => call.Arguments,
      VariableDeclarator declarator => [declarator.Init],
      AssignmentExpression { Left: MemberExpression target } assignment => [target.Object, assignment.Right],
      AssignmentExpression assignment => [assignment.Right],
      _ => []
    };
    foreach (var identifier in handed.OfType<Identifier>())
      if (this.ClassNamed(identifier.Name) is { } owner)
        owner.IsHandedOn = true;

    foreach (var child in node.ChildNodes)
      this.HandedOn(child);
  }

  /// <summary>
  /// Replaces every method with a parameter JSDoc states as a union - <c>string|uint8[]</c> - that a <c>typeof</c>,
  /// <c>Array.isArray</c> or <c>ArrayBuffer.isView</c> test of the body separates by a specialisation per alternative (#2744),
  /// each of which takes one alternative and folds the test. The one of the alternative the method of the base class takes
  /// replaces that method, and comes first; the others are methods of their own of the same key, whose functions
  /// are named with a <c>$</c> no name of the source has. A method without such a test,
  /// one a derived class overrides, and one that replaces a method of a base class none of whose alternatives that method takes
  /// stay one: the union is refused, never narrowed to one alternative.
  /// </summary>
  private void Specialise() {
    foreach (var owner in this._classes)
      foreach (var member in owner.Members.Where(member => member is { Member: MemberKind.Method, IsOverridden: false }).ToList()) {
        if (Union(member, this.ClassNamed) is not var (parameter, alternatives))
          continue;

        if (member.Overrides is { } inherited) {
          var position = member.Function.Params.ToList().FindIndex(declared => declared is Identifier { Name: var name } && name == parameter);
          var taken = inherited.Function.Params[position] is Identifier { Name: var named } && JsDoc.ParameterSpelling(inherited.Documentation, named) is { } spelling
            ? JsDoc.Stated(spelling, this.ClassNamed)?.Describe()
            : null;
          var matching = alternatives.FindIndex(alternative => JsDoc.Stated(alternative, this.ClassNamed)!.Describe() == taken);
          if (matching < 0)
            continue;

          alternatives.Insert(0, alternatives[matching]);
          alternatives.RemoveAt(matching + 1);
        }

        var specialised = alternatives.Select((alternative, index) => new Candidate(index == 0 ? member.Name : $"{member.Name}${index + 1}", member.Anchor, member.Function) {
          Class = owner, Member = member.Member, Key = member.Key, IsStatic = member.IsStatic, IsPublic = member.IsPublic, Documentation = member.Documentation,
          Problem = member.Problem, Hides = member.Hides, Overrides = index == 0 ? member.Overrides : null,
          Alternatives = new Dictionary<string, string> { [parameter] = alternative }
        }).ToList();
        owner.Members.InsertRange(owner.Members.IndexOf(member), specialised);
        owner.Members.Remove(member);
        this._candidates.InsertRange(this._candidates.IndexOf(member), specialised);
        this._candidates.Remove(member);
      }
  }

  /// <summary>
  /// The first parameter of a function that JSDoc states as a union no single type is, every alternative of which is a supported
  /// type of its own, and that a test of the body separates; with the alternatives, each of them nullable where the union admits
  /// <c>null</c> or <c>undefined</c>. <see langword="null"/> where no parameter is one.
  /// </summary>
  private static (string Parameter, List<string> Alternatives)? Union(Candidate function, System.Func<string, ClassModel?> classes) {
    foreach (var declared in function.Function.Params) {
      if (declared is not Identifier { Name: var name } || JsDoc.ParameterSpelling(function.Documentation, name) is not { } spelling || JsDoc.Stated(spelling, classes) is not null)
        continue;

      var alternatives = JsDoc.Alternatives(spelling);
      var present = alternatives.Where(alternative => alternative is not ("null" or "undefined")).ToList();
      if (present.Count != alternatives.Count)
        present = [.. present.Select(alternative => alternative + "|null")];

      if (present.Count < 2 || present.Exists(alternative => JsDoc.Stated(alternative, classes) is null)
          || present.Select(alternative => JsDoc.Stated(alternative, classes)!.Describe()).Distinct().Count() != present.Count || !Separates((Node)function.Function, name))
        continue;

      return (name, present);
    }

    return null;
  }

  /// <summary>Whether a node tests what a variable is: <c>typeof name</c>, <c>Array.isArray(name)</c> or <c>ArrayBuffer.isView(name)</c>.</summary>
  private static bool Separates(Node node, string name) => node switch {
    UnaryExpression { Operator: Operator.TypeOf, Argument: Identifier { Name: var tested } } when tested == name => true,
    CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" or "ArrayBuffer" }, Property: Identifier { Name: "isArray" or "isView" } }, Arguments: [Identifier { Name: var tested }] } when tested == name => true,
    _ => node.ChildNodes.Any(child => Separates(child, name))
  };

  /// <summary>
  /// Gives every class the class of the file it extends, refusing one that is no class of the file or
  /// a hierarchy that loops, and settles which methods override which: a method of a derived class
  /// replaces the method of its key of the nearest base class. A field or an accessor of a base class
  /// declared again, and a method with the key of a field or an accessor, is refused. A private member
  /// takes no part: its key is its class's own (<see cref="PrivateNames"/>).
  /// </summary>
  private void Hierarchy() {
    foreach (var owner in this._classes.Where(owner => owner.BaseName is not null)) {
      owner.Base = this.ClassNamed(owner.BaseName!) ?? this.Errors?.ByName.GetValueOrDefault(owner.BaseName!);
      if (owner.Base is null)
        owner.Problem ??= $"extends {owner.BaseName}, which is no class of the file";
      else if (owner.Base.Lineage.Contains(owner))
        (owner.Problem, owner.Base) = (owner.Problem ?? "a class that extends itself", null);
    }

    // The name an error gives itself is a field where the file stores and may see it (#3703): a class over a native error
    // holds the name of that one's prototype, "Error" or "TypeError", from its constructor on, and the stores of this.name and e.name write it.
    foreach (var owner in this._classes.Where(owner => owner.Base is { IsLibrary: true } && owner.Constructor is not null && this._errorNameObserved))
      owner.Fields.Insert(0, new ClassField("name", new Variable(ClassModel.IrName("name"), owner.Declaration, false),
        new StringLiteral(owner.Base!.Name, $"'{owner.Base.Name}'") { Range = owner.Declaration.Range, Location = owner.Declaration.Location }));

    // this.key = … of a key the class itself has a setter of is the setter, no field (#1368).
    foreach (var owner in this._classes)
      owner.Fields.RemoveAll(field => field.Initializer is null && !field.IsPrivate && owner.OwnMember(MemberKind.Setter, field.Key) is not null);

    foreach (var owner in this._classes.Where(owner => owner.Base is not null)) {
      var ancestors = owner.Base!.Lineage.ToList();
      foreach (var field in owner.Fields.ToList()) {
        if (field.IsPrivate || !ancestors.Any(ancestor => ancestor.OwnField(field.Key) is not null || ancestor.Members.Any(member => member.Key == field.Key && !member.IsStatic)))
          continue;

        // this.key = … of a key a base class has a setter of, and no field, calls the setter (#1368).
        if (field.Initializer is null && ancestors.All(ancestor => ancestor.OwnField(field.Key) is null)
            && ancestors.Any(ancestor => ancestor.OwnMember(MemberKind.Setter, field.Key) is not null)) {
          owner.Fields.Remove(field);
          continue;
        }

        if (field.Initializer is not null || ancestors.All(ancestor => ancestor.OwnField(field.Key) is null))
          owner.Problem ??= $"the member {field.Key} of a base class declared again";
        else
          owner.Fields.Remove(field);
      }

      foreach (var member in owner.Members.Where(member => !member.IsStatic && !member.Key.StartsWith('#'))) {
        var inherited = ancestors.SelectMany(ancestor => ancestor.Members).FirstOrDefault(other => other.Key == member.Key && !other.IsStatic);
        var field = ancestors.Select(ancestor => ancestor.OwnField(member.Key)).FirstOrDefault(found => found is not null);
        if (inherited is not null && member.Member == MemberKind.Method && inherited.Member == MemberKind.Method) {
          // A method of another number of parameters is a method of its own, which hides the inherited one: a call
          // that may reach it through a base class is refused at the call (#2371).
          if (member.Function.Params.Count != inherited.Function.Params.Count) {
            member.Hides = inherited;
          } else {
            member.Overrides = inherited;
            inherited.IsOverridden = true;
          }
        } else if (member.Member is MemberKind.Getter or MemberKind.Setter && inherited is not null && Nearer(inherited, field)
            && ancestors.SelectMany(ancestor => ancestor.Members).FirstOrDefault(other => other.Key == member.Key && other.Member == member.Member && !other.IsStatic) is { } replaced) {
          // A getter or a setter replaces the one of its key and kind of the nearest base class that has one (#1368); a pair stays a pair.
          member.Overrides = replaced;
          replaced.IsOverridden = true;
          if (Kinds(owner, member.Key) != Kinds(replaced.Class!, member.Key))
            owner.Problem ??= $"a getter or setter of {member.Key} that hides the other accessor of its base class";
        } else if (member.Member is MemberKind.Getter or MemberKind.Setter && inherited is null && field is not null) {
          // A getter and a setter over a field of a base class make the field a virtual property (#1402).
          var kinds = Kinds(owner, member.Key);
          if (field.IsDeclared)
            owner.Problem ??= $"an accessor of {member.Key} over a class field of its base class";
          else if (kinds != 3)
            owner.Problem ??= kinds == 1 ? $"a getter of {member.Key} without a setter over a field of its base class" : $"a setter of {member.Key} without a getter over a field of its base class";
          else {
            member.OverridesField = field;
            field.Accessors.Add(member);
          }
        } else if (inherited is not null || field is not null) {
          owner.Problem ??= member.Member is MemberKind.Getter or MemberKind.Setter && inherited is { Member: MemberKind.Getter or MemberKind.Setter }
            ? $"a getter or setter of {member.Key} that hides the other accessor of its base class"
            : $"the member {member.Key} of a base class declared again";
        }
      }
    }
  }

  /// <summary>Whether an inherited member is nearer to the class than a field of its key, which a class between declares accessors over (#1402); true without a field.</summary>
  private static bool Nearer(Candidate inherited, ClassField? field)
    => field is null || inherited.Class!.Base?.Lineage.Any(ancestor => ancestor.OwnField(field.Key) == field) == true;

  /// <summary>The accessors of a key a class declares itself: 1 for a getter, 2 for a setter, 3 for both.</summary>
  private static int Kinds(ClassModel owner, string key)
    => (owner.OwnMember(MemberKind.Getter, key) is null ? 0 : 1) | (owner.OwnMember(MemberKind.Setter, key) is null ? 0 : 2);

  /// <summary>
  /// Whether the top level may give a class a static member by assigning <c>Class.member</c>: a
  /// constructor function takes any, an ECMAScript 2015 class only one its body does not declare
  /// already and none of the own properties every class has - <c>name</c>, <c>length</c> and
  /// <c>prototype</c> are not writable there, which strict code reports as a TypeError (#2807).
  /// </summary>
  private static bool Settable(ClassModel owner, string member)
    => owner.Declaration is FunctionDeclaration
      || member is not ("name" or "length" or "prototype") && !owner.Statics.ContainsKey(member) && !owner.Members.Any(declared => declared.IsStatic && declared.Key == member);

  private ClassModel? ClassNamed(string name) => this._classes.FirstOrDefault(owner => owner.Name == name);


  /// <summary>
  /// Whether the file stores the name of an error, <c>x.name = '…'</c>, and something may see it (#3703): a read of a
  /// property name of anything but <c>this</c>, or the text of a caught error - <c>String(e)</c>, <c>e.toString()</c>, a
  /// template hole or a concatenation of a catch binding - and, where a name is not the class's own, a throw no
  /// <c>try</c> of its function catches, which may leave the module uncaught. Where none does, the store changes
  /// nothing that can be seen, and it is dropped; a class that names itself is named so by every backend.
  /// </summary>
  private static bool ErrorNameObserved(Program program) {
    var nodes = new List<Node>();
    void Gather(Node node) {
      nodes.Add(node);
      foreach (var child in node.ChildNodes)
        Gather(child);
    }

    Gather(program);
    // The classes over Error, by the names they extend.
    var bases = nodes.OfType<IClass>().Where(type => type.Id is not null && type.SuperClass is Identifier).ToDictionary(type => type.Id!.Name, type => ((Identifier)type.SuperClass!).Name, System.StringComparer.Ordinal);
    var errors = new HashSet<string>(System.StringComparer.Ordinal);
    while (bases.Keys.FirstOrDefault(name => !errors.Contains(name) && (bases[name] is "Error" or "RangeError" or "TypeError" || errors.Contains(bases[name]))) is { } found)
      errors.Add(found);

    nodes.Clear();
    var renamed = false;
    var stores = false;
    void Walk(Node node, string? owner) {
      nodes.Add(node);
      if (node is AssignmentExpression { Left: MemberExpression { Computed: false, Property: Identifier { Name: "name" } } stored } store
          && (stored.Object is not ThisExpression || owner is not null && errors.Contains(owner))) {
        stores = true;
        renamed |= stored.Object is not ThisExpression || store.Right is not StringLiteral { Value: var literal } || literal != owner;
      }

      var inner = node is IClass type ? type.Id?.Name : owner;
      foreach (var child in node.ChildNodes)
        Walk(child, inner);
    }

    Walk(program, null);
    if (!stores)
      return false;

    var stored = nodes.OfType<AssignmentExpression>().Select(assignment => assignment.Left).ToHashSet();
    var caught = nodes.OfType<CatchClause>().Select(clause => clause.Param).OfType<Identifier>().Select(binding => binding.Name).ToHashSet();
    bool Caught(Node node) => node is Identifier { Name: var name } && caught.Contains(name);
    return nodes.Any(node => node switch {
      MemberExpression { Computed: false, Property: Identifier { Name: "name" }, Object: not ThisExpression } read => !stored.Contains(read),
      ThrowStatement thrown => renamed && !Handled(program, thrown),
      CallExpression { Callee: Identifier { Name: "String" }, Arguments: [var argument] } => Caught(argument),
      CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "toString" }, Object: var target } } => Caught(target),
      TemplateLiteral template => template.Expressions.Any(Caught),
      BinaryExpression { Operator: Operator.Addition } joined => Caught(joined.Left) || Caught(joined.Right),
      _ => false
    });
  }

  /// <summary>Whether a try of the function a throw stands in catches it: the throw is in the block of a try with a catch.</summary>
  private static bool Handled(Node within, ThrowStatement thrown) {
    bool Inside(Node node, bool handled) {
      if (ReferenceEquals(node, thrown))
        return handled;

      if (node is IFunction && !ReferenceEquals(node, within))
        handled = false;

      foreach (var child in node.ChildNodes) {
        if (thrown.Range.Start < child.Range.Start || thrown.Range.End > child.Range.End)
          continue;

        return Inside(child, handled || node is TryStatement { Handler: not null } attempt && ReferenceEquals(child, attempt.Block));
      }

      return false;
    }

    return Inside(within, false);
  }

}
