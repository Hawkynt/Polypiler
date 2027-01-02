using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Finds the local functions that must share a variable of the function around them instead of working on a copy (#4869).
/// A local function is a function of the module that takes the values it reads as parameters and a variable it assigns by
/// reference, working on a copy it writes back when it returns. That is Kotlin's meaning as long as nothing else uses the
/// variable between the call and the return, and nothing keeps the copy. It is not where
/// <list type="bullet">
/// <item>a closure the function makes - a lambda that is a value, a callable reference, an object - may outlive the call
/// and uses a variable that is assigned anywhere: it would hold the copy;</item>
/// <item>the function calls code that may run a closure made outside it which uses the same variable, one of the two
/// assigning it: each would work on a storage of its own.</item>
/// </list>
/// Such a function is a closure itself, which captures the variable by reference. The lambda of a function that calls it at
/// once and keeps nothing, <c>forEach { }</c> of the library or a function of the program that only calls its parameter, is
/// part of the code around it, no closure.
/// </summary>
internal sealed class KotlinSharing {

  /// <summary>A variable, a parameter or a local function: what it is, and how many bodies are around its declaration.</summary>
  private sealed class Declared(int level, bool mutable = false, Body? function = null) {

    public int Level { get; } = level;

    public bool Mutable { get; } = mutable;

    /// <summary>The body of a local function; <see langword="null"/> for a variable.</summary>
    public Body? Function { get; } = function;

    public bool Assigned { get; set; }

    /// <summary>Whether it is used other than as the callee of a call, which lets a closure it holds go elsewhere.</summary>
    public bool Given { get; set; }

  }

  /// <summary>The body of a local function or a closure, and what it uses of the code around it.</summary>
  private sealed class Body(IReadOnlyList<Body> around, KFunction? function) {

    public IReadOnlyList<Body> Around { get; } = around;

    public KFunction? Function { get; } = function;

    /// <summary>The variable that holds a closure, <c>val add = { … }</c>: it goes nowhere else while that is only called.</summary>
    public Declared? Holder { get; init; }

    public HashSet<Declared> Used { get; } = [];

    public HashSet<Declared> Written { get; } = [];

    /// <summary>Whether it may call code that is not its own: a function value, a function or a class of the program.</summary>
    public bool CallsOut { get; set; }

  }

  /// <summary>
  /// The functions of the library that call a lambda before they return and keep it nowhere: the inline functions of
  /// <c>kotlin</c>, <c>kotlin.collections</c>, <c>kotlin.text</c>, <c>kotlin.io</c> and the like, and those of the collections that take a function.
  /// </summary>
  private static readonly HashSet<string> _immediate = new(StringComparer.Ordinal) {
    "all", "also", "any", "apply", "associate", "associateBy", "associateByTo", "associateTo", "associateWith", "associateWithTo", "binarySearchBy",
    "buildList", "buildMap", "buildSet", "buildString", "chunked", "computeIfAbsent", "computeIfPresent", "count", "distinctBy", "dropLastWhile",
    "dropWhile", "filter", "filterIndexed", "filterKeys", "filterNot", "filterTo", "filterValues", "find", "findLast", "first", "firstNotNullOf",
    "firstNotNullOfOrNull", "firstOrNull", "flatMap", "flatMapIndexed", "flatMapTo", "fold", "foldIndexed", "foldRight", "foldRightIndexed", "forEach",
    "forEachIndexed", "forEachLine", "getOrElse", "getOrPut", "groupBy", "groupByTo", "ifBlank", "ifEmpty", "indexOfFirst", "indexOfLast", "joinTo",
    "joinToString", "last", "lastOrNull", "let", "map", "mapCatching", "mapIndexed", "mapIndexedNotNull", "mapIndexedTo", "mapKeys", "mapNotNull", "mapNotNullTo",
    "mapTo", "mapValues", "maxBy", "maxByOrNull", "maxOf", "maxOfOrNull", "maxOfWith", "measureNanoTime", "measureTimeMillis", "merge", "minBy", "minByOrNull",
    "minOf", "minOfOrNull", "minOfWith", "none", "onEach", "onEachIndexed", "onFailure", "onSuccess", "partition", "recover", "recoverCatching", "reduce", "reduceIndexed",
    "reduceOrNull", "reduceRight", "removeAll", "removeIf", "repeat", "replace", "replaceAll", "require", "requireNotNull", "check", "checkNotNull", "retainAll", "run",
    "runCatching", "runningFold", "runningReduce", "scan", "single", "singleOrNull", "sortBy", "sortByDescending", "sortWith", "sortedBy", "sortedByDescending",
    "sortedWith", "sumBy", "sumOf", "synchronized", "takeIf", "takeLastWhile", "takeUnless", "takeWhile", "trim", "trimEnd", "trimStart", "use", "useLines", "windowed",
    "with", "zip", "zipWithNext", "Array", "BooleanArray", "ByteArray", "CharArray", "DoubleArray", "FloatArray", "IntArray", "List", "LongArray", "MutableList", "ShortArray"
  };

  /// <summary>The functions of the library whose result is evaluated later, when something reads it.</summary>
  private static readonly HashSet<string> _deferred = new(StringComparer.Ordinal) { "asSequence", "generateSequence", "lineSequence", "sequence", "sequenceOf" };

  /// <summary>The functions of the program that run without a call of their name: by an operator, a template, a <c>for</c> or a collection; an <c>infix</c> one stands as an operator too.</summary>
  private static readonly HashSet<string> _implicit = new(StringComparer.Ordinal) { "compareTo", "equals", "hashCode", "iterator", "toString" };

  private readonly ILookup<string, KFunction> _functions;

  /// <summary>The names of the classes, and of the properties and variables that may hold a function or run code when they are read.</summary>
  private readonly HashSet<string> _running = new(StringComparer.Ordinal);

  /// <summary>Whether the program declares a function that runs without a call of its name.</summary>
  private readonly bool _runsUnnamed;

  private readonly Dictionary<string, bool> _keeping = new(StringComparer.Ordinal);

  /// <summary>The name of the function <see cref="Keeping"/> looks into.</summary>
  private string? _deciding;

  private readonly Stack<Dictionary<string, Declared>> _scopes = new();
  private readonly List<Body> _around = [];
  private readonly List<Body> _bodies = [];

  private KotlinSharing(IReadOnlyList<KFile> files) {
    var declarations = files.SelectMany(file => file.Declarations).SelectMany(Nested).ToList();
    this._functions = declarations.OfType<KFunction>().ToLookup(function => function.Name, StringComparer.Ordinal);
    this._runsUnnamed = declarations.OfType<KFunction>().Any(function => function.Modifiers.Any(modifier => modifier is "operator" or "infix") || _implicit.Contains(function.Name));
    var aliases = declarations.OfType<KTypeAlias>().Select(alias => alias.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var declaration in declarations)
      switch (declaration) {
        case KClass type:
          this._running.Add(type.Name);
          this._running.UnionWith((type.Constructor ?? []).Where(parameter => MayBeFunction(parameter.Type, aliases)).Select(parameter => parameter.Name));
          break;
        case KProperty property when property.Getter is not null || property.Setter is not null || property.Delegate is not null || MayBeFunction(property.Type, aliases):
          this._running.Add(property.Name);
          break;
      }
  }

  /// <summary>The local functions of the files that are closures, for the reasons above.</summary>
  /// <param name="files">The files.</param>
  /// <returns>The declarations, by reference.</returns>
  public static IReadOnlySet<KFunction> Find(IReadOnlyList<KFile> files) {
    var sharing = new KotlinSharing(files);
    sharing._scopes.Push(new(StringComparer.Ordinal));
    foreach (var declaration in files.SelectMany(file => file.Declarations))
      sharing.Member(declaration);

    return sharing.Decide();
  }

  /// <summary>A declaration and those nested in it.</summary>
  private static IEnumerable<KDeclaration> Nested(KDeclaration declaration) => (declaration switch {
    KClass type => type.Members,
    KObject single => single.Members,
    _ => []
  }).SelectMany(Nested).Prepend(declaration);

  private static bool MayBeFunction(KTypeRef? type, IReadOnlySet<string>? aliases = null) => type is null || type.IsFunction || aliases?.Contains(type.Name) == true;

  #region Decision

  private HashSet<KFunction> Decide() {
    var closures = this._bodies.Where(body => body.Function is null).Select(body => (Body: body, Used: Reached(body, each => each.Used), Written: Reached(body, each => each.Written))).ToList();
    var shared = new HashSet<KFunction>(ReferenceEqualityComparer.Instance);
    // A local function calls those declared before it, which are decided first.
    foreach (var body in this._bodies)
      if (body.Function is { } function && (Keeps(body) || Meets(body) || Plain(body, function) && body.Used.Any(used => used.Function is { } called && shared.Contains(called.Function!))))
        shared.Add(function);

    return shared;

    // A closure of its own that may outlive the call and uses a variable of the code around that changes.
    bool Keeps(Body body) => closures.Any(closure => closure.Body.Around.Contains(body) && closure.Body.Holder is not { Given: false }
      && closure.Used.Any(used => Changes(used) && used.Level <= body.Around.Count));

    // A closure from elsewhere that the code it calls may run, and a variable the one writes and the other uses.
    bool Meets(Body body) {
      if (!CallsOut(body))
        return false;

      var (used, written) = (Reached(body, each => each.Used), Reached(body, each => each.Written));
      return closures.Any(closure => !closure.Body.Around.Contains(body) && (closure.Written.Any(used.Contains) || closure.Used.Any(written.Contains)));
    }

    // A function that can be a closure: no call of itself, no vararg, no default that reads a parameter.
    static bool Plain(Body body, KFunction function) => !body.Used.Any(used => used.Function == body) && !function.Parameters.Any(parameter => parameter.Vararg)
      && !function.Parameters.Select(parameter => parameter.Default).OfType<KExpression>().Any(value => KotlinAstWalker.Descendants(value).Select(pair => pair.Node).Prepend(value)
        .Any(node => node is KName { Name: var name } && function.Parameters.Any(parameter => parameter.Name == name)));
  }

  private static bool Changes(Declared variable) => variable is { Mutable: true, Assigned: true };

  /// <summary>Whether a body may call code that is not its own, itself or through the local functions it calls.</summary>
  private static bool CallsOut(Body body) => Called(body).Any(each => each.CallsOut);

  /// <summary>The variables a body uses or writes, itself or through the local functions it calls.</summary>
  private static HashSet<Declared> Reached(Body body, Func<Body, HashSet<Declared>> of) => [.. Called(body).SelectMany(of).Where(Changes)];

  /// <summary>A body and the local functions it calls, those they call included.</summary>
  private static List<Body> Called(Body body) {
    var found = new List<Body> { body };
    for (var index = 0; index < found.Count; ++index)
      found.AddRange(found[index].Used.Select(used => used.Function).OfType<Body>().Where(each => !found.Contains(each)).Distinct().ToList());

    return found;
  }

  #endregion

  #region Names

  private Declared Declare(string name, bool mutable = false) => this._scopes.Peek()[name] = new Declared(this._around.Count, mutable);

  /// <summary>The local function of a name is found before a variable, as a call finds it.</summary>
  private static string FunctionKey(string name) => name + "()";

  private Declared? Find(string name) => this._scopes.Select(scope => scope.GetValueOrDefault(name)).FirstOrDefault(found => found is not null);

  /// <summary>A use of a declaration, by each body it is declared outside of.</summary>
  private void Use(Declared declared, bool written = false) {
    declared.Assigned |= written;
    foreach (var body in this._around.Skip(declared.Level)) {
      body.Used.Add(declared);
      if (written)
        body.Written.Add(declared);
    }
  }

  private void CallOut() {
    foreach (var body in this._around)
      body.CallsOut = true;
  }

  private void Scoped(Action step) {
    this._scopes.Push(new(StringComparer.Ordinal));
    step();
    this._scopes.Pop();
  }

  /// <summary>Walks a body: a closure, or a local function.</summary>
  private void Within(Body body, Action step) {
    this._bodies.Add(body);
    this._around.Add(body);
    this.Scoped(step);
    this._around.RemoveAt(this._around.Count - 1);
  }

  private void Closure(Action step, Declared? holder = null) => this.Within(new Body([.. this._around], null) { Holder = holder }, step);

  #endregion

  #region Walk

  private void Member(KDeclaration declaration) {
    switch (declaration) {
      case KClass type:
        foreach (var value in (type.Constructor ?? []).Select(parameter => parameter.Default).OfType<KExpression>()
            .Concat(type.Supertypes.SelectMany(super => super.Arguments ?? [])).Concat(type.Entries.SelectMany(entry => entry.Arguments)))
          this.Visit(value);

        foreach (var member in type.Members)
          this.Member(member);

        break;
      case KObject single:
        foreach (var value in single.Supertypes.SelectMany(super => super.Arguments ?? []))
          this.Visit(value);

        foreach (var member in single.Members)
          this.Member(member);

        break;
      case KFunction function:
        this.Scoped(() => this.Function(function));
        break;
      default:
        this.Visit(declaration);
        break;
    }
  }

  private void Function(KFunction function) {
    foreach (var parameter in function.Parameters) {
      if (parameter.Default is { } value)
        this.Visit(value);

      this.Declare(parameter.Name);
    }

    if (function.Body is { } body)
      this.Visit(body);

    if (function.Expression is { } expression)
      this.Visit(expression);
  }

  private void Visit(KNode node) {
    switch (node) {
      case KName name:
        if (this._running.Contains(name.Name))
          this.CallOut();

        if (this.Find(name.Name) is { } read) {
          read.Given = true;
          this.Use(read);
        }

        break;
      case KMember member:
        if (this._running.Contains(member.Name))
          this.CallOut();

        this.Visit(member.Receiver);
        break;
      case KAssignment { Target: KName target } assignment:
        this.Visit(assignment.Value);
        this.Write(target);
        break;
      case KPrefix { Operator: "++" or "--", Operand: KName stepped }:
        this.Write(stepped);
        break;
      case KPostfix { Operator: "++" or "--", Operand: KName stepped }:
        this.Write(stepped);
        break;
      case KCall call:
        this.Call(call);
        break;
      case KLambda or KReference:
        this.Value((KExpression)node, null);
        break;
      case KObjectExpression value:
        foreach (var argument in value.Supertypes.SelectMany(super => super.Arguments ?? []))
          this.Visit(argument);

        this.Closure(() => {
          foreach (var member in value.Members)
            this.Member(member);
        });
        break;
      case KVariable variable: {
        // The variable is in scope after its initializer; a closure it holds goes no further than it does.
        var held = new Declared(this._around.Count, variable.Mutable);
        if (variable is { Mutable: false, Initializer: KLambda or KReference })
          this.Value(variable.Initializer, held);
        else if (variable.Initializer is { } initializer)
          this.Visit(initializer);

        if (variable.Delegate is { } provider)
          this.Visit(provider);

        this._scopes.Peek()[variable.Name] = held;
        break;
      }
      case KDestructuring destructuring:
        this.Visit(destructuring.Initializer);
        foreach (var name in destructuring.Names)
          this.Declare(name, destructuring.Mutable);

        break;
      case KFor loop:
        this.Visit(loop.Range);
        this.Scoped(() => {
          foreach (var name in loop.Names.Append(loop.Variable))
            this.Declare(name);

          this.Visit(loop.Body);
        });
        break;
      case KCatch clause:
        this.Scoped(() => {
          this.Declare(clause.Name);
          this.Visit(clause.Body);
        });
        break;
      case KWhenVariable variable:
        this.Visit(variable.Value);
        this.Declare(variable.Name);
        break;
      case KLocalFunction { Function: var function }: {
        var body = new Body([.. this._around], function) { CallsOut = this._runsUnnamed };
        this._scopes.Peek()[FunctionKey(function.Name)] = new Declared(this._around.Count, function: body);
        this.Within(body, () => this.Function(function));
        break;
      }
      case KLocalClass { Class: var type }:
        // It reads no variable of the function; its own functions are walked as those of any class.
        this.Scoped(() => this.Member(type));
        break;
      case KBlock or KWhen or KDoWhile:
        this.Scoped(() => this.Children(node));
        break;
      default:
        this.Children(node);
        break;
    }
  }

  private void Children(KNode node) {
    foreach (var child in KotlinAstWalker.Children(node))
      this.Visit(child);
  }

  private void Write(KName name) {
    if (this._running.Contains(name.Name))
      this.CallOut();

    if (this.Find(name.Name) is { } written)
      this.Use(written, written: true);
  }

  /// <summary>A lambda or a callable reference as a value: a closure.</summary>
  private void Value(KExpression value, Declared? holder) => this.Closure(() => this.Inlined(value), holder);

  /// <summary>A lambda or a callable reference where it is called: part of the code around it.</summary>
  private void Inlined(KExpression value) {
    if (value is KLambda lambda) {
      this.Scoped(() => {
        foreach (var name in lambda.Parameters.Count == 0 ? ["it"] : lambda.Parameters.SelectMany(parameter => parameter.Destructured.Append(parameter.Name)))
          this.Declare(name);

        foreach (var statement in lambda.Body)
          this.Visit(statement);
      });
      return;
    }

    var reference = (KReference)value;
    if (reference.Receiver is { } receiver)
      this.Visit(receiver);

    if (this.Find(FunctionKey(reference.Name)) is { } function && reference.Receiver is null)
      this.Use(function);
    else
      this.CallOut();
  }

  private void Call(KCall call) {
    var name = call.Callee switch { KName plain => plain.Name, KMember member => member.Name, _ => null };
    var local = call.Callee is KName ? this.Find(FunctionKey(name!)) ?? this.Find(name!) : null;
    if (local is not null) {
      this.Use(local);
      if (local.Function is null)
        this.CallOut();
    } else if (call.Callee is KMember { Name: "invoke", Receiver: KName invoked } && this.Find(invoked.Name) is { } held) {
      this.Use(held);
      this.CallOut();
    } else {
      if (name is null || this._functions.Contains(name) || this._running.Contains(name))
        this.CallOut();

      switch (call.Callee) {
        case KMember member:
          this.Visit(member.Receiver);
          break;
        case KLambda lambda:
          this.Inlined(lambda);
          break;
        case not KName:
          this.Visit(call.Callee);
          break;
      }
    }

    var atOnce = local is null && name is not null && !this.Keeping(name) && !(call.Callee is KMember { Receiver: var source } && Later(source));
    foreach (var argument in call.Trailing is { } trailing ? call.Arguments.Append(trailing) : call.Arguments) {
      var value = argument is KNamedArgument named ? named.Value : argument;
      if (atOnce && value is (KLambda or KReference)) {
        this.Inlined(value);
        continue;
      }

      // A variable given to a function that calls its argument may be a closure from elsewhere.
      if (atOnce && value is (KName or KMember))
        this.CallOut();

      this.Visit(value);
    }
  }

  /// <summary>Whether a chain of calls begins with one whose lambdas run when its result is read.</summary>
  private static bool Later(KExpression source) => source switch {
    KCall { Callee: KName { Name: var name } } => _deferred.Contains(name),
    KCall { Callee: KMember member } => _deferred.Contains(member.Name) || Later(member.Receiver),
    KMember member => Later(member.Receiver),
    _ => false
  };

  /// <summary>Whether a function called by a name may keep a function it is given: one of the library not known to call it at once, or one of the program that does more than call it.</summary>
  private bool Keeping(string name) {
    if (this._running.Contains(name))
      return true;

    if (!this._functions.Contains(name))
      return !_immediate.Contains(name);

    // Handing the parameter on to itself keeps nothing more; functions that call each other are taken to keep it.
    if (name == this._deciding)
      return false;

    if (this._keeping.TryGetValue(name, out var known))
      return known;

    var outer = this._deciding;
    this._deciding = name;
    this._keeping[name] = true;
    var keeping = this._functions[name].Any(function => function.Body is null && function.Expression is null
      || function.Parameters.Any(parameter => MayBeFunction(parameter.Type) && this.Keeps(function, parameter.Name)));
    this._deciding = outer;
    return this._keeping[name] = keeping;
  }

  /// <summary>Whether code uses a parameter other than to call it where it stands, or to hand it to a function that does.</summary>
  private bool Keeps(KNode node, string parameter) => node switch {
    KName name => name.Name == parameter,
    KLambda or KReference or KObjectExpression or KLocalFunction or KLocalClass => KotlinAstWalker.Descendants(node).Any(pair => pair.Node is KName name && name.Name == parameter),
    KCall call => this.KeepsCalled(call, parameter),
    _ => KotlinAstWalker.Children(node).Any(child => this.Keeps(child, parameter))
  };

  private bool KeepsCalled(KCall call, string parameter) {
    var (name, receiver) = call.Callee switch {
      KName plain => (plain.Name, (KExpression?)null),
      KMember { Name: "invoke", Receiver: KName } member => (member.Name, null),
      KMember member => (member.Name, member.Receiver),
      _ => ("", call.Callee)
    };
    if (receiver is not null && this.Keeps(receiver, parameter))
      return true;

    var atOnce = name.Length > 0 && !this.Keeping(name) && !(receiver is not null && Later(receiver));
    return (call.Trailing is { } trailing ? call.Arguments.Append(trailing) : call.Arguments).Select(argument => argument is KNamedArgument named ? named.Value : argument)
      .Any(value => value switch {
        KName when atOnce => false,
        KLambda lambda when atOnce => lambda.Body.Any(statement => this.Keeps(statement, parameter)),
        _ => this.Keeps(value, parameter)
      });
  }

  #endregion

}
