using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Spans over new memory (#3736): <c>Span&lt;int&gt; t = stackalloc int[64]</c> is an <c>int[]</c>. A view is an object
/// around an array, a first element and a length; where it is all of an array nothing else names, the array alone does
/// for its elements, its length, a fill and a part of it. Where the view as a whole is asked for too - passed to a
/// function, copied, compared, read as a word - the local stays beside the array, as the one view of it (#4282).
/// A parameter that every call gives such an array takes the array (#4384).
/// </summary>
internal sealed class JvmWholeViews {

  /// <summary>What the name of such an array begins with, which no name of a source does.</summary>
  private const string Prefix = "#array ";

  /// <summary>The views that are arrays, and those arrays. Two blocks may each hold a local of one name and type: the emitter tells them apart as objects, and so does this.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _arrays;

  /// <summary>Those of the views the function asks for as a whole: one view of each array, made beside it.</summary>
  private readonly HashSet<IrLocal> _whole;

  /// <summary>The parameters of the module that take an array, by function and position.</summary>
  private readonly IReadOnlySet<(string Function, int Index)> _parameters;

  private JvmWholeViews(IEnumerable<IrLocal> views, HashSet<IrLocal> whole, IReadOnlySet<(string Function, int Index)> parameters) {
    this._whole = whole;
    this._parameters = parameters;
    this._arrays = views.ToDictionary<IrLocal, IrLocal, IrLocal>(view => view, view => new IrLocal(Prefix + view.Name, ArrayOf(view.Type)), ReferenceEqualityComparer.Instance);
  }

  /// <summary>The module with those spans as arrays.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var parameters = Parameters(module);
    var functions = module.Functions.Select(function => Rewritten(function, parameters)).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  private static IrFunction Rewritten(IrFunction function, IReadOnlySet<(string Function, int Index)> parameters) {
    var uses = Uses.Of(function, parameters);
    return uses.Views.Count == 0 && !uses.Hands ? function : new JvmWholeViews(uses.Views, uses.Whole, parameters).Function(function);
  }

  /// <summary>
  /// The parameters that every call gives all of a new array, and that do with it what an array can. A function hands its
  /// parameter on to another one or to itself, so all are taken for such at first, and the rest is taken away until nothing changes.
  /// </summary>
  private static HashSet<(string Function, int Index)> Parameters(IrModule module) {
    var candidates = module.Functions.Where(function => !function.IsPublic && function.Defaults.Count == 0)
      .SelectMany(function => function.Parameters.Select((parameter, index) => (Parameter: parameter, Key: (function.Name, index))))
      .Where(entry => IsView(entry.Parameter)).Select(entry => entry.Key).ToHashSet();
    if (candidates.Count == 0)
      return candidates;

    var called = Reached(module);
    candidates.RemoveWhere(parameter => !called.Contains(parameter.Name));
    var before = -1;
    while (candidates.Count != before) {
      before = candidates.Count;
      foreach (var function in module.Functions) {
        var uses = Uses.Of(function, candidates);
        candidates.RemoveWhere(parameter => parameter.Name == function.Name && !uses.IsArray(function.Parameters[parameter.index]));
        candidates.ExceptWith(uses.Refused);
      }
    }

    return candidates;
  }

  /// <summary>
  /// The functions that calls in the bodies of functions reach, and nothing else: no value, no method, no closure. The
  /// first value of a global may call one, but holds no view to give it (<see cref="IrVerifier.IsStaticInitializer"/>).
  /// </summary>
  private static HashSet<string> Reached(IrModule module) {
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    var called = Called(nodes).ToHashSet(StringComparer.Ordinal);
    called.ExceptWith(Called(nodes.OfType<IrLambda>().SelectMany(lambda => IrTree.Nodes(lambda.Body))));
    called.ExceptWith(nodes.OfType<IrFunctionRef>().Select(reference => reference.Function));
    called.ExceptWith(module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))));
    return called;
  }

  private static IEnumerable<string> Called(IEnumerable<IrExpr> nodes) => nodes.OfType<IrCall>().Select(call => call.Function);

  /// <summary>Whether a variable is a view an array may do for.</summary>
  private static bool IsView(IrLocal local) => local.Type is { IsView: true, IsVolatile: false };

  private static IrType ArrayOf(IrType view) => IrType.Array(view.Element!);

  /// <summary>Whether a value is a view of all of an array it makes.</summary>
  private static bool Makes(IrExpr value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } => true,
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }] } => true,
    IrConditional choice => Makes(choice.WhenTrue) && Makes(choice.WhenFalse),
    _ => false
  };

  /// <summary>Whether an operation asks its view for no more than its array has.</summary>
  private static bool IsOfArray(IrExpr operation) => operation is IrArrayLoad or IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.Slice or IrIntrinsicOp.ViewFill };

  /// <summary>The variable an argument is all of: named itself, or by a read-only view of it.</summary>
  private static IrLocalRef? Named(IrExpr argument) => argument switch {
    IrLocalRef mention => mention,
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrLocalRef { Type.IsView: true } mention] } => mention,
    _ => null
  };

  /// <summary>Takes from the views of a function each one that has a value an array does not do for, is captured or bound, and tells how the others are used.</summary>
  private sealed class Uses {

    private readonly IReadOnlySet<(string Function, int Index)> _parameters;

    /// <summary>What the calls give the parameters that take an array.</summary>
    private readonly List<((string Function, int Index) Parameter, IrExpr Value)> _given = [];

    private Uses(HashSet<IrLocal> views, IReadOnlySet<(string Function, int Index)> parameters) {
      this.Views = views;
      this._parameters = parameters;
    }

    /// <summary>Looks at a function.</summary>
    /// <param name="function">The function.</param>
    /// <param name="parameters">The parameters of the module taken for arrays.</param>
    public static Uses Of(IrFunction function, IReadOnlySet<(string Function, int Index)> parameters) {
      var own = function.Parameters.Where((_, index) => parameters.Contains((function.Name, index)));
      var uses = new Uses(function.Locals.Where(IsView).Concat(own).ToHashSet<IrLocal>(ReferenceEqualityComparer.Instance), parameters);
      if (uses.Views.Count == 0 && parameters.Count == 0)
        return uses;

      uses.Block(function.Body);
      // Without an access to an element or the length the array saves nothing.
      uses.Views.RemoveWhere(view => uses.Whole.Contains(view) && !uses.Parts.Contains(view));
      return uses;
    }

    /// <summary>The views that are arrays.</summary>
    public HashSet<IrLocal> Views { get; }

    /// <summary>Whether the function calls one that takes an array.</summary>
    public bool Hands => this._given.Count > 0;

    /// <summary>The parameters the function gives something else than all of a new array.</summary>
    public IEnumerable<(string Function, int Index)> Refused
      => this._given.Where(given => !Makes(given.Value) && !(Named(given.Value) is { Local: var local } && this.Views.Contains(local))).Select(given => given.Parameter);

    /// <summary>Whether an array does all a parameter is asked for: a view made beside it would be one more object.</summary>
    public bool IsArray(IrLocal parameter) => this.Views.Contains(parameter) && this.Parts.Contains(parameter) && !this.Whole.Contains(parameter);

    /// <summary>The views asked for as a whole.</summary>
    public HashSet<IrLocal> Whole { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The views an array does something for.</summary>
    public HashSet<IrLocal> Parts { get; } = new(ReferenceEqualityComparer.Instance);

    private void Block(IrBlock block) {
      foreach (var statement in block.Statements)
        this.Statement(statement);
    }

    private void Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock inner:
          this.Block(inner);
          return;
        case IrDeclare declaration:
          this.Write(declaration.Local, declaration.Initializer);
          return;
        case IrAssign assignment:
          this.Write(assignment.Local, assignment.Value);
          return;
        case IrStore { Array: IrLocalRef stored } store:
          this.Parts.Add(stored.Local);
          this.Expression(store.Index);
          this.Expression(store.Value);
          return;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Expression(expression);
      foreach (var block in IrTree.Blocks(statement))
        this.Block(block);
    }

    private void Write(IrLocal local, IrExpr? value) {
      if (value is null || !Makes(value))
        this.Views.Remove(local);
      if (value is not null)
        this.Expression(value);
    }

    private void Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef mention:
          this.Whole.Add(mention.Local);
          return;
        case IrLambda lambda:
          this.Views.ExceptWith(lambda.Captures);
          return;
        case IrBind bind:
          this.Views.Remove(bind.Local);
          break;
        case IrBlockValue value:
          this.Block(value.Body);
          break;
        case IrCall call:
          for (var index = 0; index < call.Arguments.Count; ++index)
            this.Argument((call.Function, index), call.Arguments[index]);
          return;
      }

      var operands = IrTree.Operands(expression);
      var part = IsOfArray(expression) ? operands[0] as IrLocalRef : null;
      if (part is not null)
        this.Parts.Add(part.Local);
      foreach (var operand in part is null ? operands : operands.Skip(1))
        this.Expression(operand);
    }

    private void Argument((string Function, int Index) parameter, IrExpr value) {
      var takesArray = this._parameters.Contains(parameter);
      if (takesArray)
        this._given.Add((parameter, value));
      if (takesArray && Named(value) is { } mention)
        this.Parts.Add(mention.Local);
      else
        this.Expression(value);
    }

  }

  // --------------------------------------------------------- The arrays

  private IrFunction Function(IrFunction function) => function with {
    Parameters = [.. function.Parameters.Select(parameter => this._arrays.GetValueOrDefault(parameter, parameter))],
    Locals = [.. function.Locals.SelectMany(this.Declared)],
    Body = this.Block(function.Body)
  };

  /// <summary>The variables a local is now: its array, itself for the view of it, or both.</summary>
  private IEnumerable<IrLocal> Declared(IrLocal local) {
    if (this._arrays.TryGetValue(local, out var array))
      yield return array;
    if (array is null || this._whole.Contains(local))
      yield return local;
  }

  private IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statements)]);

  /// <summary>A statement, and behind one that makes an array the one that makes the view of it.</summary>
  private IEnumerable<IrStmt> Statements(IrStmt statement) {
    yield return this.Statement(statement);
    var made = statement switch {
      IrDeclare declaration => declaration.Local,
      IrAssign assignment => assignment.Local,
      _ => null
    };
    if (made is null || !this._whole.Contains(made) || !this._arrays.TryGetValue(made, out var array))
      yield break;

    var view = new IrIntrinsic(IrIntrinsicOp.ViewOf, made.Type, [new IrLocalRef(array)]);
    yield return statement is IrDeclare ? new IrDeclare(made, view) : new IrAssign(made, view);
  }

  private IrStmt Statement(IrStmt statement) => statement switch {
    IrBlock block => this.Block(block),
    IrDeclare { Initializer: { } value } declaration when this._arrays.TryGetValue(declaration.Local, out var array) => declaration with { Local = array, Initializer = this.Made(value) },
    IrStore { Array: IrLocalRef stored } store when this.Array(stored) is { } array => store with { Array = array, Index = this.Expression(store.Index), Value = this.Expression(store.Value) },
    IrAssign assignment when this._arrays.TryGetValue(assignment.Local, out var array) => assignment with { Local = array, Value = this.Made(assignment.Value) },
    _ => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)])
  };

  /// <summary>The array a mention of a view stands for, or <see langword="null"/>.</summary>
  private IrLocalRef? Array(IrExpr mention)
    => mention is IrLocalRef { Local: var local } && this._arrays.TryGetValue(local, out var array) ? new(array) { Origins = mention.Origins } : null;

  /// <summary>The array of a value that <see cref="Makes"/> one.</summary>
  private IrExpr Made(IrExpr value) => value switch {
    IrConditional choice => new IrConditional(this.Expression(choice.Condition), this.Made(choice.WhenTrue), this.Made(choice.WhenFalse)) { Origins = choice.Origins },
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } memory => new IrNewArray(ArrayOf(memory.Type), this.Expression(memory.Arguments[0])) { Origins = memory.Origins },
    _ => this.Expression(((IrIntrinsic)value).Arguments[0])
  };

  /// <summary>What a call gives a parameter that takes an array.</summary>
  private IrExpr Given(IrExpr argument) => Named(argument) is { } mention ? this.Array(mention)! : this.Made(argument);

  private IrExpr Expression(IrExpr expression) {
    switch (expression) {
      case IrLocalRef or IrLambda:
        return expression;
      case IrBlockValue value:
        return value with { Body = this.Block(value.Body), Value = this.Expression(value.Value) };
      case IrCall call:
        return call with { Arguments = [.. call.Arguments.Select((argument, index) => this._parameters.Contains((call.Function, index)) ? this.Given(argument) : this.Expression(argument))] };
    }

    var isOfArray = IsOfArray(expression);
    IReadOnlyList<IrExpr> operands = [.. IrTree.Operands(expression).Select((operand, index) => isOfArray && index == 0 && this.Array(operand) is { } array ? array : this.Expression(operand))];
    return isOfArray && expression is IrIntrinsic intrinsic && operands[0].Type.IsArray ? OnArray(intrinsic, operands) : IrTree.With(expression, operands);
  }

  /// <summary>An operation on a view as the one on its array.</summary>
  private static IrExpr OnArray(IrIntrinsic operation, IReadOnlyList<IrExpr> operands) => operation.Op switch {
    IrIntrinsicOp.ViewLength => new IrArrayLength(operands[0]) { Origins = operation.Origins },
    IrIntrinsicOp.Slice => operation with { Op = IrIntrinsicOp.ViewOf, Arguments = operands },
    _ => operation with { Op = IrIntrinsicOp.ArrayFill, Arguments = operands }
  };

}
