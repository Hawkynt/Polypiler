using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>
/// The spans a module keeps in variables (#4574): a parameter or a local that is a view of numbers becomes the
/// array it views, the index of its first element and its length. A view that is the whole of its array wherever
/// it comes from - a parameter every call of the module gives a whole array - is the array alone, whose own
/// bounds are the view's. A public function with a parameter that is part of an array is two procedures: the one
/// that takes the three values, which the module calls, and the public one, which takes the array.
/// An index is tested against the length before the array is touched, and a cut as <c>Slice</c> tests it, by two
/// functions the module gets; <see cref="Prove"/> takes out the tests of indexes that lie in the view anyway.
/// What is left of a view - one reinterpreted, returned or captured - stays and is refused by name.
/// </summary>
public static class PowerBasicSpans {

  /// <summary>A module without its span variables, and the functions in it that test an index of a span.</summary>
  /// <param name="Module">The module.</param>
  /// <param name="Checks">The names of the functions that take an index, a start and a length and give the index in the array.</param>
  public sealed record Result(IrModule Module, IReadOnlySet<string> Checks);

  /// <summary>The module with its span variables written as arrays with their bounds; the same module when it has none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module and the functions that test an index.</returns>
  public static Result Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var plan = new Plan(module);
    return plan.HasViews ? plan.Rewritten() : new(module, new HashSet<string>());
  }

  /// <summary>
  /// The module with the index of an element in place of the call that tests it, where the ranges of the
  /// variables and the comparisons passed on the way show that it lies in the view.
  /// </summary>
  /// <param name="result">What <see cref="Run"/> gave, without block values.</param>
  /// <returns>The module, without a test no call is left of.</returns>
  public static IrModule Prove(Result result) {
    ArgumentNullException.ThrowIfNull(result);
    if (result.Checks.Count == 0)
      return result.Module;

    var functions = result.Module.Functions.Select(function => new Proof(function, result.Checks).Rewritten()).ToList();
    var called = functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
    return result.Module with { Functions = [.. functions.Where(function => !result.Checks.Contains(function.Name) || called.Contains(function.Name))] };
  }

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static bool IsSpan(IrLocal local) => IsSpan(local.Type) && !local.IsReference;

  private static bool IsSpan(IrType type) => type.IsView && type.Element is { IsNumeric: true };

  private static IrType ArrayOf(IrType view) => IrType.Array(view.Element!);

  /// <summary>A view as the array, the index of its first element and the number of its elements; the whole array starts at 0 and has its length.</summary>
  private sealed record Part(IrExpr Array, IrExpr Start, IrExpr Length, bool IsWhole) {

    public static Part Whole(IrExpr array) => new(array, I32(0), new IrArrayLength(array), true);

  }

  /// <summary>A body with variables of its own: a function or a lambda.</summary>
  private sealed class Scope {

    public Scope(IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, IrBlock body, bool isFunction) {
      this.Parameters = parameters;
      this.Nodes = [.. Within(body)];
      this.Statements = [.. IrBodies.Statements(body), .. this.Nodes.OfType<IrBlockValue>().SelectMany(value => IrBodies.Statements(value.Body))];
      this.Writes = IrBodies.Writes(body);
      foreach (var inner in this.Nodes.OfType<IrBlockValue>())
        foreach (var (local, count) in IrBodies.Writes(inner.Body))
          this.Writes[local] = this.Writes.GetValueOrDefault(local) + count;
      foreach (var statement in this.Statements) {
        if (statement is IrDeclare { Local: var declared, Initializer: { } first })
          this.Add(declared, first);
        else if (statement is IrAssign assign)
          this.Add(assign.Local, assign.Value);
        if (statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence)
          this.Looped.UnionWith(IrTree.Blocks(statement).SelectMany(IrBodies.Statements).OfType<IrDeclare>().Select(declare => declare.Local));
      }

      // A variable a lambda shares or a reference may be bound to has more writers than the statements show.
      var shared = this.Nodes.SelectMany(node => node switch {
        IrLambda lambda => lambda.Captures,
        IrBind bind => [bind.Local],
        IrRef { Place: IrLocalRef place } => [place.Local],
        _ => (IReadOnlyList<IrLocal>)[]
      }).ToHashSet();
      this.Views = [.. (isFunction ? parameters.Concat(locals) : locals).Where(local => IsSpan(local) && !shared.Contains(local))];
    }

    public IReadOnlyList<IrLocal> Parameters { get; }

    /// <summary>The expressions of the body, without those of its lambdas.</summary>
    public IReadOnlyList<IrExpr> Nodes { get; }

    private IReadOnlyList<IrStmt> Statements { get; }

    /// <summary>How often each variable is written other than by its declaration.</summary>
    public Dictionary<IrLocal, int> Writes { get; }

    /// <summary>The variables a loop declares anew in every pass.</summary>
    public HashSet<IrLocal> Looped { get; } = [];

    /// <summary>The span variables written as arrays.</summary>
    public HashSet<IrLocal> Views { get; }

    /// <summary>The span variables that may be less than their array.</summary>
    public HashSet<IrLocal> Partial { get; } = [];

    private readonly Dictionary<IrLocal, List<IrExpr>> _sources = [];

    /// <summary>The values the statements give a variable.</summary>
    public IReadOnlyList<IrExpr> Sources(IrLocal local) => this._sources.GetValueOrDefault(local) ?? [];

    private void Add(IrLocal local, IrExpr value) {
      if (!IsSpan(local))
        return;
      if (!this._sources.TryGetValue(local, out var values))
        this._sources[local] = values = [];
      values.Add(value);
    }

    private static IEnumerable<IrExpr> Within(IrStmt statement) => statement is IrBlock block ? block.Statements.SelectMany(Within)
      : IrTree.Expressions(statement).SelectMany(Within).Concat(IrTree.Blocks(statement).SelectMany(Within));

    private static IEnumerable<IrExpr> Within(IrExpr expression) {
      yield return expression;
      if (expression is IrBlockValue value)
        foreach (var node in Within(value.Body))
          yield return node;
      foreach (var node in IrTree.Operands(expression).SelectMany(Within))
        yield return node;
    }

  }

  /// <summary>Which span variables of a module become arrays, and which of them are whole ones.</summary>
  private sealed class Plan {

    private readonly IrModule _module;
    private readonly Dictionary<string, Scope> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<IrLambda, Scope> _lambdas = new(ReferenceEqualityComparer.Instance);

    /// <summary>The functions whose span parameters are all written as arrays.</summary>
    private readonly HashSet<string> _converted = new(StringComparer.Ordinal);

    /// <summary>The functions a virtual or interface call may reach together, by each of them.</summary>
    private readonly Dictionary<string, HashSet<string>> _groups = new(StringComparer.Ordinal);

    private readonly HashSet<string> _members;
    private readonly HashSet<IrGlobal> _assigned;
    private readonly HashSet<string> _names;
    private readonly Dictionary<string, string> _parts = new(StringComparer.Ordinal);
    private readonly List<IrFunction> _added = [];
    private readonly Dictionary<IrType, string> _checks = [];
    private string? _cut;

    public Plan(IrModule module) {
      this._module = module;
      this._members = [.. module.Types.OfType<IrClassType>().SelectMany(type => type.Functions), .. module.Types.OfType<IrInterfaceType>().SelectMany(type => type.Functions)];
      this._assigned = [.. module.Functions.SelectMany(function => IrBodies.Statements(function.Body)).OfType<IrGlobalAssign>().Select(assign => assign.Global)];
      this._names = new(module.Functions.Select(function => function.Name).Concat(module.Constants.Select(constant => constant.Name)).Concat(module.Globals.Select(global => global.Name)), StringComparer.OrdinalIgnoreCase);
      foreach (var function in module.Functions) {
        this._functions[function.Name] = new Scope(function.Parameters, function.Locals, function.Body, true);
        if (function.Parameters.Any(IsSpan))
          this._converted.Add(function.Name);
      }

      var bodies = module.Functions.Select(function => (IrStmt)function.Body);
      var initial = module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).ToList();
      foreach (var lambda in bodies.SelectMany(IrTree.Nodes).Concat(initial).OfType<IrLambda>())
        this._lambdas[lambda] = new Scope(lambda.Parameters, lambda.Locals, lambda.Body, false);

      this.HasViews = module.Functions.Any(function => function.Parameters.Any(IsSpan)) || this.Scopes.Any(scope => scope.Views.Count > 0);
      if (!this.HasViews)
        return;

      this.Group();
      // The value of a global is an expression of no function, which could hold none of the bounds of an argument.
      foreach (var name in initial.Concat(this.Scopes.SelectMany(scope => scope.Nodes)).Select(Referenced).Concat(initial.Select(node => this.Callee(node)?.Name)).OfType<string>())
        this.Refuse(name);
      foreach (var function in module.Functions.Where(function => function.IsAsync || function.Defaults.Count > 0 && function.Parameters.TakeLast(function.Defaults.Count).Any(IsSpan)))
        this.Refuse(function.Name);
      this.Settle();
      this.FindParts();
    }

    /// <summary>Whether the module has a span variable at all.</summary>
    public bool HasViews { get; }

    private IEnumerable<Scope> Scopes => this._functions.Values.Concat(this._lambdas.Values);

    /// <summary>A function an expression takes as a value, whose signature has to stay.</summary>
    private static string? Referenced(IrExpr node) => node switch {
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };

    /// <summary>The function an expression calls, and how many of its parameters stand before the arguments.</summary>
    private (string Name, int Skip)? Callee(IrExpr node) => node switch {
      IrCall call when this._functions.ContainsKey(call.Function) => (call.Function, 0),
      IrMethodCall call when this._functions.ContainsKey(call.Method.Function) => (call.Method.Function, call.Method.IsStatic ? 0 : 1),
      IrNew made when this._functions.ContainsKey(made.Constructor.Function) => (made.Constructor.Function, 1),
      _ => null
    };

    private static IReadOnlyList<IrExpr> Arguments(IrExpr call) => call switch {
      IrCall direct => direct.Arguments,
      IrMethodCall method => method.Arguments,
      _ => ((IrNew)call).Arguments
    };

    private void Group() {
      void Same(string first, string second) {
        var joined = this._groups.GetValueOrDefault(first) ?? [first];
        joined.UnionWith(this._groups.GetValueOrDefault(second) ?? [second]);
        foreach (var name in joined)
          this._groups[name] = joined;
      }

      foreach (var method in this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods)) {
        if (!ReferenceEquals(method.Root, method))
          Same(method.Function, method.Root.Function);
        foreach (var member in method.Implements)
          Same(method.Function, member.Function);
      }
    }

    private IEnumerable<string> GroupOf(string function) => this._groups.GetValueOrDefault(function) ?? [function];

    /// <summary>Leaves the span parameters of a function, and of those called in its place, as they are.</summary>
    private void Refuse(string function) {
      foreach (var name in this.GroupOf(function).Where(this._converted.Remove).ToList())
        this._functions[name].Views.ExceptWith(this._functions[name].Parameters);
    }

    /// <summary>Takes out the variables that are given a view with no array and bounds to name, until none is left.</summary>
    private void Settle() {
      for (var changed = true; changed;) {
        changed = false;
        foreach (var scope in this.Scopes)
          changed |= scope.Views.RemoveWhere(view => scope.Sources(view).Any(source => !CanWrite(scope, source))) > 0;
        foreach (var name in this._converted.Where(name => this._functions[name] is var scope && scope.Parameters.Any(parameter => IsSpan(parameter) && !scope.Views.Contains(parameter))).ToList())
          this.Refuse(name);
      }
    }

    /// <summary>Whether a view has an array and bounds to name.</summary>
    public static bool CanWrite(Scope scope, IrExpr view) => view switch {
      IrLocalRef reference => scope.Views.Contains(reference.Local),
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } cut => cut.Arguments.Skip(1).All(bound => bound.Type == IrType.I32) && (cut.Arguments[0].Type.IsArray || CanWrite(scope, cut.Arguments[0])),
      IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } => true,
      IrConditional choice => CanWrite(scope, choice.WhenTrue) && CanWrite(scope, choice.WhenFalse),
      IrBlockValue value => CanWrite(scope, value.Value),
      _ => false
    };

    /// <summary>Whether a view is all of its array; one that is no array and bounds is copied into an array of its own.</summary>
    public static bool IsWhole(Scope scope, IrExpr view) => view switch {
      IrLocalRef reference => !scope.Partial.Contains(reference.Local),
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } cut => IsUncut(cut) && (cut.Arguments[0].Type.IsArray || IsWhole(scope, cut.Arguments[0])),
      IrConditional choice => IsWhole(scope, choice.WhenTrue) && IsWhole(scope, choice.WhenFalse),
      IrBlockValue value => IsWhole(scope, value.Value),
      _ => true
    };

    /// <summary>Whether a view starts at the first element of what it is made of and ends where that ends.</summary>
    public static bool IsUncut(IrIntrinsic view) => view.Arguments.Count == 1 || view.Arguments is [_, IrConst { Value: 0 }];

    /// <summary>Marks the variables that may be less than their array, from the cuts on along the assignments and the calls.</summary>
    private void FindParts() {
      for (var changed = true; changed;) {
        changed = false;
        foreach (var scope in this.Scopes) {
          foreach (var view in scope.Views.Where(view => !scope.Partial.Contains(view) && scope.Sources(view).Any(source => !IsWhole(scope, source))).ToList())
            changed |= scope.Partial.Add(view);
          foreach (var node in scope.Nodes)
            if (this.Callee(node) is var (name, skip) && this._converted.Contains(name))
              foreach (var (argument, index) in Arguments(node).Select((argument, index) => (argument, index)))
                if (IsSpan(argument.Type) && CanWrite(scope, argument) && !IsWhole(scope, argument))
                  changed |= this.MarkPart(name, index + skip);
        }

        // What a virtual call may reach takes the same values.
        foreach (var name in this._converted)
          foreach (var (parameter, index) in this._functions[name].Parameters.Select((parameter, index) => (parameter, index)))
            if (this._functions[name].Partial.Contains(parameter))
              changed |= this.MarkPart(name, index);
      }
    }

    private bool MarkPart(string function, int index) {
      var changed = false;
      foreach (var name in this.GroupOf(function))
        changed |= this._functions[name].Partial.Add(this._functions[name].Parameters[index]);
      return changed;
    }

    public Result Rewritten() {
      foreach (var function in this._module.Functions.Where(function => function.IsPublic && !this._members.Contains(function.Name) && this.TakesPart(function.Name)))
        this._parts[function.Name] = this.Free(function.Name + "Part");

      var functions = new List<IrFunction>();
      foreach (var function in this._module.Functions) {
        var rewriting = new Rewriting(this, this._functions[function.Name], function.Parameters.Concat(function.Locals));
        var converted = this._converted.Contains(function.Name);
        var body = rewriting.Body(function.Body);
        var written = function with {
          Parameters = converted ? [.. function.Parameters.SelectMany(rewriting.Parameter)] : function.Parameters,
          Locals = [.. function.Locals.SelectMany(rewriting.Local), .. rewriting.Temporaries],
          Body = body
        };
        if (!this._parts.TryGetValue(function.Name, out var part)) {
          functions.Add(written);
          continue;
        }

        functions.Add(this.Wrapper(function, part));
        functions.Add(written with { Name = part, IsPublic = false, Defaults = [], OverloadOf = null });
      }

      return new(this._module with { Functions = [.. functions, .. this._added] }, this._checks.Values.ToHashSet(StringComparer.Ordinal));
    }

    private bool TakesPart(string function) => this._converted.Contains(function) && this._functions[function] is var scope && scope.Parameters.Any(scope.Partial.Contains);

    /// <summary>The public function of one that takes parts: it takes the arrays alone and passes all of each.</summary>
    private IrFunction Wrapper(IrFunction function, string part) {
      var parameters = function.Parameters.Select(parameter => IsSpan(parameter) ? parameter with { Type = ArrayOf(parameter.Type) } : parameter).ToList();
      var arguments = function.Parameters.Zip(parameters).SelectMany(pair => {
        var value = new IrLocalRef(pair.Second);
        return this._functions[function.Name].Partial.Contains(pair.First) ? (IrExpr[])[value, I32(0), new IrArrayLength(value)] : [value];
      }).ToList();
      var call = new IrCall(part, function.ReturnType, arguments);
      return function with {
        Parameters = parameters,
        Locals = [],
        Body = new IrBlock([function.ReturnType.Representation == IrType.Void ? new IrExprStmt(call) : new IrReturn(call)])
      };
    }

    private string Free(string wanted) {
      var name = wanted;
      for (var number = 2; !this._names.Add(name); ++number)
        name = wanted + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
      return name;
    }

    /// <summary>The scope of a lambda.</summary>
    public Scope Of(IrLambda lambda) => this._lambdas[lambda];

    /// <summary>Whether a name keeps its array while the program runs: a table, or a global no function assigns.</summary>
    public bool IsFixed(IrExpr array) => array is IrConstRef || array is IrGlobalRef global && !this._assigned.Contains(global.Global);

    /// <summary>
    /// A call with its span arguments written as arrays and bounds; <see langword="null"/> for a call of a function whose
    /// parameters stay.
    /// </summary>
    public IrExpr? Call(IrExpr call, Func<IrExpr, IrExpr> value, Func<IrExpr, bool, IReadOnlyList<IrExpr>> span) {
      if (this.Callee(call) is not var (name, skip) || !this._converted.Contains(name))
        return null;

      var scope = this._functions[name];
      var arguments = Arguments(call).SelectMany((argument, index) => IsSpan(scope.Parameters[index + skip]) ? span(argument, scope.Partial.Contains(scope.Parameters[index + skip])) : [value(argument)]).ToList();
      return call switch {
        IrCall direct => direct with { Function = this._parts.GetValueOrDefault(direct.Function, direct.Function), Arguments = arguments },
        IrMethodCall method => method with { Target = method.Target is { } target ? value(target) : null, Arguments = arguments },
        _ => (IrNew)call with { Arguments = arguments }
      };
    }

    /// <summary>The index in the array of an index in a view, tested against the view's length first.</summary>
    public IrCall At(IrExpr index, Part part) {
      if (!this._checks.TryGetValue(index.Type, out var name)) {
        this._checks[index.Type] = name = this.Free(this._checks.Count == 0 ? "SpanIndex" : "SpanIndex" + index.Type.Kind);
        var (at, start, length) = (new IrLocal("index", index.Type), new IrLocal("start", IrType.I32), new IrLocal("length", IrType.I32));
        var signed = index.Type.IsSigned;
        IrExpr limit = signed ? new IrLocalRef(length) : new IrConvert(index.Type, new IrLocalRef(length));
        IrExpr outside = new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(at), limit);
        if (signed)
          outside = new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrConst(index.Type, 0)), outside);
        this.Add(name, [at, start, length], outside, IrExceptionClass.IndexOutOfRangeException,
          new IrBinary(IrBinaryOp.Add, new IrLocalRef(start), signed ? new IrLocalRef(at) : new IrConvert(IrType.I32, new IrLocalRef(at))));
      }

      return new IrCall(name, IrType.I32, [index, part.Start, part.Length]);
    }

    /// <summary>The start of a part of a view, tested as <c>Slice</c> tests it.</summary>
    public IrCall Cut(Part whole, IrExpr from, IrExpr count) {
      if (this._cut is null) {
        this._cut = this.Free("SpanSlice");
        var (start, length, first, number) = (new IrLocal("start", IrType.I32), new IrLocal("length", IrType.I32), new IrLocal("from", IrType.I32), new IrLocal("count", IrType.I32));
        // A count that is not negative leaves the length its range, so the last test cannot wrap.
        var outside = new IrBinary(IrBinaryOp.LogicalOr,
          new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, new IrLocalRef(first), I32(0)), new IrBinary(IrBinaryOp.Less, new IrLocalRef(number), I32(0))),
          new IrBinary(IrBinaryOp.Greater, new IrLocalRef(first), new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(length), new IrLocalRef(number))));
        this.Add(this._cut, [start, length, first, number], outside, IrExceptionClass.ArgumentOutOfRangeException, new IrBinary(IrBinaryOp.Add, new IrLocalRef(start), new IrLocalRef(first)));
      }

      return new IrCall(this._cut, IrType.I32, [whole.Start, whole.Length, from, count]);
    }

    private void Add(string name, IrLocal[] parameters, IrExpr outside, IrClassType thrown, IrExpr result)
      => this._added.Add(new IrFunction(name, false, IrType.I32, parameters, [], new IrBlock([
        new IrIf(outside, new IrBlock([new IrThrow(new IrNew(IrType.Object(thrown), IrExceptionClass.Constructor(thrown, 0), []))]), null),
        new IrReturn(result)])));

  }

  /// <summary>Writes the span variables of one body as their arrays and bounds.</summary>
  private sealed class Rewriting {

    private readonly Plan _plan;
    private readonly Scope _scope;
    private readonly HashSet<string> _names;
    private readonly Dictionary<IrLocal, Variable> _variables = [];

    /// <summary>A span variable: what it is read as, and the variables of it an assignment sets, none for another name of a view.</summary>
    private sealed record Variable(Part Part, IrLocal? Array, IrLocal? Start, IrLocal? Length);

    /// <summary>The array parameter of each span parameter: one variable, as the backend tells the places of arrays apart by it.</summary>
    private readonly Dictionary<IrLocal, IrLocal> _arrays = [];

    /// <summary>The array parameter of a span parameter that is later given another array, and the variable that takes it.</summary>
    private readonly List<(IrLocal Parameter, IrLocal Local)> _moved = [];

    public Rewriting(Plan plan, Scope scope, IEnumerable<IrLocal> names) {
      this._plan = plan;
      this._scope = scope;
      // PowerBASIC tells names apart without case.
      this._names = new(names.Select(local => local.Name), StringComparer.OrdinalIgnoreCase);
      foreach (var view in scope.Views)
        this.VariableOf(view, []);
    }

    public List<IrLocal> Temporaries { get; } = [];

    /// <summary>The temporaries one argument sets and a later one reads, which the body declares at its start.</summary>
    private readonly List<IrLocal> _outer = [];

    private bool IsParameter(IrLocal view) => this._scope.Parameters.Contains(view);

    /// <summary>
    /// The variables of a span variable. It reads the array another name holds where every value it is given is a
    /// view of that one array; otherwise it has an array of its own, which shares the one it is given.
    /// </summary>
    private Variable? VariableOf(IrLocal view, HashSet<IrLocal> entered) {
      if (this._variables.TryGetValue(view, out var known))
        return known;
      if (!entered.Add(view))
        return null;

      var sources = this._scope.Sources(view);
      var writes = this._scope.Writes.GetValueOrDefault(view);
      var own = view with { Type = ArrayOf(view.Type) };
      var isOwn = false;
      if (this.IsParameter(view))
        this._arrays[view] = own;
      IrExpr? root = this.IsParameter(view) ? new IrLocalRef(own) : null;
      foreach (var source in sources) {
        var (array, isSelf) = this.Root(source, view, entered);
        if (isSelf)
          continue;
        isOwn |= array is null || root is not null && root != array
          // An array a loop makes anew is another one in the next pass; only a variable declared with it goes with it.
          || array is IrLocalRef { Local: var held } && this._scope.Looped.Contains(held) && writes > 0;
        root ??= array;
      }

      var alias = writes == 0 && sources is [var only] && Uncut(only) is IrLocalRef { Local: var other } && this._scope.Writes.GetValueOrDefault(other) == 0 ? this.VariableOf(other, entered) : null;
      entered.Remove(view);
      if (this._variables.TryGetValue(view, out known))
        return known;
      if (alias is not null)
        return this._variables[view] = new(alias.Part, null, null, null);

      isOwn |= root is null;
      if (isOwn && this.IsParameter(view)) {
        var moved = new IrLocal(this.Name(view.Name + "Array"), own.Type);
        this._moved.Add((own, moved));
        this.Temporaries.Add(moved);
        own = moved;
      }

      IrExpr reads = isOwn ? new IrLocalRef(own) : root!;
      if (!this._scope.Partial.Contains(view))
        return this._variables[view] = new(Part.Whole(reads), isOwn ? own : null, null, null);

      var (start, length) = (new IrLocal(this.Name(view.Name + "Start"), IrType.I32), new IrLocal(this.Name(view.Name + "Length"), IrType.I32));
      return this._variables[view] = new(new(reads, new IrLocalRef(start), new IrLocalRef(length), false), isOwn ? own : null, start, length);
    }

    private static IrExpr Uncut(IrExpr view) => view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } cut && Plan.IsUncut(cut) && cut.Arguments[0].Type.IsView ? Uncut(cut.Arguments[0]) : view;

    /// <summary>The name that holds the array of a view for as long as the function runs, or whether that is the variable's own.</summary>
    private (IrExpr? Array, bool IsSelf) Root(IrExpr view, IrLocal self, HashSet<IrLocal> entered) {
      switch (view) {
        case IrLocalRef { Local: var local } when local == self:
          return (null, true);
        case IrLocalRef { Local: var local }:
          // The array of a variable that is given more than one is no name for any of them.
          return this.VariableOf(local, entered) is { } variable && (variable.Array is null || this._scope.Writes.GetValueOrDefault(local) == 0) ? (variable.Part.Array, false) : (null, false);
        case IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [var source, ..] }:
          return !source.Type.IsArray ? this.Root(source, self, entered)
            : (source is IrLocalRef named && this._scope.Writes.GetValueOrDefault(named.Local) == 0 || this._plan.IsFixed(source) ? source : null, false);
        default:
          return (null, false);
      }
    }

    private string Name(string wanted) {
      var name = wanted;
      for (var number = 2; !this._names.Add(name); ++number)
        name = wanted + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
      return name;
    }

    /// <summary>The parameters that stand for one.</summary>
    public IEnumerable<IrLocal> Parameter(IrLocal parameter) => !this._variables.TryGetValue(parameter, out var variable) ? [parameter]
      : variable.Start is { } start ? [this._arrays[parameter], start, variable.Length!] : [this._arrays[parameter]];

    /// <summary>The locals that stand for one.</summary>
    public IEnumerable<IrLocal> Local(IrLocal local) => this.IsParameter(local) ? [] : !this._variables.TryGetValue(local, out var variable) ? [local]
      : ((IrLocal?[])[variable.Array, variable.Start, variable.Length]).OfType<IrLocal>();

    public IrBlock Body(IrBlock body) {
      var written = this.Block(body);
      return this._moved.Count + this._outer.Count == 0 ? written
        : written with { Statements = [.. this._moved.Select(pair => new IrDeclare(pair.Local, new IrLocalRef(pair.Parameter))), .. this._outer.Select(local => new IrDeclare(local, null)), .. written.Statements] };
    }

    private IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.SelectMany(this.Statement)] };

    private IEnumerable<IrStmt> Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          return [this.Block(block)];
        case IrDeclare declare when this._variables.TryGetValue(declare.Local, out var variable):
          if (declare.Initializer is { } first)
            return this.Assigned(variable, first, true);

          return ((IrLocal?[])[variable.Array, variable.Start, variable.Length]).OfType<IrLocal>().Select(local => new IrDeclare(local, null));
        case IrAssign assign when this._variables.TryGetValue(assign.Local, out var variable):
          return this.Assigned(variable, assign.Value, false);
        case IrStore { Array.Type.IsView: true } store when Plan.CanWrite(this._scope, store.Array):
          var before = new List<IrStmt>();
          var place = this.Place(store.Array, store.Index, before);
          // The element the value reads again, as in s[i] += x, is at the index just tested.
          this._place = place.Index is IrLocalRef && IsPlain(store.Index) && IrTree.Nodes(store.Value).All(node => node is not (IrStep or IrBind or IrBlockValue)) ? (store.Array, store.Index, place) : null;
          var value = this.Expression(store.Value);
          this._place = null;
          return [.. before, store with { Array = place.Array, Index = place.Index, Value = value }];
        case IrExprStmt { Expression: IrStep { Target: IrArrayLoad { Array.Type.IsView: true } target } step } stepping when Plan.CanWrite(this._scope, target.Array):
          var ahead = new List<IrStmt>();
          var stepped = this.Place(target.Array, target.Index, ahead);
          return [.. ahead, stepping with { Expression = step with { Target = stepped } }];
        default:
          return [IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)])];
      }
    }

    /// <summary>A span variable set to a view: its array, where it has one of its own, its start and its length.</summary>
    private List<IrStmt> Assigned(Variable variable, IrExpr view, bool declares) {
      var statements = new List<IrStmt>();
      if (variable is { Array: null, Start: null })
        return statements;

      // A new array is the variable's own, without another name on the way.
      if (variable.Array is { } made && Whole(view) is { } fresh && !IsNamed(fresh)) {
        var array = this.Expression(fresh);
        statements.Add(declares ? new IrDeclare(made, array) : new IrAssign(made, array));
        view = new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [new IrLocalRef(made)]);
      }

      var part = this.Of(view, statements);
      void Set(IrLocal? local, IrExpr value) {
        if (local is not null && value != new IrLocalRef(local))
          statements.Add(declares ? new IrDeclare(local, value) : new IrAssign(local, value));
      }

      // The start and the length are read of the old array before a new one takes its name.
      if (variable is { Array: not null, Start: not null } && !declares && part.Array != variable.Part.Array)
        part = part with { Start = this.Held(part.Start, statements), Length = this.Held(part.Length, statements) };
      Set(variable.Array, part.Array);
      // The length of a new variable is computed once, in front of the test of the cut that reads it.
      if (declares && variable.Length is { } length && part is { Start: IrCall { Arguments: [var inner, var whole, var from, var count] } cut, Length: IrBinary } && count == part.Length) {
        Set(length, part.Length);
        Set(variable.Start, cut with { Arguments = [inner, whole, from, new IrLocalRef(length)] });
        return statements;
      }

      Set(variable.Start, part.Start);
      Set(variable.Length, part.Length);
      return statements;
    }

    private IrLocal Temporary(IrType type, string stem) {
      var local = new IrLocal(this.Name("span" + stem), type);
      this.Temporaries.Add(local);
      return local;
    }

    private IrLocalRef Hold(IrExpr value, string stem, List<IrStmt> before) {
      var local = this.Temporary(value.Type, stem);
      before.Add(new IrDeclare(local, value));
      return new(local);
    }

    /// <summary>A number that is read more than once: a constant as it is, any other in a variable.</summary>
    private IrExpr Held(IrExpr value, List<IrStmt> before) => value is IrConst ? value : this.Hold(value, "Value", before);

    /// <summary>Whether an array has a name that is read again without another array under it: nothing between the reads runs code of the module.</summary>
    private static bool IsNamed(IrExpr array) => array switch {
      IrLocalRef or IrGlobalRef or IrConstRef => true,
      IrFieldLoad load => load.Target is IrLocalRef || IsNamed(load.Target),
      _ => false
    };

    /// <summary>The array a view is made of, when it is all of one that is named where the view is made; <see langword="null"/> for any other view.</summary>
    private static IrExpr? Whole(IrExpr view) => view switch {
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice } cut when Plan.IsUncut(cut) => cut.Arguments[0].Type.IsArray ? cut.Arguments[0] : Whole(cut.Arguments[0]),
      IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } made => new IrNewArray(ArrayOf(made.Type), made.Arguments[0]),
      _ => null
    };

    /// <summary>A view <see cref="Plan.CanWrite"/> accepts as its array and bounds; what has to run first goes before the statement.</summary>
    private Part Of(IrExpr view, List<IrStmt> before) {
      switch (view) {
        case IrLocalRef reference:
          return this._variables[reference.Local].Part;
        case IrBlockValue value:
          before.AddRange(this.Block(value.Body).Statements);
          return this.Of(value.Value, before);
        case IrConditional choice:
          return this.Choice(choice, before);
        case IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } made:
          return Part.Whole(this.Hold(new IrNewArray(ArrayOf(made.Type), this.Expression(made.Arguments[0])), "Array", before));
      }

      var cut = (IrIntrinsic)view;
      var bounds = Plan.IsUncut(cut) ? [] : cut.Arguments.Skip(1).ToList();
      Part whole;
      if (cut.Arguments[0].Type.IsArray) {
        var array = this.Expression(cut.Arguments[0]);
        whole = Part.Whole(IsNamed(array) && (array is IrLocalRef or IrConstRef || bounds.All(IsPlain)) ? array : this.Hold(array, "Array", before));
      } else
        whole = this.Of(cut.Arguments[0], before);

      return bounds.Count == 0 ? whole : this.Cut(whole, bounds, before);
    }

    private static bool IsPlain(IrExpr value) => value is IrConst or IrLocalRef;

    private Part Cut(Part whole, List<IrExpr> bounds, List<IrStmt> before) {
      // A bound that is held is computed before the statement, and so after the cuts inside it are tested.
      if (!bounds.All(IsPlain) && whole.Start is IrCall)
        whole = whole with { Start = this.Hold(whole.Start, "Start", before) };
      var from = bounds[0] is IrConst || bounds.All(IsPlain) ? bounds[0] : this.Hold(this.Expression(bounds[0]), "From", before);
      var count = bounds.Count < 2 ? from is IrConst { Value: 0 } ? whole.Length : new IrBinary(IrBinaryOp.Subtract, whole.Length, from)
        : IsPlain(bounds[1]) ? bounds[1] : this.Hold(this.Expression(bounds[1]), "Count", before);
      return new(whole.Array, this._plan.Cut(whole, from, count), count, false);
    }

    /// <summary>The view a condition chooses, in an array and bounds that either branch sets.</summary>
    private Part Choice(IrConditional choice, List<IrStmt> before) {
      var array = this.Temporary(ArrayOf(choice.Type), "Array");
      var isWhole = Plan.IsWhole(this._scope, choice);
      var bounds = isWhole ? [] : (IrLocal[])[this.Temporary(IrType.I32, "Start"), this.Temporary(IrType.I32, "Length")];
      IrBlock Branch(IrExpr view) {
        var statements = new List<IrStmt>();
        var part = this.Of(view, statements);
        statements.Add(new IrAssign(array, part.Array));
        statements.AddRange(bounds.Zip([part.Start, part.Length], (local, value) => new IrAssign(local, value)));
        return new IrBlock(statements);
      }

      before.AddRange([new IrDeclare(array, null), .. bounds.Select(local => new IrDeclare(local, null)), new IrIf(this.Expression(choice.Condition), Branch(choice.WhenTrue), Branch(choice.WhenFalse))]);
      return isWhole ? Part.Whole(new IrLocalRef(array)) : new(new IrLocalRef(array), new IrLocalRef(bounds[0]), new IrLocalRef(bounds[1]), false);
    }

    /// <summary>The element a statement stores into while the value it stores is written: the view, the index in it and the element of the array.</summary>
    private (IrExpr View, IrExpr Index, IrArrayLoad Element)? _place;

    /// <summary>The element a statement writes, its tested index in a variable: tested once, and before the value is computed.</summary>
    private IrArrayLoad Place(IrExpr view, IrExpr index, List<IrStmt> before) {
      var place = this.Element(view, index, before);
      return place.Index is IrCall tested ? new(place.Array, this.Hold(tested, "At", before)) : place;
    }

    /// <summary>An element of a view as one of its array; the bounds of a whole array are its own.</summary>
    private IrArrayLoad Element(IrExpr view, IrExpr index, List<IrStmt> before) {
      if (this._place is { } written && written.View == view && written.Index == index)
        return written.Element;

      var part = this.Of(view, before);
      var at = this.Expression(index);
      return new(part.Array, part.IsWhole ? at : this._plan.At(at, part));
    }

    private static IrExpr After(List<IrStmt> before, IrExpr value) => before.Count == 0 ? value : new IrBlockValue(new IrBlock([.. before]), value);

    private IrExpr Expression(IrExpr expression) {
      var before = new List<IrStmt>();
      switch (expression) {
        case IrLocalRef reference when this._variables.TryGetValue(reference.Local, out var variable):
          // What no case below reads apart is a view again, which the pass after this one or the backend answers.
          return new IrIntrinsic(IrIntrinsicOp.ViewOf, expression.Type, variable.Part.IsWhole ? [variable.Part.Array] : [variable.Part.Array, variable.Part.Start, variable.Part.Length]);
        case IrArrayLoad { Array.Type.IsView: true } load when Plan.CanWrite(this._scope, load.Array):
          var element = this.Element(load.Array, load.Index, before);
          return After(before, element);
        case IrStep { Target: IrArrayLoad { Array.Type.IsView: true } target } step when Plan.CanWrite(this._scope, target.Array):
          var stepped = this.Element(target.Array, target.Index, before);
          return After(before, step with { Target = stepped });
        case IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [{ Type.IsView: true } view] } when Plan.CanWrite(this._scope, view):
          var measured = this.Of(view, before);
          // The start of a cut is where the cut is tested.
          if (measured.Start is IrCall)
            this.Hold(measured.Start, "Start", before);
          return After(before, measured.Length);
        case IrBlockValue value:
          return new IrBlockValue(this.Block(value.Body), this.Expression(value.Value));
        case IrLambda lambda:
          var inner = new Rewriting(this._plan, this._plan.Of(lambda), lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals));
          var body = inner.Body(lambda.Body);
          return lambda with { Locals = [.. lambda.Locals.SelectMany(inner.Local), .. inner.Temporaries], Body = body };
      }

      if (this._plan.Call(expression, this.Expression, this.Argument) is { } call)
        return call;

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

    /// <summary>A span argument as the array, and the bounds where the parameter takes them.</summary>
    private IReadOnlyList<IrExpr> Argument(IrExpr view, bool takesPart) {
      if (!takesPart && Whole(view) is { } given and not IrConstRef)
        return [this.Expression(given)];

      var before = new List<IrStmt>();
      var part = Plan.CanWrite(this._scope, view) ? this.Of(view, before)
        : Part.Whole(this.Hold(new IrIntrinsic(IrIntrinsicOp.ViewToArray, ArrayOf(view.Type), [this.Expression(view)]), "Array", before));
      // A table is passed to nobody, so the call gets a copy of it.
      if (part.Array is IrConstRef table) {
        var copy = this.Hold(new IrNewArray(ArrayOf(view.Type), new IrArrayLength(table)), "Array", before);
        before.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [table, I32(0), copy, I32(0), new IrArrayLength(table)])));
        part = part with { Array = copy };
      }

      if (!takesPart)
        return [After(before, part.Array)];

      // The bounds are arguments of their own, outside the block that computes what they read.
      var read = IrTree.Nodes(part.Start).Concat(IrTree.Nodes(part.Length)).OfType<IrLocalRef>().Select(reference => reference.Local).ToHashSet();
      for (var index = 0; index < before.Count; ++index)
        if (before[index] is IrDeclare declare && read.Contains(declare.Local)) {
          this._outer.Add(declare.Local);
          before[index] = declare.Initializer is { } value ? new IrAssign(declare.Local, value) : new IrBlock([]);
        }

      return [After(before, part.Array), part.Start, part.Length];
    }

  }

  /// <summary>Takes the tests out of one function whose index lies in the view anyway.</summary>
  private sealed class Proof(IrFunction function, IReadOnlySet<string> checks) {

    private readonly Lazy<RangeAnalysis> _ranges = new(() => new(function));
    private readonly Lazy<RelationalAnalysis> _relations = new(() => new(function));

    public IrFunction Rewritten() => checks.Contains(function.Name) || IrBlockValues.Holds(function) || !IrTree.Nodes(function.Body).Any(this.IsCheck)
      ? function : function with { Body = this.Block(function.Body) };

    private bool IsCheck(IrExpr node) => node is IrCall call && checks.Contains(call.Function);

    private IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select((statement, index) => this.Statement(block, statement, index))] };

    private IrStmt Statement(IrBlock block, IrStmt statement, int index) {
      if (statement is IrBlock inner)
        return this.Block(inner);

      var points = Points(block, index);
      var expressions = IrTree.Expressions(statement);
      var written = expressions.SelectMany(IrTree.Nodes).SelectMany(node => node switch {
        IrStep { Target: IrLocalRef target } => (IrLocal[])[target.Local],
        IrBind bind => [bind.Local],
        _ => []
      }).ToHashSet();
      return IrTree.With(statement, [.. expressions.Select(expression => this.Expression(expression, points, written, []))], [.. IrTree.Blocks(statement).Select(this.Block)]);
    }

    /// <summary>
    /// The points whose facts hold wherever a statement evaluates its expressions: the one before it, and for the
    /// condition of a loop the end of each pass too; none where a <c>continue</c> goes round that end.
    /// </summary>
    private static ProgramPoint[] Points(IrBlock block, int index) {
      var before = new ProgramPoint(block, index);
      return block.Statements[index] switch {
        IrFor loop => [before, ProgramPoint.End(loop.Step)],
        IrWhile loop => IrBodies.Statements(loop.Body).Any(inner => inner is IrContinue) ? [] : [before, ProgramPoint.End(loop.Body)],
        IrDoWhile loop => IrBodies.Statements(loop.Body).Any(inner => inner is IrContinue) ? [] : [ProgramPoint.End(loop.Body)],
        IrTry => [],
        _ => [before]
      };
    }

    private IrExpr Expression(IrExpr expression, ProgramPoint[] points, HashSet<IrLocal> written, IReadOnlyList<IrExpr> passed) {
      if (expression is IrLambda)
        return expression;
      // The right side of an and runs where its left side holds.
      if (expression is IrBinary { Op: IrBinaryOp.LogicalAnd } both)
        return new IrBinary(IrBinaryOp.LogicalAnd, this.Expression(both.Left, points, written, passed), this.Expression(both.Right, points, written, [.. passed, .. Conjuncts(both.Left)])) { Origins = both.Origins };
      if (this.IsCheck(expression) && IrTree.Operands(expression) is [var index, var start, var length] && this.Lies(index, length, points, written, passed))
        return new IrBinary(IrBinaryOp.Add, start, index);

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Expression(operand, points, written, passed))]);
    }

    private static IEnumerable<IrExpr> Conjuncts(IrExpr condition) => condition is IrBinary { Op: IrBinaryOp.LogicalAnd } both ? Conjuncts(both.Left).Concat(Conjuncts(both.Right)) : [condition];

    private bool Lies(IrExpr index, IrExpr length, ProgramPoint[] points, HashSet<IrLocal> written, IReadOnlyList<IrExpr> passed) {
      if (points.Length == 0 || index.Type != IrType.I32 || !IrTree.Nodes(index).Concat(IrTree.Nodes(length)).All(node => node is not IrLocalRef { Local: var local } || !written.Contains(local)))
        return false;
      if (!IrTree.Nodes(index).Concat(IrTree.Nodes(length)).All(node => node is IrLocalRef or IrConst or IrBinary or IrUnary or IrConvert))
        return false;

      var (above, below) = (new IrBinary(IrBinaryOp.GreaterOrEqual, index, I32(0)), new IrBinary(IrBinaryOp.Less, index, length));
      return this.Holds(above, points, passed) && this.Holds(below, points, passed);
    }

    private bool Holds(IrBinary comparison, ProgramPoint[] points, IReadOnlyList<IrExpr> passed) {
      var mirrored = new IrBinary(comparison.Op == IrBinaryOp.Less ? IrBinaryOp.Greater : IrBinaryOp.LessOrEqual, comparison.Right, comparison.Left);
      if (passed.Contains(comparison) || passed.Contains(mirrored))
        return true;

      try {
        return points.All(point => this._ranges.Value.Decide(comparison, point) == Truth.True || this._relations.Value.Decide(comparison, point) == Truth.True);
      } catch (FactBudgetException) {
        // The analysis gave up: the test stays.
        return false;
      }
    }

  }

}
