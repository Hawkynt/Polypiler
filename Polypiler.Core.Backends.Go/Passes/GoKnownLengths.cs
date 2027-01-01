using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0008 the Go backend runs over the lengths of arrays (#3923) and lists (#3927): a comparison with one whose
/// answer is known is that answer, <c>uint32(len(state)) &gt; uint32(i)</c> of <c>state := make([]uint8, 16)</c> in a loop up to 16.
/// JavaScript asks it in front of every store into a typed array. An array of the IR never changes its length, so an
/// array variable is followed as the number its length is: each function gets a shadow whose array variables are
/// integers, -1 for <c>null</c>, over which the range and relational analyses answer. A list, and an array or a list in a
/// field of an object a variable names, is such an integer too, which is open again behind all that may change it. What a
/// method nothing but the calls of its module reach is given follows from those calls.
/// </summary>
public sealed partial class GoKnownLengths {

  /// <summary>The most statements an analysis of one function visits.</summary>
  private const long Budget = 20_000;

  /// <summary>The most fields followed in one function: each is written again behind every call that may change it.</summary>
  private const int MostFields = 16;

  /// <summary>Every length, and the -1 of <c>null</c>.</summary>
  private static readonly ValueRange _lengths = new(-1, int.MaxValue);

  private readonly IrModule _module;
  private readonly Lazy<GoNullness> _nulls;
  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>The globals that need not keep their first value, by name.</summary>
  private readonly Lazy<HashSet<string>> _written;

  /// <summary>The functions whose parameters follow from their calls, with these; found when first asked for.</summary>
  private readonly Lazy<ILookup<string, Site>> _sites;

  /// <summary>What is known of the functions so far; <see langword="null"/> for one whose shadow is being made.</summary>
  private readonly Dictionary<string, Shadow?> _shadows = new(StringComparer.Ordinal);

  /// <summary>The length of the arrays a function gives; <see langword="null"/> where it is open, or being found.</summary>
  private readonly Dictionary<string, int?> _results = new(StringComparer.Ordinal);

  /// <summary>The objects methods and constructors run on, which are there.</summary>
  private readonly HashSet<(string Function, IrLocal Local)> _receivers;

  /// <summary>A call in a function: the block and the statement, or no place where it runs apart from its statement.</summary>
  private sealed record Site(IrFunction Caller, IrBlock? Block, int Index, IReadOnlyList<IrExpr> Arguments, IrExpr Call);

  /// <summary>The lists nothing but the function that makes them can name.</summary>
  private readonly OwnedLists _owned;

  /// <param name="module">The module.</param>
  /// <param name="unreached">The blocks no execution comes to.</param>
  /// <param name="filled">What holds at the start of each pass of a loop, by its body.</param>
  /// <param name="other">Lengths of the same module, whose findings that follow from no length are taken over.</param>
  private GoKnownLengths(IrModule module, IReadOnlySet<IrBlock>? unreached = null, ILookup<IrBlock, IrExpr>? filled = null, GoKnownLengths? other = null) {
    (this._module, this._unreached, this._filled) = (module, unreached ?? new HashSet<IrBlock>(), filled ?? Enumerable.Empty<(IrBlock Body, IrExpr Holds)>().ToLookup(pair => pair.Body, pair => pair.Holds));
    this._idle = this._unreached.SelectMany(block => IrTree.Nodes(block)).ToHashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    this._nulls = new(() => GoNullness.Of(module));
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    (this._sites, this._written, this._owned) = other is null ? (new(this.Sites), new(this.Written), new(this._functions)) : (other._sites, other._written, other._owned);
    if (other is not null)
      this._nulls = other._nulls;

    var classes = module.Types.OfType<IrClassType>().ToList();
    this._receivers = [.. classes.SelectMany(type => type.Methods).Where(method => !method.IsStatic).Select(method => method.Function).Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function))
      .Where(this._functions.ContainsKey).Select(name => (name, this._functions[name].Parameters[0]))];
  }

  /// <summary>The module with the comparisons whose answer is known as constants.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var lengths = Settled(module);
    var functions = module.Functions.Select(function => {
      if (!IrTree.Nodes(function.Body).Any(IsAsked) || lengths.ShadowOf(function) is not { } shadow)
        return function;

      var body = lengths.Block(function, shadow, function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    return Same(functions, module.Functions) ? module : module with { Functions = functions };
  }

  private static bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : class
    => left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

  /// <summary>Whether an expression compares integers, one of them the length of an array or a list, or made of it.</summary>
  private static bool IsAsked(IrExpr expression)
    => expression is IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left.Type.IsInteger: true } comparison
      && IrTree.Nodes(comparison).Any(node => Measured(node) is not null);

  // ---- The answers ----------------------------------------------------------------------------

  private IrBlock Block(IrFunction function, Shadow shadow, IrBlock block) {
    var statements = block.Statements.Select((statement, index) => this.Statement(function, shadow, statement, new(block, index))).ToList();
    return Same(statements, block.Statements) ? block : new IrBlock(statements);
  }

  private IrStmt Statement(IrFunction function, Shadow shadow, IrStmt statement, Point point) {
    if (statement is IrBlock inner)
      return this.Block(function, shadow, inner);

    var expressions = IrTree.Expressions(statement);
    // The condition of a loop and a filter run again behind the statement's own blocks.
    var isBefore = statement is not (IrWhile or IrFor or IrDoWhile or IrTry) && !expressions.Any(Writes);
    var written = isBefore ? expressions.Select(expression => this.Answered(function, shadow, expression, point)).ToList() : expressions;
    var blocks = IrTree.Blocks(statement);
    var bodies = blocks.Select(block => this.Block(function, shadow, block)).ToList();
    return Same(written, expressions) && Same(bodies, blocks) ? statement : IrTree.With(statement, written, bodies);
  }

  private IrExpr Answered(IrFunction function, Shadow shadow, IrExpr expression, Point point) {
    if (expression is IrLambda)
      return expression;

    // The length of null traps: only of an array that is there the answer is all a comparison gives.
    if (IsAsked(expression) && IrTree.Nodes(expression).All(node => IsIdle(node) && (Measured(node) is not { } array || IsThere(array))) && shadow.Decide(expression, point) is { } answer)
      return new IrConst(expression.Type, answer ? 1 : 0) { Origins = expression.Origins };

    var operands = IrTree.Operands(expression);
    var written = operands.Select(operand => this.Answered(function, shadow, operand, point)).ToList();
    return Same(written, operands) ? expression : IrTree.With(expression, written);

    // A field is read of an object: its place only holds a length where the object is there as well.
    bool IsThere(IrExpr array) => (array.Type.IsArray && !IrTree.Nodes(array).Any(node => node is IrFieldLoad) && !this._nulls.Value.MayBeNull(function.Name, array)) || shadow.IsThere(array, point);
  }

  /// <summary>Whether a node has no effect and never traps itself, but for the length of <c>null</c> and a field of it.</summary>
  private static bool IsIdle(IrExpr node) => Measured(node) is not null || node is IrFieldLoad or IrGlobalRef or IrConstRef || IrPurity.IsTrapFreeNode(node);

  private static bool Writes(IrExpr expression) => TreeDataflow<ValueRange>.Writes(expression).Count > 0;

  // ---- What the functions give each other -----------------------------------------------------

  /// <summary>The shadow of a function; <see langword="null"/> where its variables change where no assignment stands, or while it is made.</summary>
  private Shadow? ShadowOf(IrFunction function) {
    if (this._shadows.TryGetValue(function.Name, out var known))
      return known;

    this._shadows[function.Name] = null;
    return this._shadows[function.Name] = Shadow.Of(function, this);
  }

  /// <summary>The interval of the length of a parameter: that of all it is given.</summary>
  private ValueRange Given(IrFunction function, int parameter) {
    var known = ValueRange.Unreachable;
    foreach (var site in this._sites.Value[function.Name]) {
      if (site.Block is null || this.ShadowOf(site.Caller) is not { } caller)
        return _lengths;

      known = RangeDomain.Instance.Join(known, caller.LengthOf(site.Arguments[parameter], new(site.Block, site.Index), site.Call));
      if (known.Covers(_lengths))
        return _lengths;
    }

    // Without a call, or with none that runs, nothing is known.
    return known.IsEmpty ? _lengths : known;
  }

  /// <summary>The calls of the functions nothing else can reach.</summary>
  private ILookup<string, Site> Sites() {
    var sites = new List<(string Function, Site Site)>();
    foreach (var function in this._module.Functions)
      foreach (var block in Blocks(function.Body))
        for (var index = 0; index < block.Statements.Count; ++index) {
          var statement = block.Statements[index];
          if (statement is IrBlock)
            continue;

          var expressions = IrTree.Expressions(statement);
          var isBefore = statement is not (IrWhile or IrFor or IrDoWhile or IrTry) && !expressions.Any(Writes);
          foreach (var node in expressions.SelectMany(IrTree.Nodes))
            if (node is IrCall call)
              sites.Add((call.Function, new(function, isBefore ? block : null, index, call.Arguments, call)));
            else if (node is IrMethodCall { Kind: IrMethodCallKind.Direct } method)
              sites.Add((method.Method.Function, new(function, isBefore ? block : null, index, method.Target is { } target ? [target, .. method.Arguments] : method.Arguments, method)));
        }

    var methods = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).ToLookup(method => method.Function, StringComparer.Ordinal);
    var constructors = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var named = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(this._module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).Select(Name).OfType<string>().CountBy(name => name, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
    var seen = sites.CountBy(site => site.Function, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
    return sites.Where(site => this._functions.TryGetValue(site.Function, out var function) && function is { IsPublic: false, Defaults.Count: 0 } && !constructors.Contains(site.Function)
      && methods[site.Function].All(IsOwn) && named[site.Function] == seen[site.Function]).ToLookup(site => site.Function, site => site.Site, StringComparer.Ordinal);

    // A method Go exports is called by whoever holds the object.
    static bool IsOwn(IrMethod method) => method is { IsVirtual: false, Kind: IrMethodKind.Method, Implements.Count: 0 } && (method.Visibility != IrVisibility.Public || method.Name.StartsWith('_'));
    static string? Name(IrExpr node) => node switch {
      IrCall call => call.Function,
      IrMethodCall call => call.Method.Function,
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };
  }

  /// <summary>The blocks of a function, without those of closures.</summary>
  private static IEnumerable<IrBlock> Blocks(IrBlock block)
    => block.Statements.SelectMany(statement => statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Blocks).Prepend(block);

  /// <summary>The length of every array a function gives; <see langword="null"/> where it is open.</summary>
  private int? Result(string name) {
    if (this._results.TryGetValue(name, out var known))
      return known;

    // A function that calls itself gives nothing away.
    this._results[name] = null;
    if (this._functions.TryGetValue(name, out var function) && function.ReturnType.IsList)
      return this._results[name] = this.Listed(function);

    if (function is null || !function.ReturnType.IsArray || IrTree.Nodes(function.Body).Any(node => node is IrBlockValue))
      return null;

    var statements = Blocks(function.Body).SelectMany(block => block.Statements).ToList();
    var shared = IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures).Concat(IrReferences.Bound(function)).Concat(function.Parameters).ToHashSet();
    var written = TreeDataflow<ValueRange>.Assigned(function.Body).CountBy(local => local).ToDictionary();
    var given = statements.OfType<IrReturn>().Select(result => result.Value is { } value ? this.Exact(Origin(value)) : null).Distinct().ToList();
    return this._results[name] = given is [{ } length] ? length : null;

    IrExpr Origin(IrExpr value)
      => value is IrLocalRef { Local: var local } && !shared.Contains(local) && written.GetValueOrDefault(local) == 1 && statements.OfType<IrDeclare>().FirstOrDefault(declaration => declaration.Local == local)?.Initializer is { } first ? first : value;
  }

  /// <summary>The length of an array wherever it stands; <see langword="null"/> where it is open.</summary>
  private int? Exact(IrExpr array) => array switch {
    IrNewArray { Length: var length } => this.Integer(length) is IrConst { Value: >= 0 } constant ? (int)constant.Value : null,
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Type.IsArray: true } written => written.Arguments.Count,
    IrConstRef table => table.Constant.Values.Count,
    IrGlobalRef { Global: { Initializer: { } first } global } when this.IsFixed(global) && first is not IrGlobalRef => this.Exact(first),
    IrCall call => this.Result(call.Function),
    IrMethodCall { Kind: IrMethodCallKind.Direct } call => this.Result(call.Method.Function),
    _ => null
  };

  /// <summary>An integer; a constant of the module, or a global that is one, as its number.</summary>
  private IrExpr Integer(IrExpr expression) => expression switch {
    IrConstRef { Type.IsInteger: true, Constant.Values: [var value, ..] } constant => new IrConst(constant.Type, value),
    IrGlobalRef { Type.IsInteger: true, Global: { Initializer: IrConst first } global } when this.IsFixed(global) => first,
    _ => expression
  };

  /// <summary>Whether a global keeps its first value: nothing writes it, and no caller of the package can.</summary>
  private bool IsFixed(IrGlobal global) => global.Mutability != IrGlobalMutability.Mutable || !this._written.Value.Contains(global.Name);

  /// <summary>The globals a function may write, or that are fields of a class, by name.</summary>
  private HashSet<string> Written() {
    var nodes = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    var bodies = nodes.Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>().Concat(this._module.Functions.Select(function => function.Body));
    return [
      .. bodies.SelectMany(IrBodies.Statements).OfType<IrGlobalAssign>().Select(assignment => assignment.Global.Name),
      .. nodes.Select(node => node switch { IrStep step => step.Target, IrRef reference => reference.Place, _ => null }).OfType<IrGlobalRef>().Select(read => read.Global.Name),
      .. this._module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).Select(field => field.Name)
    ];
  }

  /// <summary>Where a statement of a function stands.</summary>
  private readonly record struct Point(IrBlock Block, int Index);

  /// <summary>
  /// A function whose array and list variables, and the fields of its objects that hold one, are the integers their lengths
  /// are. It is never run: only the analyses read it, which take a call for a value of its type.
  /// </summary>
  private sealed class Shadow {

    /// <summary>A place that holds an array or a list: a variable, or a field of the object a variable names.</summary>
    private readonly record struct Place(IrLocal Local, IrField? Field) {

      public IrType Type => this.Field?.Type ?? this.Local.Type;

      /// <summary>Whether the length may change where no assignment of the variable stands.</summary>
      public bool IsLoose => this.Field is not null || this.Type.IsList;

    }

    private readonly GoKnownLengths _owner;
    private readonly IrFunction _function;

    /// <summary>The places followed and their lengths, in the order they are found in.</summary>
    private readonly Dictionary<Place, IrLocal> _places = [];
    private readonly Dictionary<Point, (ProgramPoint Point, IReadOnlySet<IrLocal> Open)> _points = [];

    /// <summary>The lengths a statement changes while it reads them, so that nothing is known of them inside it.</summary>
    private IReadOnlySet<IrLocal> _open = new HashSet<IrLocal>();

    /// <summary>The first lengths of the lists that only get longer, which they always have at least.</summary>
    private readonly Dictionary<Place, IrLocal> _floors = [];

    /// <summary>The places with a first length that are there where the walk stands.</summary>
    private readonly List<Place> _standing = [];

    /// <summary>The lengths of the parameters at the start.</summary>
    private readonly List<(Place Place, ValueRange Length)> _given;
    private RangeAnalysis _ranges = null!;
    private RelationalAnalysis _relations = null!;
    private bool _isSpent;

    private Shadow(IrFunction function, IEnumerable<Place> places, GoKnownLengths owner) {
      (this._owner, this._function) = (owner, function);
      foreach (var place in places)
        this._places.TryAdd(place, new IrLocal($"len {this._places.Count} {place.Local.Name}", IrType.I32));

      var growing = owner.GrowingOf(function);
      foreach (var place in this._places.Keys.Where(place => place.Field is null && growing.Contains(place.Local)))
        this._floors.Add(place, new IrLocal($"first {this._floors.Count} {place.Local.Name}", IrType.I32));

      this._given = [.. function.Parameters.Select((parameter, index) => (Place: new Place(parameter, null), index)).Where(pair => this._places.ContainsKey(pair.Place)).Select(pair => (pair.Place, this.Within(pair.Place, owner.Given(function, pair.index))))];
      this.Prepare();
    }

    /// <summary>Makes the shadow for the places that are followed.</summary>
    private void Prepare() {
      this._points.Clear();
      // The length of a parameter follows from the calls; a field is open at the start.
      var given = this._given.Where(pair => this._places.ContainsKey(pair.Place)).Select(pair => (IrStmt)new IrDeclare(this._places[pair.Place], Between(pair.Length)));
      var fields = this._places.Where(pair => pair.Key.Field is not null).Select(pair => (IrStmt)new IrDeclare(pair.Value, this.Any(pair.Key)));
      var body = new IrBlock([.. given, .. fields, this.Of(this._function.Body)]);
      var shadow = this._function with { Body = body, Locals = [.. this._function.Locals, .. this._places.Values, .. this._floors.Values] };
      (this._ranges, this._relations) = (new RangeAnalysis(shadow, Budget), new RelationalAnalysis(shadow, Budget));
    }

    /// <summary>The shadow of a function; <see langword="null"/> where its variables change where no assignment stands.</summary>
    public static Shadow? Of(IrFunction function, GoKnownLengths owner) {
      var nodes = IrTree.Nodes(function.Body).ToList();
      var blocks = Blocks(function.Body).ToList();
      if (IrReferences.Bound(function).Count > 0 || nodes.Any(node => node is IrBlockValue) || blocks.Distinct(ReferenceEqualityComparer.Instance).Count() != blocks.Count)
        return null;

      var statements = blocks.SelectMany(block => block.Statements).ToList();
      var others = OtherwiseGiven(function);
      var own = function.Parameters.Concat(statements.Select(statement => statement switch { IrDeclare declaration => declaration.Local, IrAssign assignment => assignment.Local, _ => null }).OfType<IrLocal>()).Where(local => !others.Contains(local)).ToHashSet();
      var variables = own.Where(local => local.Type.IsArray || local.Type.IsList).Select(local => new Place(local, null));
      // What is disposed of at the end of a scope may write every field, however the scope is left.
      var fields = statements.Any(statement => statement is IrUsing) ? [] : nodes.OfType<IrFieldLoad>().Where(load => load.Type.IsArray || load.Type.IsList).Select(PlaceOf).OfType<Place>().Where(place => own.Contains(place.Local)).Distinct().Take(MostFields);
      return new(function, [.. variables, .. fields], owner);
    }

    /// <summary>The place an expression reads; <see langword="null"/> for any other expression.</summary>
    private static Place? PlaceOf(IrExpr expression) => expression switch {
      IrLocalRef read => new(read.Local, null),
      IrFieldLoad { Target: IrLocalRef { Type.IsObject: true } target } load => new(target.Local, load.Field),
      _ => null
    };

    /// <summary>The answer of a comparison at a point; <see langword="null"/> where it is open.</summary>
    public bool? Decide(IrExpr comparison, Point point) => this.Ask(place => this.Decided(this.Of(comparison), place), point, null);

    /// <summary>Whether a comparison has an answer at a point, or no execution comes there.</summary>
    public bool Shows(IrExpr comparison, Point point, bool answer) => this.Ask(place => this._ranges.StateAt(place) is null || this.Decided(this.Of(comparison), place) == answer, point, false);

    /// <summary>Whether an array or a list is not <c>null</c> at a point.</summary>
    public bool IsThere(IrExpr array, Point point) => this.Ask(place => this.Length(array) is { } length && this.Decided(IsThere(length), place) is true, point, false);

    private bool? Decided(IrExpr condition, ProgramPoint point) {
      if (condition is IrBinary { Op: IrBinaryOp.LogicalAnd } both)
        return this.Decided(both.Left, point) is { } first ? first ? this.Decided(both.Right, point) : false : this.Decided(both.Right, point) is false ? false : null;

      return (this._ranges.StateAt(point) is null ? Truth.Unknown : this._ranges.Decide(condition, point) is var truth and not Truth.Unknown ? truth : this._relations.Decide(condition, point)) switch {
        Truth.True => true,
        Truth.False => false,
        _ => null
      };
    }

    /// <summary>The interval of the length of an array or a list a call is given at a point; empty where no execution comes.</summary>
    public ValueRange LengthOf(IrExpr array, Point point, IrExpr call) => this.Ask(place => {
      // The call itself runs behind its arguments; anything else in the statement may run in front of them.
      if (this._open.Count > 0) {
        this._open = this.OpenBy([.. IrTree.Expressions(point.Block.Statements[point.Index]).SelectMany(IrTree.Nodes).Where(node => !ReferenceEquals(node, call))]);
      }

      return this.Length(array) is { } length ? RangeDomain.Instance.Meet(this._ranges.At(length, place), _lengths) : _lengths;
    }, point, _lengths);

    private T Ask<T>(Func<ProgramPoint, T> question, Point point, T fallback) {
      if (this._isSpent)
        return fallback;

      try {
        (var place, this._open) = this._points[point];
        return question(place);
      } catch (FactBudgetException) {
        // Once more without what is written again behind every call.
        var loose = this._places.Keys.Where(place => place.IsLoose).ToList();
        this._isSpent = loose.Count == 0;
        if (this._isSpent)
          return fallback;

        foreach (var place in loose)
          this._places.Remove(place);

        this._floors.Clear();

        this.Prepare();
        return this.Ask(question, point, fallback);
      }
    }

    // ---- The statements -----------------------------------------------------------------------

    /// <summary>The lengths a statement may change while its expressions are evaluated, and by what it runs beside its blocks.</summary>
    private HashSet<IrLocal> OpenBy(IrStmt statement) => this.OpenBy([.. IrTree.Expressions(statement).SelectMany(IrTree.Nodes)], IsOpen(statement));

    /// <summary>The lengths some expressions may change.</summary>
    private HashSet<IrLocal> OpenBy(IReadOnlyList<IrExpr> nodes, bool isOpen = false) {
      var changes = this._owner.ChangesOf(this._function, nodes);
      if (isOpen)
        changes.All();

      return [.. this._places.Where(pair => pair.Key.IsLoose && (this.IsOwned(pair.Key) ? IsGrown(pair.Key) || (changes.Reach(null, pair.Key.Type) && IsNamed(pair.Key)) : changes.Reach(pair.Key.Field, pair.Key.Type))).Select(pair => pair.Value)];

      bool IsNamed(Place place) => nodes.Any(node => node is IrLocalRef read && read.Local == place.Local);
      bool IsGrown(Place place) => nodes.Any(node => this._owner.Resized(node) is IrLocalRef read && read.Local == place.Local);
    }

    /// <summary>Whether a place holds a list only this function can change, or one it hands the list to.</summary>
    private bool IsOwned(Place place) => place.Field is null && this._owner._owned.Of(this._function).Contains(place.Local);

    /// <summary>That nothing is known any more of some lengths.</summary>
    private IEnumerable<IrStmt> Forget(IReadOnlySet<IrLocal> lengths) => this._places.Where(pair => lengths.Contains(pair.Value)).Select(pair => new IrAssign(pair.Value, this.Any(pair.Key)));

    private IrBlock Of(IrBlock block, IReadOnlySet<IrLocal>? changed = null) {
      // No execution comes here: nothing in it changes a length, and what follows need not hold behind it.
      var isReached = !this._owner._unreached.Contains(block);
      if (!isReached)
        changed = null;

      var output = new List<IrStmt>(changed is null ? [] : this.Forget(changed));
      output.AddRange(this.Standing());
      output.AddRange(this._owner._filled[block].Select(holds => Behind(this.Of(holds))));

      var outside = this._standing.Count;
      var places = new List<(int Index, IReadOnlySet<IrLocal> Open)>();
      foreach (var statement in block.Statements) {
        var open = this.OpenBy(statement);
        var grown = this.Grown(statement);
        if (grown is not null)
          open.Remove(grown);

        places.Add((output.Count, open));
        output.AddRange(this.Forget(open));
        output.AddRange(this.Statements(statement, open));
        output.AddRange(this.Forget(open));
        // The relational analysis takes any assignment in a loop for one that happens.
        if (grown is not null && isReached)
          output.AddRange([new IrAssign(grown, new IrBinary(IrBinaryOp.Add, new IrLocalRef(grown), new IrConst(IrType.I32, 1))), Behind(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(grown), new IrConst(IrType.I32, 0)))]);
        if (open.Count > 0 || grown is not null || IrTree.Blocks(statement).Count > 0)
          output.AddRange(this.Standing());
      }

      this._standing.RemoveRange(outside, this._standing.Count - outside);

      if (!isReached)
        output.Add(new IrReturn(null));

      var shadow = new IrBlock(output);
      for (var index = 0; index < places.Count; ++index)
        this._points[new(block, index)] = (new(shadow, places[index].Index), places[index].Open);

      return shadow;
    }

    /// <summary>That each list that only gets longer has as many elements as at its start.</summary>
    private IEnumerable<IrStmt> Standing() => this._standing.Select(place => Behind(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(this._places[place]), new IrLocalRef(this._floors[place]))));

    /// <summary>The length of the list a statement puts one element into, which nothing else in it changes.</summary>
    private IrLocal? Grown(IrStmt statement)
      => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListInsert, Arguments: [var list, ..] } } && PlaceOf(list) is { } place && this._places.TryGetValue(place, out var length)
        && !this.OpenBy([.. IrTree.Operands(((IrExprStmt)statement).Expression).SelectMany(IrTree.Nodes)]).Contains(length) ? length : null;

    /// <summary>That behind a store that always appends the length of the list is one more than the index.</summary>
    private IrAssign? Filled(IrStmt statement)
      => AsGrowing(statement) is { Condition: IrBinary { Left: var end, Right: IrCollection { Arguments: [var counted] } }, Then.Statements: [IrExprStmt { Expression: IrCollection { Arguments: [var list, var value] } }], Else: { } otherwise }
        && this._owner._unreached.Contains(otherwise) && PlaceOf(counted) is { } place && PlaceOf(list) == place && !Writes(value) && this._places.TryGetValue(place, out var length)
          ? new(length, new IrBinary(IrBinaryOp.Add, this.Of(end), new IrConst(IrType.I32, 1))) : null;

    /// <summary>That a condition holds from here on: elsewhere the program has trapped.</summary>
    private static IrIf Behind(IrExpr condition) => new(condition, new IrBlock([]), new IrBlock([new IrReturn(null)]));

    private List<IrStmt> Statements(IrStmt statement, IReadOnlySet<IrLocal> open) {
      if (statement is IrBlock inner)
        return [this.Of(inner)];

      this._open = open;
      var expressions = IrTree.Expressions(statement);
      var isBefore = statement is not (IrWhile or IrFor or IrDoWhile or IrTry) && !expressions.Any(Writes);
      // What a statement reads or stores in every run is there behind it.
      List<IrStmt> output = isBefore ? [.. (statement is IrStore store ? expressions.SelectMany(this.Shown).Append(this.Inside(store.Array, store.Index)) : expressions.SelectMany(this.Shown)).OfType<IrExpr>().Distinct().Select(Behind)] : [];
      var target = statement switch { IrDeclare declaration => new(declaration.Local, null), IrAssign assignment => new(assignment.Local, null), IrFieldStore field => PlaceOf(new IrFieldLoad(field.Target, field.Field)), _ => (Place?)null };
      if (target is { } place && this._places.TryGetValue(place, out var length)) {
        var made = isBefore && expressions.Count > 0 ? this._owner.SizeOf(expressions[^1]) : null;
        var value = isBefore && expressions.Count > 0 && this.Length(expressions[^1]) is { } known ? known : made is null ? this.Any(place) : Between(new(0, int.MaxValue));
        if (!isBefore)
          output.AddRange(expressions.Select(expression => new IrExprStmt(this.Of(expression))));

        var first = this._floors.GetValueOrDefault(place, length);
        output.Add(statement is IrDeclare ? new IrDeclare(first, value) : new IrAssign(first, value));
        // An array of fewer than 0 elements traps where it is made.
        if (value is not IrConst && (made is not null || expressions is [.., IrNewArray or IrCollection { Op: IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray }]))
          output.Add(Behind(IsThere(new IrLocalRef(first))));
        if (made is { IsExact: false })
          output.Add(Behind(Compared(IrBinaryOp.GreaterOrEqual, first, this.Of(made.Length))));
        else if (value.Type == IrType.U32)
          output.Add(Behind(Compared(IrBinaryOp.Equal, first, value)));
        if (first != length) {
          output.Add(statement is IrDeclare ? new IrDeclare(length, new IrLocalRef(first)) : new IrAssign(length, new IrLocalRef(first)));
          if (!this._standing.Contains(place))
            this._standing.Add(place);
        }
      } else {
        List<IrExpr> written = [.. expressions.Select(this.Of)];
        output.Add(IrTree.With(statement, written, [.. IrTree.Blocks(statement).Select(block => this.Of(block, open))]));
        if (this.Filled(statement) is { } filled)
          output.Add(filled);
      }

      // The same field of what may be the same object, and the fields of the object the variable has named.
      output.AddRange(this._places.Where(pair => pair.Key != target && statement switch {
        IrFieldStore field => pair.Key.Field == field.Field,
        IrDeclare or IrAssign => pair.Key.Field is not null && pair.Key.Local == target!.Value.Local,
        _ => false
      }).Select(pair => new IrAssign(pair.Value, this.Any(pair.Key))));
      return output;
    }

    /// <summary>For each array and list an expression reads in every run, that it is there, and that an index of an element is one.</summary>
    private IEnumerable<IrExpr?> Shown(IrExpr expression) => expression switch {
      IrLambda => [],
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical => this.Shown(logical.Left),
      IrConditional choice => this.Shown(choice.Condition),
      IrCoalesce choice => this.Shown(choice.Value),
      IrArrayLoad load => this.Shown(load.Array).Concat(this.Shown(load.Index)).Append(this.Inside(load.Array, load.Index)),
      IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListSet, Arguments: [var list, var index, ..] } => IrTree.Operands(expression).SelectMany(this.Shown).Append(this.Inside(list, index)),
      _ when Measured(expression) is { } array => this.Shown(array).Append(PlaceOf(array) is not null && this.Length(array) is { } length ? IsThere(length) : null),
      _ => IrTree.Operands(expression).SelectMany(this.Shown)
    };

    /// <summary>That an index of a variable or a constant is one of an array or a list; <see langword="null"/> for any other.</summary>
    private IrExpr? Inside(IrExpr array, IrExpr index)
      => index.Type == IrType.I32 && this._owner.Integer(index) is (IrConst or IrLocalRef) and var number && PlaceOf(array) is not null && this.Length(array) is { } length ? Below(number, length) : null;

    // ---- The expressions ----------------------------------------------------------------------

    /// <summary><c>0 &lt;= index &amp;&amp; index &lt; length</c>.</summary>
    private static IrBinary Below(IrExpr index, IrExpr length)
      => new(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, index, new IrConst(IrType.I32, 0)), new IrBinary(IrBinaryOp.Less, index, length));

    private static IrBinary IsThere(IrExpr length) => new(IrBinaryOp.GreaterOrEqual, length, new IrConst(IrType.I32, 0));

    private IrExpr Of(IrExpr expression) {
      switch (expression) {
        case IrLambda:
          return expression;
        case IrGlobalRef or IrConstRef:
          return this._owner.Integer(expression);
        case IrIsNull { Value: var value } when this.Length(value) is { } tested:
          return new IrBinary(IrBinaryOp.Less, tested, new IrConst(IrType.I32, 0));
        // The intervals follow an order, not a number left out: a length is 0 or at least 1.
        case IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: var length, Right: IrConst { Value: 0 } } zero when Measured(length) is not null:
          return new IrBinary(zero.Op == IrBinaryOp.Equal ? IrBinaryOp.Less : IrBinaryOp.GreaterOrEqual, this.Of(length), new IrConst(IrType.I32, 1));
        // uint32(length) > uint32(index), both of 32 bits with a sign: no index below 0 passes.
        case IrBinary { Op: IrBinaryOp.Greater, Left: IrConvert { Type.Kind: IrTypeKind.U32, Operand: var length }, Right: IrConvert { Type.Kind: IrTypeKind.U32, Operand: var index } } when index.Type == IrType.I32 && Measured(length) is not null:
          return Below(this.Of(index), this.Of(length));
        case IrBinary { Op: IrBinaryOp.Less, Left: IrConvert { Type.Kind: IrTypeKind.U32, Operand: var index }, Right: IrConvert { Type.Kind: IrTypeKind.U32, Operand: var length } } when index.Type == IrType.I32 && Measured(length) is not null:
          return Below(this.Of(index), this.Of(length));
      }

      if (Measured(expression) is { } array)
        return this.Length(array) ?? Between(new(0, int.MaxValue));

      var operands = IrTree.Operands(expression);
      var written = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Of)]);
      return written is IrConvert { Type: { IsInteger: true, IsSigned: true, Bits: var bits }, Operand: { Type: { IsInteger: true, IsSigned: false } from } and not IrConst } widened && from.Bits < bits ? Signed(widened) : written;
    }

    /// <summary>The length of an array or a list as an integer of the shadow, -1 for <c>null</c>; <see langword="null"/> where nothing is known.</summary>
    private IrExpr? Length(IrExpr array) => array switch {
      IrLocalRef or IrFieldLoad => PlaceOf(array) is { } place && this._places.TryGetValue(place, out var length) && !this._open.Contains(length) ? new IrLocalRef(length) : null,
      IrNull => new IrConst(IrType.I32, -1),
      IrNewArray made => this.Of(made.Length),
      IrCollection { Op: IrCollectionOp.ListNew } => new IrConst(IrType.I32, 0),
      IrCollection { Op: IrCollectionOp.ListOf } written => new IrConst(IrType.I32, written.Arguments.Count),
      IrCollection { Op: IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray, Arguments: [var source] } => this.Length(source),
      IrConditional choice when this.Length(choice.WhenTrue) is { } first && this.Length(choice.WhenFalse) is { } second => new IrConditional(this.Of(choice.Condition), first, second),
      _ => this._owner.Exact(array) is { } exact ? new IrConst(IrType.I32, exact) : this._owner.SizeOf(array) is { IsExact: true } size ? this.Of(size.Length) : null
    };

    /// <summary>A length compared with the number something was made as long as. A number without a sign is one of 64 bits with one.</summary>
    private static IrBinary Compared(IrBinaryOp op, IrLocal length, IrExpr number)
      => number.Type == IrType.U32 ? new(op, new IrConvert(IrType.I64, new IrLocalRef(length)), Signed(new IrConvert(IrType.I64, number))) : new(op, new IrLocalRef(length), number);

    /// <summary>
    /// A number without a sign, made wider, as a value of its own. The relational analysis reads it as one without a sign
    /// and relates it to none that has one, though both are the same number.
    /// </summary>
    private static IrBinary Signed(IrConvert widened) => new(IrBinaryOp.Multiply, widened, new IrConst(widened.Type, 1));

    /// <summary>Any length a place may have.</summary>
    private IrExpr Any(Place place) => Between(this.Within(place, _lengths));

    /// <summary>An interval without the -1 where a place never holds <c>null</c>. Of a field that says as much only where the object is there.</summary>
    private ValueRange Within(Place place, ValueRange range)
      => place.Type.IsArray && !(place.Field is { } field ? !this._owner._receivers.Contains((this._function.Name, place.Local)) || this._owner._nulls.Value.MayBeNull(field) : this._owner._nulls.Value.MayBeNull(this._function.Name, place.Local))
        ? RangeDomain.Instance.Meet(range, new(0, int.MaxValue)) is { IsEmpty: false } there ? there : range : range;

    /// <summary>A number somewhere in an interval. The relational analysis takes no call for a value, so no two are the same to it.</summary>
    private static IrExpr Between(ValueRange range)
      => range.Min == range.Max ? new IrConst(IrType.I32, (long)range.Min)
        : new IrConditional(new IrCall("?", IrType.Bool, []), new IrConst(IrType.I32, (long)range.Min), new IrConst(IrType.I32, (long)range.Max));

  }

}
