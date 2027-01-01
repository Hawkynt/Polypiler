using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Which slices the functions of a package make for their caller, and which of their parameters they keep, write or give
/// back (#3906). A slice, or the pointer to one, is kept where another variable, a field, an element, a closure, a method
/// or a function nobody knows may still have it. Variables count by name, all of one name in a function together.
/// </summary>
internal sealed class GoOwnedSlices {

  /// <summary>What becomes of the value of an expression.</summary>
  private enum Use { Read, Kept, Returned }

  /// <summary>What a call does with its arguments, by their places.</summary>
  /// <param name="Kept">The parameters somebody may have behind the call.</param>
  /// <param name="Written">The parameters whose elements it writes.</param>
  /// <param name="Returned">The parameters its result may be.</param>
  /// <param name="Makes">Whether its result is a slice it has made, or one of <paramref name="Returned"/>.</param>
  /// <param name="IsQuiet">Whether it writes nothing else and calls nothing that does.</param>
  /// <param name="Stores">The types of the elements it may write that somebody else has a slice of, besides those of <paramref name="Written"/>: <see cref="GoStoredTypes"/>.</param>
  internal sealed record Effect(IReadOnlySet<int> Kept, IReadOnlySet<int> Written, IReadOnlySet<int> Returned, bool Makes, bool IsQuiet, IReadOnlySet<string> Stores) {

    public static Effect None { get; } = new(new HashSet<int>(), new HashSet<int>(), new HashSet<int>(), true, true, new HashSet<string>());

    public bool Is(Effect other) => this.Makes == other.Makes && this.IsQuiet == other.IsQuiet && this.Stores.SetEquals(other.Stores) && this.Kept.SetEquals(other.Kept) && this.Written.SetEquals(other.Written) && this.Returned.SetEquals(other.Returned);

    /// <summary>What a call does that is one of two, nobody knows which.</summary>
    /// <param name="other">The other call.</param>
    public Effect Or(Effect other) => new(this.Kept.Union(other.Kept).ToHashSet(), this.Written.Union(other.Written).ToHashSet(), this.Returned.Union(other.Returned).ToHashSet(), this.Makes && other.Makes, this.IsQuiet && other.IsQuiet, this.Stores.Union(other.Stores).ToHashSet(StringComparer.Ordinal));

  }

  private static readonly HashSet<string> _conversions = new(StringComparer.Ordinal) { "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "bool", "string", "len", "cap", "min", "max", "make" };

  /// <summary>The packages whose functions write nothing and keep no slice, but for those whose name starts with <c>Append</c>.</summary>
  private static readonly HashSet<string> _packages = new(StringComparer.Ordinal) { "math", "bits", "strconv", "strings", "utf8", "utf16", "unicode" };

  private static readonly HashSet<string> _readers = new(StringComparer.Ordinal) { "Clone", "Equal", "Index", "Contains" };

  private readonly Dictionary<string, Effect> _effects = new(StringComparer.Ordinal);

  /// <summary>The names of the fields and the methods of the package.</summary>
  private readonly HashSet<string> _members;

  /// <summary>What a call of a method does, by the name: of all methods of the package that have it.</summary>
  private readonly Dictionary<string, Effect> _methods = new(StringComparer.Ordinal);

  private readonly HashSet<string> _walksFunctions;

  private readonly Dictionary<string, List<GoFuncDecl>> _functionBodies;

  private readonly Dictionary<string, List<GoFuncDecl>> _methodBodies;

  private readonly HashSet<string> _globals;

  private readonly GoStoredTypes _types;

  /// <summary>Whether a place that is no element of a slice may be memory of one: a slice of an array in a field, the address of an element.</summary>
  private readonly bool _sharesPlaces;

  /// <summary>Looks at the functions of a package until nothing more is found of them.</summary>
  /// <param name="tree">The package.</param>
  /// <param name="parts">The functions that give a part of their first parameter and do nothing else, which are no functions of the package yet.</param>
  public GoOwnedSlices(GoFile tree, IEnumerable<string>? parts = null) {
    this._globals = tree.Declarations.OfType<GoVarDecl>().SelectMany(variable => variable.Spec.Names).ToHashSet(StringComparer.Ordinal);
    this._functionBodies = tree.Declarations.OfType<GoFuncDecl>().Where(function => function.Receiver is null).GroupBy(function => function.Name, StringComparer.Ordinal).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
    foreach (var name in this._functionBodies.Keys)
      this._effects[name] = Effect.None;

    this._types = new(tree);
    this._sharesPlaces = SharesPlaces(tree);
    this._members = tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).SelectMany(node => node switch { GoField field => field.Names, GoFuncDecl { Receiver: not null } method => [method.Name], _ => [] }).ToHashSet(StringComparer.Ordinal);
    foreach (var part in parts ?? [])
      this._effects[part] = Effect.None with { Returned = new HashSet<int> { 0 } };

    this._walksFunctions = WalksFunctions(tree);
    this._methodBodies = Methods(tree);
    foreach (var name in this._methodBodies.Keys)
      this._methods[name] = Effect.None;

    // Behind the first round only those that name something more was found of.
    var known = this._functionBodies.Select(pair => (pair.Key, pair.Value, this._effects)).Concat(this._methodBodies.Select(pair => (pair.Key, pair.Value, this._methods))).ToList();
    for (HashSet<string>? changed = null; changed is not { Count: 0 };) {
      var found = new HashSet<string>(StringComparer.Ordinal);
      foreach (var (name, bodies, effects) in known) {
        if (changed is not null && !bodies.Any(body => this.WalkOf(body).Named.Overlaps(changed)))
          continue;

        var effect = bodies.Select(body => this.Of(body).Effect()).Aggregate((all, one) => all.Or(one));
        if (effect.Is(effects[name]))
          continue;

        effects[name] = effect;
        found.Add(name);
      }

      changed = found;
    }
  }

  /// <summary>What a function names, whatever the functions it calls do.</summary>
  /// <param name="Declared">The names it declares.</param>
  /// <param name="Shared">The variables that are sliced or whose address is taken.</param>
  /// <param name="Named">The names it reads or selects.</param>
  private sealed record Walk(IReadOnlyList<string> Declared, IReadOnlySet<string> Shared, IReadOnlySet<string> Named) {

    public static Walk Of(GoFuncDecl function) {
      var (declared, shared, named) = (new List<string>(), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
      foreach (var node in GoSyntaxRewriter.DescendantsAndSelf(function.Body)) {
        declared.AddRange(Function.Declared(node));
        switch (node) {
          case GoSliceExpr { Target: var sliced } when Root(sliced) is { } name:
            shared.Add(name);
            break;
          case GoUnary { Op: "&", Operand: var pointed } when Root(pointed) is { } name:
            shared.Add(name);
            break;
          case GoIdent { Name: var read }:
            named.Add(read);
            break;
          case GoSelector { Name: var selected }:
            named.Add(selected);
            break;
        }
      }

      return new(declared, shared, named);
    }

    /// <summary>The variable a place is in: <c>m</c> for <c>m[i].f</c>.</summary>
    private static string? Root(GoExpr place) => place switch {
      GoIdent { Name: var name } => name,
      GoIndex { Target: var whole } => Root(whole),
      GoSelector { Target: var whole } => Root(whole),
      _ => null
    };

  }

  private readonly Dictionary<GoFuncDecl, Walk> _walks = new(ReferenceEqualityComparer.Instance);

  private readonly Dictionary<GoFuncDecl, GoStoredTypes.Scope> _scopes = new(ReferenceEqualityComparer.Instance);

  private GoStoredTypes.Scope ScopeOf(GoFuncDecl function) {
    if (!this._scopes.TryGetValue(function, out var scope))
      this._scopes[function] = scope = this._types.Of(function);

    return scope;
  }

  private Walk WalkOf(GoFuncDecl function) {
    if (!this._walks.TryGetValue(function, out var walk))
      this._walks[function] = walk = Walk.Of(function);

    return walk;
  }

  private static bool SharesPlaces(GoFile tree) {
    var nodes = tree.Declarations.Where(declaration => !declaration.IsHelper).SelectMany(GoSyntaxRewriter.DescendantsAndSelf).ToList();
    var types = tree.Declarations.OfType<GoTypeDecl>().Where(type => type.Declared is GoArrayType { Length: not null }).Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
    bool IsArray(GoExpr? type) => type is GoArrayType { Length: not null } || type is GoIdent { Name: var name } && types.Contains(name);

    // What a variable of the package is given by a call may be an array.
    var places = nodes.OfType<GoField>().Where(field => IsArray(field.FieldType)).SelectMany(field => field.Names)
      .Concat(tree.Declarations.OfType<GoVarDecl>().Where(variable => IsArray(variable.Spec.SpecType) || variable.Spec is { SpecType: null, Values: var values } && values.Any(value => value is GoCall || value is GoComposite { LiteralType: var type } && IsArray(type))).SelectMany(variable => variable.Spec.Names)).ToHashSet(StringComparer.Ordinal);
    var hasRows = nodes.Any(node => node is GoArrayType { Element: var element } && IsArray(element));
    return nodes.Any(node => node switch {
      GoUnary { Op: "&", Operand: GoIndex } => true,
      GoSliceExpr { Target: GoIndex } => hasRows,
      GoSliceExpr { Target: GoSelector { Name: var name } } => places.Contains(name),
      GoUnary { Op: "&", Operand: GoSelector { Name: var name } } => places.Contains(name),
      GoSliceExpr { Target: GoIdent { Name: var name } } => places.Contains(name),
      GoUnary { Op: "&", Operand: GoIdent { Name: var name } } => places.Contains(name),
      _ => false
    });
  }

  /// <summary>The fields that may be functions a loop walks, and <c>[]</c> where the elements of a slice or a map may be.</summary>
  private static HashSet<string> WalksFunctions(GoFile tree) {
    static bool IsFunction(GoExpr type) => type is GoFuncType or GoSelector or GoInstance or GoIndex;
    var nodes = tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).ToList();
    var names = nodes.OfType<GoField>().Where(field => IsFunction(field.FieldType)).SelectMany(field => field.Names).ToHashSet(StringComparer.Ordinal);
    if (nodes.Any(node => node is GoArrayType { Element: var element } && IsFunction(element) || node is GoMapType { Value: var value } && IsFunction(value)))
      names.Add("[]");

    return names;
  }

  /// <summary>The methods by their names, without a name a field has or an interface of which somebody else may have written a type.</summary>
  private static Dictionary<string, List<GoFuncDecl>> Methods(GoFile tree) {
    var types = tree.Declarations.OfType<GoTypeDecl>().Select(type => type.Declared).ToList();
    var others = types.OfType<GoStructType>().SelectMany(type => type.Fields).Concat(types.OfType<GoInterfaceType>().SelectMany(type => type.Methods.Where(method => method.Names.Any(name => char.IsUpper(name[0]))))).SelectMany(field => field.Names).ToHashSet(StringComparer.Ordinal);
    return tree.Declarations.OfType<GoFuncDecl>().Where(function => function.Receiver is not null && !others.Contains(function.Name)).GroupBy(method => method.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
  }

  /// <summary>What one function does with its variables.</summary>
  /// <param name="function">A function or a method of the package, also one rewritten since.</param>
  public Function Of(GoFuncDecl function) => new(this, function);

  /// <summary>Whether an expression makes a copy of a slice, of all it has: <c>slices.Clone(x)</c>, <c>append([]T{}, x...)</c>.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="source">What is copied.</param>
  public static bool IsCopy(GoExpr expression, out GoExpr source) {
    source = expression switch {
      GoCall { Callee: GoSelector { Name: "Clone", Target: GoIdent { Name: "slices" } }, Arguments: [var cloned] } => cloned,
      GoCall { Callee: GoIdent { Name: "append" }, Spread: true, Arguments: [GoComposite { Elements.Count: 0 }, var appended] } => appended,
      _ => expression
    };
    return !ReferenceEquals(source, expression);
  }

  /// <summary>Whether a function reads the slice it is given at a place and nothing more: it is written nowhere, kept by nobody and not given back.</summary>
  /// <param name="call">The call.</param>
  /// <param name="argument">The place of the argument.</param>
  /// <param name="function">The function the call stands in.</param>
  public bool OnlyReads(GoCall call, int argument, Function function)
    => this.Known(call, function) is { IsQuiet: true } effect && !effect.Kept.Contains(argument) && !effect.Written.Contains(argument) && !effect.Returned.Contains(argument);

  /// <summary>The functions of the package a call may run; none where one may be of somebody else.</summary>
  /// <param name="call">The call.</param>
  /// <param name="function">The function the call stands in.</param>
  public IReadOnlyList<GoFuncDecl> Bodies(GoCall call, Function function) => Callee(call) switch {
    GoIdent { Name: var name } when !function.Declares(name) => this._functionBodies.GetValueOrDefault(name) ?? [],
    GoSelector { Name: var name, Target: var target } when !char.IsUpper(name[0]) || function.IsReceiver(target) => this._methodBodies.GetValueOrDefault(name) ?? [],
    _ => []
  };

  private static GoExpr Callee(GoCall call) => call.Callee switch { GoInstance instance => instance.Target, GoIndex { Target: var generic } => generic, _ => call.Callee };

  private Effect? Known(GoCall call, Function function) => Callee(call) switch {
    GoIdent { Name: var name } when !function.Declares(name) => this._effects.GetValueOrDefault(name),
    // No type of another package has a method in lower case that can be called here, and the receiver is one of this package.
    GoSelector { Name: var name, Target: var target } when this._methods.TryGetValue(name, out var effect) => !char.IsUpper(name[0]) || function.IsReceiver(target) ? effect : effect.Or(Foreign(call)),
    _ => null
  };

  /// <summary>What a method of the standard library may do with its arguments: keep and write them.</summary>
  private static Effect Foreign(GoCall call) {
    var all = Enumerable.Range(0, call.Arguments.Count).ToHashSet();
    return new(all, all, new HashSet<int>(), false, false, new HashSet<string>());
  }

  /// <summary>A function and what its statements do with the slices its variables hold.</summary>
  internal sealed class Function {

    private readonly GoOwnedSlices _package;

    private readonly IReadOnlyList<string> _parameters;

    /// <summary>The declared names, and what each is given; <see langword="null"/> for a value nothing is known of.</summary>
    private readonly Dictionary<string, List<GoExpr?>> _values = new(StringComparer.Ordinal);

    private readonly HashSet<string> _kept = new(StringComparer.Ordinal);

    private readonly HashSet<string> _written = new(StringComparer.Ordinal);

    private readonly HashSet<string> _returned = new(StringComparer.Ordinal);

    /// <summary>The parameters whose type is no function's.</summary>
    private readonly HashSet<string> _data = new(StringComparer.Ordinal);

    /// <summary>The variables a loop walks, which may be functions.</summary>
    private readonly HashSet<string> _walked = new(StringComparer.Ordinal);

    private readonly List<GoExpr> _results = [];

    private bool _isQuiet = true;

    private bool _makes = true;

    /// <summary>The types of the elements that are written where somebody else may have a slice of them.</summary>
    private readonly HashSet<string> _stores = new(StringComparer.Ordinal);

    /// <summary>The types of the variables.</summary>
    private readonly GoStoredTypes.Scope _scope;

    /// <summary>The variables that get another value.</summary>
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);

    /// <summary>The function the statements are a part of; <see langword="null"/> for a whole one.</summary>
    private readonly Function? _whole;

    private readonly string? _receiver;

    /// <summary>The parameters that are slices.</summary>
    private readonly HashSet<string> _slices;

    /// <summary>The variables that are sliced or whose address is taken: an array among them is memory of a slice.</summary>
    private readonly IReadOnlySet<string> _shared;

    public Function(GoOwnedSlices package, GoFuncDecl function) {
      (this._package, this._scope) = (package, package.ScopeOf(function));
      this._parameters = [.. function.Signature.Parameters.SelectMany(parameter => parameter.Names)];
      foreach (var parameter in this._parameters)
        this._values[parameter] = [];

      this._slices = function.Signature.Parameters.Where(parameter => parameter.FieldType is GoArrayType { Length: null }).SelectMany(parameter => parameter.Names).ToHashSet(StringComparer.Ordinal);
      var walk = package.WalkOf(function);
      this._shared = walk.Shared;
      this._receiver = function.Receiver is { Names: [var receiver] } && !walk.Declared.Contains(receiver) && !this._parameters.Contains(receiver) ? receiver : null;

      this._data.UnionWith(function.Signature.Parameters.Where(parameter => parameter.FieldType is GoArrayType or GoStar or GoMapType or GoIdent { Name: "string" or "int" or "int32" or "int64" }).SelectMany(parameter => parameter.Names));
      foreach (var name in function.Receiver?.Names ?? [])
        this.Give(name, null);

      this._makes = function.Signature.Results is [{ Names.Count: 0 }];
      foreach (var name in walk.Declared)
        this._values.TryAdd(name, []);

      this.Block(function.Body.Statements);
    }

    public bool Declares(string name) => this._values.ContainsKey(name);

    /// <summary>Whether an expression is the receiver of the method, which nothing else is named like.</summary>
    public bool IsReceiver(GoExpr expression) => expression is GoIdent { Name: var name } && name == this._receiver;

    /// <summary>How often a name is declared.</summary>
    public static int Declarations(GoNode node, string name) => GoSyntaxRewriter.DescendantsAndSelf(node).SelectMany(Declared).Count(declared => declared == name);

    /// <summary>What a call of the function does with its arguments.</summary>
    public Effect Effect() {
      var written = new HashSet<int>();
      var isQuiet = this._isQuiet && this._walked.All(name => this.IsData(name));
      foreach (var name in this._written)
        if (this.PlaceOf(name) is >= 0 and var place)
          written.Add(place);
        else
          isQuiet &= this.Owners(new GoIdent(name)) is not null;

      // A list that is given the slice of another holder has that one as well.
      var kept = this.Places([.. this._kept, .. this._parameters.Where(name => this._values[name].Count > 0 && this.Owners(new GoIdent(name)) is null)]);
      return new(kept, written, this.Places(this._returned), this._makes && this._results.All(result => this.Owners(result) is not null), isQuiet, this.StoresElsewhere(name => this.PlaceOf(name) >= 0 || this.IsNew(new GoIdent(name))));
    }

    /// <summary>The types of the elements that are written where somebody else may have a slice of them.</summary>
    /// <param name="isKnown">Whether what is written by a name is no matter.</param>
    private HashSet<string> StoresElsewhere(Func<string, bool> isKnown) {
      var stores = new HashSet<string>(this._stores, StringComparer.Ordinal);
      if (this._walked.Any(name => !this.IsData(name)))
        stores.Add(GoStoredTypes.Any);

      stores.UnionWith(this._written.Select(name => new GoIdent(name)).Where(name => !isKnown(name.Name) && this.Own(name) is null).Select(this._scope.StoredInto).OfType<string>());
      return stores;
    }

    /// <summary>A place somebody may have a slice of gets another value.</summary>
    private void StoresAs(GoExpr place) {
      if (this._scope.StoredAs(place) is { } stored)
        this._stores.Add(stored);
    }

    private void Stores(bool isElsewhere) {
      if (isElsewhere)
        this._stores.Add(GoStoredTypes.Any);
    }

    /// <summary>The <see cref="Owners"/> of a slice that is no caller's either; <see langword="null"/> for any other.</summary>
    private IReadOnlySet<string>? Own(GoExpr slice) => this.Owners(slice) is { } owners && !owners.Overlaps(this._parameters) ? owners : null;

    /// <summary>
    /// Whether statements only read a variable that is part of a slice, while nothing writes that slice: then the variable
    /// need not hold a copy.
    /// </summary>
    /// <param name="statements">All statements that can name the variable.</param>
    /// <param name="name">The variable.</param>
    /// <param name="source">The slice.</param>
    /// <param name="element">The type of its elements, a scalar one.</param>
    public bool OnlyReads(IEnumerable<GoStmt> statements, string name, GoExpr source, string element) {
      var part = new Function(this);
      part.Block(statements);
      if (part._kept.Contains(name) || part._written.Contains(name) || part._returned.Contains(name))
        return false;

      // What one variable alone holds is written by its name; anything else by whoever writes what is not its own.
      return this.Own(source) is { } owners
        ? !part._changed.Overlaps(owners) && !part._written.Any(written => this.Owners(new GoIdent(written)) is { } others && others.Overlaps(owners))
        : IsPath(source) && !part.StoresElsewhere(written => statements.Any(statement => Declarations(statement, written) > 0) && this.IsNew(new GoIdent(written))).Any(stored => stored is GoStoredTypes.Any || stored == element);
    }

    /// <summary>Whether a slice is one the function has made, whoever has it by now.</summary>
    private bool IsNew(GoExpr slice) => this.Owns(slice, new(StringComparer.Ordinal), true);

    /// <summary>Whether an expression is a place, or a piece of the slice there.</summary>
    private static bool IsPath(GoExpr source) => source switch {
      GoIdent => true,
      GoStar { Operand: var pointer } => IsPath(pointer),
      GoSelector { Target: var target } => IsPath(target),
      GoIndex { Target: var target } => IsPath(target),
      GoSliceExpr { Target: var target } => IsPath(target),
      _ => false
    };

    /// <summary>
    /// The variables of the function a slice belongs to that somebody has made for it alone, none for one no variable
    /// holds; <see langword="null"/> where somebody else may have it.
    /// </summary>
    /// <param name="slice">The slice, or the pointer to one.</param>
    public IReadOnlySet<string>? Owners(GoExpr slice) {
      if (this._whole is { } whole)
        return whole.Owners(slice);

      var owners = new HashSet<string>(StringComparer.Ordinal);
      return this.Owns(slice, owners) ? owners : null;
    }

    /// <summary>Whether expressions write nothing, keep nothing and call nothing that does.</summary>
    /// <param name="expressions">Expressions of the function.</param>
    public bool IsQuiet(IEnumerable<GoExpr> expressions) {
      var part = new Function(this);
      foreach (var expression in expressions)
        part.Value(expression, Use.Read);

      return part is { _isQuiet: true, _written.Count: 0 };
    }

    private Function(Function whole) {
      (this._whole, this._package, this._scope, this._parameters, this._receiver, this._shared, this._slices) = (whole, whole._package, whole._scope, whole._parameters, whole._receiver, whole._shared, whole._slices);
      foreach (var (name, values) in whole._values)
        this._values[name] = [.. values];

      this._data.UnionWith(whole._data);
    }

    private HashSet<int> Places(IEnumerable<string> names) => [.. names.Select(name => this.PlaceOf(name)).Where(place => place >= 0)];

    private int PlaceOf(string name) => this._parameters.TakeWhile(parameter => parameter != name).Count() is var place && place < this._parameters.Count ? place : -1;

    private bool IsLocal(string name) => this._values.ContainsKey(name) && !this._package._globals.Contains(name);

    private bool Owns(GoExpr slice, HashSet<string> owners, bool isKept = false) {
      switch (slice) {
        case GoComposite { LiteralType: GoArrayType } or GoCall { Callee: GoIdent { Name: "make" }, Arguments: [GoArrayType, ..] }:
          return true;
        case GoCall when IsCopy(slice, out _):
          return true;
        case GoCall { Callee: GoIdent { Name: "new" }, Arguments: [var held] } when !this.Declares("new"):
          return held is GoArrayType || this.Owns(held, owners, isKept);
        case GoCall call when Appended(call) is { } first:
          return this.Owns(first, owners, isKept);
        case GoStar { Operand: var pointer }:
          return this.Owns(pointer, owners, isKept);
        case GoUnary { Op: "&", Operand: GoIdent or GoComposite } address:
          return this.Owns(address.Operand, owners, isKept);
        case GoSliceExpr { Target: var whole }:
          return this.Owns(whole, owners, isKept);
        case GoIdent { Name: var name }:
          // A variable that is looked at already is made of itself: r = append(r, x).
          return this.IsLocal(name) && (isKept ? !this._parameters.Contains(name) : !this._kept.Contains(name)) && (!owners.Add(name) || this._values[name] is var values && (values.Count > 0 || this._parameters.Contains(name)) && values.All(value => value is not null && this.Owns(value, owners, isKept)));
        case GoCall call:
          return this._package.Known(call, this) is { Makes: true } effect && effect.Returned.All(place => place < call.Arguments.Count && this.Owns(call.Arguments[place], owners, isKept));
        default:
          return false;
      }
    }

    /// <summary>Whether a variable a loop walks is no function, which might do anything.</summary>
    private bool IsData(string name) => this._data.Contains(name) || this._scope.IsData(name) || (this.IsLocal(name) && !this._parameters.Contains(name) && (this.Owners(new GoIdent(name)) is not null || (this._values[name].Count > 0 && this._values[name].All(value => value is GoInt or GoCall { Callee: GoIdent { Name: "len" or "int32" or "int64" or "int" } }))));

    #region Statements

    private void Block(IEnumerable<GoStmt> statements) {
      foreach (var statement in statements)
        this.Statement(statement);
    }

    private void Statement(GoStmt? statement) {
      switch (statement) {
        case null or GoBranch:
          break;
        case GoExprStmt { Expression: var expression }:
          this.Value(expression, Use.Read);
          break;
        case GoAssign { Op: "=" or ":=" } assignment:
          var isPaired = assignment.Left.Count == assignment.Right.Count;
          for (var index = 0; index < assignment.Left.Count; ++index)
            this.Assign(assignment.Left[index], isPaired ? assignment.Right[index] : null, assignment.Op == "=");

          if (!isPaired)
            this.Values(assignment.Right, Use.Kept);

          break;
        case GoAssign assignment:
          this.Change(assignment.Left[0]);
          this.Values(assignment.Right, Use.Read);
          break;
        case GoIncDec step:
          this.Change(step.Target);
          break;
        case GoVarStmt { Spec: var spec }:
          for (var index = 0; index < spec.Names.Count; ++index)
            if (spec.Values.Count == spec.Names.Count)
              this.Assign(new GoIdent(spec.Names[index]), spec.Values[index]);
            else if (spec.SpecType is not GoStar || spec.Values.Count > 0)
              this.Give(spec.Names[index], null);

          if (spec.Values.Count != spec.Names.Count)
            this.Values(spec.Values, Use.Kept);

          break;
        case GoReturn { Results: [var only] }:
          this.Value(only, Use.Returned);
          this._results.Add(only);
          break;
        case GoReturn { Results: var results }:
          this.Values(results, Use.Kept);
          break;
        case GoBlockStmt { Body: var body }:
          this.Block(body.Statements);
          break;
        case GoIf conditional:
          this.Statement(conditional.Init);
          this.Value(conditional.Condition, Use.Read);
          this.Block(conditional.Then.Statements);
          this.Statement(conditional.Else);
          break;
        case GoFor loop:
          this.Statement(loop.Init);
          if (loop.Condition is { } condition)
            this.Value(condition, Use.Read);

          this.Statement(loop.Post);
          this.Block(loop.Body.Statements);
          break;
        case GoRange range:
          this.Range(range);
          break;
        case GoSwitch choice:
          this.Statement(choice.Init);
          if (choice.Tag is { } tag)
            this.Value(tag, choice.Bound is null ? Use.Read : Use.Kept);

          foreach (var clause in choice.Clauses) {
            this.Values(clause.Values ?? [], Use.Read);
            this.Block(clause.Body);
          }

          break;
        case GoLabeled labeled:
          this.Statement(labeled.Statement);
          break;
        default:
          // What defer runs, it runs with what it has kept.
          this.Unknown(statement);
          break;
      }
    }

    private void Range(GoRange range) {
      foreach (var target in new[] { range.Key, range.Value })
        if (target is not null)
          this.Assign(target, null);

      this.Value(range.Over, Use.Read);
      if (range.Over is GoIdent { Name: var walked })
        this._walked.Add(walked);
      else
        this._isQuiet &= range.Over is not (GoSelector or GoIndex or GoFuncLit);

      this.Stores(range.Over is GoSelector { Name: var field } && this._package._walksFunctions.Contains(field) || range.Over is GoIndex && this._package._walksFunctions.Contains("[]"));

      this.Block(range.Body.Statements);
    }

    /// <summary>A place that gets a value; <see langword="null"/> for one nothing is known of.</summary>
    private void Assign(GoExpr place, GoExpr? value, bool isChanged = false) {
      switch (place) {
        case GoIdent { Name: "_" }:
          if (value is not null)
            this.Value(value, Use.Read);

          return;
        case GoIdent { Name: var name } when this.IsLocal(name):
          this.Give(name, value);
          if (isChanged)
            this._changed.Add(name);

          if (isChanged && this._shared.Contains(name) && this.MayBeArray(name))
            this.StoresAs(place);

          break;
        case GoStar { Operand: GoIdent { Name: var pointer } } when this.IsLocal(pointer):
          this.Give(pointer, value);
          this._written.Add(pointer);
          break;
        default:
          this.Change(place);
          break;
      }

      if (value is not null)
        this.Value(value, Use.Kept, place is GoStar { Operand: var held } ? held : place);
    }

    /// <summary>Whether a variable may be an array: none of its values shows another type.</summary>
    private bool MayBeArray(string name) => !this._slices.Contains(name) && !this._values[name].Any(value => value is GoSliceExpr or GoInt or GoString or GoBinary or GoComposite { LiteralType: GoArrayType { Length: null } } or GoCall { Callee: GoIdent { Name: "make" or "append" or "string" } });

    private void Give(string name, GoExpr? value) {
      if (!this._values.TryGetValue(name, out var values))
        this._values[name] = values = [];

      values.Add(value);
    }

    /// <summary>A place whose value changes, and no slice with it that a variable holds.</summary>
    private void Change(GoExpr place) {
      switch (place) {
        case GoIdent { Name: var name }:
          this._isQuiet &= this.IsLocal(name);
          if (!this.IsLocal(name) && this._package._sharesPlaces)
            this.StoresAs(place);

          break;
        case GoIndex element:
          this.Value(element, Use.Read);
          this.Write(element.Target);
          break;
        default:
          this.Value(place, Use.Read);
          this._isQuiet = false;
          if (this._package._sharesPlaces)
            this.StoresAs(place);

          break;
      }
    }

    #endregion

    #region Expressions

    private void Values(IEnumerable<GoExpr> expressions, Use use) {
      foreach (var expression in expressions)
        this.Value(expression, use);
    }

    /// <summary>Follows a value to the variables it is made of.</summary>
    /// <param name="expression">The value.</param>
    /// <param name="use">What becomes of it.</param>
    /// <param name="self">The variable that gets the value, which is no second holder.</param>
    private void Value(GoExpr expression, Use use, GoExpr? self = null) {
      switch (expression) {
        case GoIdent { Name: var name }:
          if (use == Use.Kept && !(self is GoIdent { Name: var own } && own == name))
            this._kept.Add(name);
          else if (use == Use.Returned)
            this._returned.Add(name);

          break;
        case GoStar { Operand: var pointer }:
          this.Value(pointer, use, self);
          break;
        case GoUnary { Op: "&", Operand: var place }:
          this.Place(place, use, self);
          break;
        case GoUnary { Operand: var operand }:
          this.Value(operand, Use.Read);
          break;
        case GoBinary binary:
          this.Values([binary.Left, binary.Right], Use.Read);
          break;
        case GoSliceExpr slice:
          this.Place(slice.Target, use, self);
          this.Values(new[] { slice.Low, slice.High, slice.Max }.OfType<GoExpr>(), Use.Read);
          break;
        case GoIndex element:
          this.Values([element.Target, element.Index], Use.Read);
          break;
        case GoSelector { Target: var target }:
          this.Value(target, Use.Read);
          break;
        case GoTypeAssert { Target: var target }:
          this.Value(target, use);
          break;
        case GoComposite { Elements: var elements }:
          this.Values(elements, Use.Kept);
          break;
        case GoKeyValue { Value: var value }:
          this.Value(value, Use.Kept);
          break;
        case GoCall call:
          this.Call(call, use, self);
          break;
        case GoFuncLit:
          this.Unknown(expression);
          break;
      }
    }

    /// <summary>A place that is sliced or whose address is taken: the element of an array in a slice is memory of the slice.</summary>
    private void Place(GoExpr place, Use use, GoExpr? self) {
      switch (place) {
        case GoIndex element:
          this.Place(element.Target, use, self);
          this.Value(element.Index, Use.Read);
          break;
        case GoSelector { Target: var target }:
          this.Place(target, use, self);
          break;
        default:
          this.Value(place, use, self);
          break;
      }
    }

    private void Call(GoCall call, Use use, GoExpr? self) {
      if (Appended(call) is { } first) {
        this.Value(first, use, self);
        this.Write(first);
        this.Values(call.Arguments.Skip(1), call.Spread || call.Callee is not GoIdent ? Use.Read : Use.Kept);
        return;
      }

      if (this._package.Known(call, this) is { } effect) {
        this._isQuiet &= effect.IsQuiet;
        this._stores.UnionWith(effect.Stores);
        if (call.Callee is GoSelector { Target: var receiver })
          this.Value(receiver, Use.Kept);

        for (var place = 0; place < call.Arguments.Count; ++place) {
          var argument = call.Arguments[place];
          if (effect.Written.Contains(place))
            this.Write(argument);

          if (effect.Kept.Contains(place))
            this.Value(argument, Use.Kept);
          else if (effect.Returned.Contains(place))
            this.Value(argument, use, self);
          else
            this.Value(argument, Use.Read);
        }

        return;
      }

      switch (call.Callee) {
        case GoIdent { Name: "copy" or "clear" or "delete" } builtin when !this.Declares(builtin.Name):
          this.Write(call.Arguments[0]);
          this.Values(call.Arguments, Use.Read);
          break;
        // A conversion calls nothing; the slice may be the one it is given.
        case GoArrayType:
        case GoIdent { Name: "panic" or "new" } builtin when !this.Declares(builtin.Name):
          this.Values(call.Arguments, Use.Kept);
          break;
        case GoIdent { Name: var name } when _conversions.Contains(name) && !this.Declares(name):
        case GoSelector { Target: GoIdent { Name: var package } } when _packages.Contains(package) && !this.Declares(package):
        case GoSelector { Name: var reader, Target: GoIdent { Name: "slices" } } when _readers.Contains(reader):
          this.Values(call.Arguments, Use.Read);
          break;
        case GoSelector { Name: var word, Target: GoSelector { Target: GoIdent { Name: "binary" } } }:
          if (word.StartsWith("Put", StringComparison.Ordinal))
            this.Write(call.Arguments[0]);

          this.Values(call.Arguments, Use.Read);
          break;
        case GoSelector { Name: var name, Target: var target } when !this._package._members.Contains(name) && !name.EndsWith("Func", StringComparison.Ordinal) && target is not GoIdent { Name: "sort" or "iter" or "sync" }:
          // Of the standard library, and no function that calls one of the package: it writes what it is given.
          this.Value(target, Use.Kept);
          this.Values(call.Arguments, Use.Kept);
          this._isQuiet = false;
          foreach (var argument in call.Arguments)
            this.Write(argument);

          break;
        default:
          this.Value(call.Callee, Use.Kept);
          this.Values(call.Arguments, Use.Kept);
          this._isQuiet = false;
          this.Stores(true);
          break;
      }
    }

    /// <summary>The slice a call appends to, whose memory the result may be; <see langword="null"/> for any other call.</summary>
    private static GoExpr? Appended(GoCall call) => call.Callee switch {
      GoIdent { Name: "append" } => call.Arguments[0],
      GoSelector { Name: var name, Target: GoIdent { Name: "strconv" or "utf8" or "utf16" } or GoSelector { Target: GoIdent { Name: "binary" } } } when name.StartsWith("Append", StringComparison.Ordinal) => call.Arguments[0],
      _ => null
    };

    /// <summary>Elements of a slice are written.</summary>
    private void Write(GoExpr slice) {
      switch (slice) {
        case GoInt or GoFloat or GoString or GoBinary or GoCall { Callee: GoIdent { Name: "len" or "int" or "uint" or "int32" or "uint32" or "int64" or "uint64" or "float64" or "string" } }:
          break;
        case GoIdent { Name: "nil" or "true" or "false" }:
          break;
        case GoIdent { Name: var name }:
          // Nobody has a slice of an array of the function that is sliced nowhere.
          if (!this.IsLocal(name) || this._shared.Contains(name) || !this._scope.IsArray(slice))
            this._written.Add(name);

          break;
        case GoIndex { Target: var rows } when this._scope.IsArray(slice):
          // An array that is an element is memory of what it is an element of.
          this.Write(rows);
          break;
        case GoStar { Operand: var pointer }:
          this.Write(pointer);
          break;
        case GoSliceExpr { Target: var whole }:
          this.Write(whole);
          break;
        case GoUnary { Op: "&", Operand: GoIdent variable }:
          this.Write(variable);
          break;
        case GoCall call when Appended(call) is { } first:
          this.Write(first);
          break;
        case GoCall call when this._package.Known(call, this) is { Makes: true } effect:
          foreach (var place in effect.Returned.Where(place => place < call.Arguments.Count))
            this.Write(call.Arguments[place]);

          break;
        default:
          var isOwn = this.Owners(slice) is not null;
          this._isQuiet &= isOwn;
          if (!isOwn && this._scope.StoredInto(slice) is { } stored)
            this._stores.Add(stored);

          break;
      }
    }

    /// <summary>Code that runs at another time, or nobody knows: it keeps all it names.</summary>
    private void Unknown(GoNode code) {
      this._kept.UnionWith(GoSyntaxRewriter.Names(code));
      this._isQuiet = false;
      this.Stores(true);
    }

    #endregion

    /// <summary>The variables a node itself declares.</summary>
    internal static IEnumerable<string> Declared(GoNode node) => node switch {
      GoAssign { Op: ":=" } assignment => assignment.Left.OfType<GoIdent>().Select(target => target.Name),
      GoRange { Define: true } range => new[] { range.Key, range.Value }.OfType<GoIdent>().Select(target => target.Name),
      GoValueSpec spec => spec.Names,
      GoField field => field.Names,
      GoSwitch { Bound: { } bound } => [bound],
      _ => []
    };

  }

}
