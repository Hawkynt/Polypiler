using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Which variables, parameters, results, fields, globals and elements of arrays of <c>bigint</c> a <c>std::uint64_t</c> holds
/// (<see cref="CppWords"/>). Two kinds do:
/// <list type="bullet">
/// <item>One whose every value is in <c>[0, 2^64)</c>, by the masks, the types and the counted loops that make it.</item>
/// <item>One of which every read needs the low 64 bits alone: they depend on the low 64 bits of the operands of
/// <c>+ - *</c>, <c>&amp; | ^</c>, <c>-</c>, <c>~</c> and a shift to the left (the lemma of demanded bits, O0062).</item>
/// </list>
/// Both are the largest set that agrees with itself: all of them at first, less every one a write or a read refutes.
/// </summary>
internal sealed class CppWordFacts {

  private enum PlaceKind {

    /// <summary>A variable of a function, or the elements of one that is an array.</summary>
    Local,

    /// <summary>What a function gives.</summary>
    Result,

    /// <summary>The fields of one name, whatever class has them.</summary>
    Field,

    Global

  }

  /// <summary>What holds a number: a variable of the function <paramref name="Name"/>, or what has that name itself.</summary>
  private readonly record struct Place(PlaceKind Kind, string Name, IrLocal? Local = null) {

    public static Place Of(string function, IrLocal local) => new(PlaceKind.Local, function, local);

    public static Place Result(string function) => new(PlaceKind.Result, function);

  }

  private readonly Dictionary<string, IrFunction> _internal;

  /// <summary>The values each place is given, with the function they stand in; <see langword="null"/> for one a counted loop shows to be a word.</summary>
  private readonly Dictionary<Place, List<(string Function, IrExpr? Value)>> _writes = [];

  private readonly HashSet<Place> _exact = [];

  private readonly HashSet<Place> _low = [];

  /// <summary>The results others than the module get too, which keep their type: what is known of them is only their values.</summary>
  private readonly HashSet<Place> _seen = [];

  /// <summary>The counters of the loops around what is looked at, and the counts of the shifts.</summary>
  private readonly CppWordCounters _counters;

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>The variables of the function that is looked at of which its statements do not show every write.</summary>
  private HashSet<IrLocal> _hidden = [];

  /// <summary>Finds the places of a module.</summary>
  /// <param name="module">The module.</param>
  public CppWordFacts(IrModule module) {
    this._internal = Internal(module);
    this._functions = module.Functions.ToDictionary(function => function.Name);
    this._counters = new(this.GivesBack);
    foreach (var function in module.Functions) {
      foreach (var local in Candidates(function, this._internal.ContainsKey(function.Name)))
        this._writes[Place.Of(function.Name, local)] = [];
      if (function.ReturnType.IsBigInt) {
        this._writes[Place.Result(function.Name)] = [];
        if (!this._internal.ContainsKey(function.Name))
          this._seen.Add(Place.Result(function.Name));
      }
    }

    foreach (var place in Fields(module).Select(name => new Place(PlaceKind.Field, name)).Concat(Globals(module).Select(name => new Place(PlaceKind.Global, name))))
      this._writes[place] = [];

    foreach (var global in module.Globals)
      if (global is { Type.IsBigInt: true, Initializer: { } first })
        this.Written("", new(PlaceKind.Global, global.Name), first);
    foreach (var function in module.Functions) {
      this._hidden = Hidden(function);
      this.Collect(function.Name, function.Body, true);
    }

    this._exact.UnionWith(this._writes.Keys);
    while (this._exact.RemoveWhere(place => this._writes[place].Any(write => write.Value is { } value && !this.IsWord(write.Function, value))) > 0) { }

    this._low.UnionWith(this._writes.Keys.Where(place => !this._exact.Contains(place) && !this._seen.Contains(place)));
    for (var before = -1; before != this._low.Count;) {
      before = this._low.Count;
      foreach (var function in module.Functions)
        this.Read(function.Name, function.Body, true);
    }
  }

  /// <summary>Whether a variable, or the elements of one that is an array, is held in a <c>u64</c>.</summary>
  /// <param name="function">The function the variable is of.</param>
  /// <param name="local">The variable.</param>
  public bool Holds(string function, IrLocal local) => this.Holds(Place.Of(function, local));

  /// <summary>Whether the result of a function is returned in a <c>u64</c>.</summary>
  /// <param name="function">The function.</param>
  public bool Returns(string function) => this.Holds(Place.Result(function));

  /// <summary>Whether a field is a <c>u64</c>.</summary>
  /// <param name="field">The field.</param>
  public bool Holds(IrField field) => field.Type.IsBigInt && this.Holds(new Place(PlaceKind.Field, field.Name));

  /// <summary>Whether a global is a <c>u64</c>.</summary>
  /// <param name="global">The global.</param>
  public bool Holds(IrGlobal global) => global.Type.IsBigInt && this.Holds(new Place(PlaceKind.Global, global.Name));

  /// <summary>Whether every value of an expression is in <c>[0, 2^64)</c>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="value">The expression, of type <c>bigint</c>.</param>
  public bool IsWord(string function, IrExpr value) => this.Bits(function, value) <= 64;

  private bool Holds(Place place) => this._exact.Contains(place) && !this._seen.Contains(place) || this._low.Contains(place);

  /// <summary>The place an expression of type <c>bigint</c> reads.</summary>
  private static Place? Read(string function, IrExpr expression) => expression.Type.IsBigInt ? expression switch {
    IrLocalRef { Local: var local } => Place.Of(function, local),
    IrArrayLoad { Array: IrLocalRef { Local: var array } } => Place.Of(function, array),
    IrFieldLoad { Field.Name: var name } => new(PlaceKind.Field, name),
    IrGlobalRef { Global.Name: var name } => new(PlaceKind.Global, name),
    _ => Callee(expression) is { } callee ? Place.Result(callee) : null
  } : null;

  /// <summary>The function that runs for a call; <see langword="null"/> where the class of an object decides, and for what is no call.</summary>
  /// <param name="expression">The expression.</param>
  public static string? Callee(IrExpr expression) => expression switch {
    IrCall call => call.Function,
    IrMethodCall { Kind: IrMethodCallKind.Direct or IrMethodCallKind.Base } call => call.Method.Function,
    _ => null
  };

  /// <summary>
  /// The names of the fields that hold a <c>bigint</c> and are no part of the interface of a class: each is private or
  /// internal in the source, or begins with an underscore, as JavaScript marks what others leave alone. Its class is no
  /// record, has no property for it and can be declared anew, and no first value of a global reads it.
  /// </summary>
  /// <param name="module">The module.</param>
  public static IReadOnlyList<string> Fields(IrModule module) {
    var read = First(module).OfType<IrFieldLoad>().Select(load => load.Field.Name).Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrFieldLoad>().Select(load => load.Field.Name)).ToHashSet();
    return [.. module.Types.SelectMany(type => type.Fields.Where(field => field.Type.IsBigInt).Select(field => (field.Name, IsInternal: type is IrClassType { IsRecord: false } owner && owner.PropertyOf(field) is null && IsInternal(field.Visibility, field.Name))))
      .GroupBy(field => field.Name, field => field.IsInternal).Where(group => group.All(isInternal => isInternal) && !read.Contains(group.Key)).Select(group => group.Key)
      .Where(name => CppWordClasses.CanChange(module, field => field.Type.IsBigInt && field.Name == name))];
  }

  /// <summary>The names of the globals that hold a <c>bigint</c>, which C++ writes in a namespace without a name; not those of a class, and none another first value reads.</summary>
  private static IEnumerable<string> Globals(IrModule module) => module.Globals.Where(global => global.Type.IsBigInt).Select(global => global.Name)
    .Except(module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).Select(field => field.Name))
    .Except(First(module).OfType<IrGlobalRef>().Select(read => read.Global.Name))
    .Except(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrGlobalRef>().Select(read => read.Global.Name));

  private static IEnumerable<IrExpr> First(IrModule module) => module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes);

  private static bool IsInternal(IrVisibility visibility, string name) => visibility is IrVisibility.Private or IrVisibility.Internal || name.StartsWith('_');

  /// <summary>
  /// The functions only calls of the module reach, whose parameters and result may change their types: none that is
  /// public, a constructor, used as a value, called by the first value of a global, or of a library, and of the methods
  /// those alone that are no part of the interface of their class and that a call names itself.
  /// </summary>
  /// <param name="module">The module.</param>
  public static Dictionary<string, IrFunction> Internal(IrModule module) {
    var types = module.Types.OfType<IrClassType>().ToList();
    var methods = types.SelectMany(type => type.Methods).Where(method => method is { Kind: IrMethodKind.Method, IsVirtual: false, Implements.Count: 0 } && IsInternal(method.Visibility, method.Name)).Select(method => method.Function).ToHashSet();
    var others = types.SelectMany(type => type.Functions).Where(function => !methods.Contains(function))
      .Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(reference => reference.Function))
      .Concat(First(module).Select(Callee).OfType<string>())
      .Concat(module.Implementations.Select(pair => pair.Function))
      .ToHashSet();
    return module.Functions.Where(function => (!function.IsPublic || methods.Contains(function.Name)) && function.Defaults.Count == 0 && !others.Contains(function.Name)).ToDictionary(function => function.Name);
  }

  /// <summary>The variables of a function that something else than its statements reads or writes: a closure, a reference, an expression.</summary>
  private static HashSet<IrLocal> Hidden(IrFunction function) {
    var hidden = IrReferences.Bound(function).ToHashSet();
    foreach (var node in IrTree.Nodes(function.Body))
      switch (node) {
        case IrLambda lambda:
          hidden.UnionWith(lambda.Captures);
          hidden.UnionWith(lambda.Parameters);
          hidden.UnionWith(lambda.Locals);
          break;
        case IrBind bind:
          hidden.Add(bind.Local);
          break;
      }

    return hidden;
  }

  /// <summary>The variables of a function whose every read and write the pass sees.</summary>
  private static IEnumerable<IrLocal> Candidates(IrFunction function, bool isInternal) {
    var hidden = Hidden(function);
    foreach (var statement in Statements(function.Body))
      switch (statement) {
        case IrForEachCollection loop:
          hidden.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence loop:
          hidden.Add(loop.Element);
          break;
      }

    var arrays = Arrays(function);
    return (isInternal ? function.Parameters.Concat(function.Locals) : function.Locals.Except(function.Parameters))
      .Where(local => !hidden.Contains(local) && (local.Type.IsBigInt || arrays.Contains(local))).Distinct();
  }

  /// <summary>The variables that hold arrays of <c>bigint</c> the function makes for them alone: nothing else than an element or the length of one is used.</summary>
  private static HashSet<IrLocal> Arrays(IrFunction function) {
    var arrays = function.Locals.Except(function.Parameters).Where(local => local.Type is { IsArray: true, Element.IsBigInt: true }).ToHashSet();
    if (arrays.Count == 0)
      return arrays;

    void Uses(IrExpr expression) {
      if (expression is IrLocalRef { Local: var used })
        arrays.Remove(used);
      foreach (var (operand, index) in IrTree.Operands(expression).Select((operand, index) => (operand, index)))
        if (index != 0 || operand is not IrLocalRef || expression is not (IrArrayLoad or IrArrayLength))
          Uses(operand);
      foreach (var statement in Bodies(expression).SelectMany(Statements))
        In(statement);
    }

    void In(IrStmt statement) {
      foreach (var expression in IrTree.Expressions(statement))
        if (statement is not IrStore { Array: IrLocalRef } store || !ReferenceEquals(expression, store.Array))
          Uses(expression);
      if (Written(statement) is ( { } local, var value) && value is not (null or IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }))
        arrays.Remove(local);
    }

    foreach (var statement in Statements(function.Body))
      In(statement);
    return arrays;
  }

  private static (IrLocal? Local, IrExpr? Value) Written(IrStmt statement) => statement switch {
    IrDeclare declaration => (declaration.Local, declaration.Initializer),
    IrAssign assignment => (assignment.Local, assignment.Value),
    _ => default
  };

  /// <summary>The blocks of statements inside an expression, its operands not looked into.</summary>
  private static IEnumerable<IrBlock> Bodies(IrExpr expression) => expression switch {
    IrLambda lambda => [lambda.Body],
    IrBlockValue value => [value.Body],
    _ => []
  };

  private static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

  // ---- writes ----

  private void Written(string function, Place place, IrExpr? value) {
    if (this._writes.TryGetValue(place, out var writes))
      writes.Add((function, value));
  }

  /// <summary>Collects the values the statements of a block give to places; <paramref name="returns"/> is whether a <c>return</c> in it is one of the function.</summary>
  private void Collect(string function, IrBlock block, bool returns) => this.Collect(function, block, returns, []);

  /// <summary>What a counted loop gathers a word in: a variable, or a field of the object a variable holds.</summary>
  private readonly record struct Cell(IrLocal Local, string? Field);

  /// <summary>The cell a statement writes and the value it is given, <see langword="null"/> for a variable that is only declared.</summary>
  private static (Cell? Cell, IrExpr? Value) Given(IrStmt statement) => statement switch {
    IrFieldStore { Target: IrLocalRef { Local: var target } } store => (new(target, store.Field.Name), store.Value),
    _ when Written(statement) is ( { } local, var value) => (new(local, null), value),
    _ => default
  };

  /// <summary>Forgets what a statement may change: the variables it writes, the fields of the names it stores, whatever object has them, and every field where it calls something.</summary>
  private void Forget(Dictionary<Cell, BigInteger> known, IrStmt statement) {
    var block = new IrBlock([statement]);
    var writes = Assigned(block);
    var stored = IrBodies.Statements(block).OfType<IrFieldStore>().Select(store => store.Field.Name).ToHashSet();
    var calls = this.Calls(statement);
    foreach (var cell in known.Keys.Where(cell => writes.ContainsKey(cell.Local) || cell.Field is { } field && (calls || stored.Contains(field))).ToList())
      known.Remove(cell);
  }

  /// <summary>How often the statements of a block give a variable another value; a store into a field of the object it holds does not.</summary>
  private static Dictionary<IrLocal, int> Assigned(IrBlock block) {
    var writes = IrBodies.Writes(block);
    foreach (var store in IrBodies.Statements(block).OfType<IrFieldStore>())
      if (store.Target is IrLocalRef { Type.IsObject: true, Local: var target } && --writes[target] == 0)
        writes.Remove(target);
    foreach (var declared in IrBodies.Statements(block).OfType<IrDeclare>())
      writes[declared.Local] = writes.GetValueOrDefault(declared.Local) + 1;
    return writes;
  }

  /// <summary>Whether something runs in a statement that may write a field the statement does not show.</summary>
  private bool Calls(IrStmt statement) => IrTree.Nodes(statement).Any(node => node is IrCall call && !this.GivesBack(call) || node is IrMethodCall or IrInvoke or IrNew or IrLambda or IrBlockValue)
    || IrBodies.Statements(new([statement])).Any(inner => inner is IrForEachSequence or IrForEachCollection or IrUsing or IrYield or IrYieldFrom);

  private void Collect(string function, IrBlock block, bool returns, Dictionary<Cell, BigInteger> known) {
    foreach (var statement in block.Statements) {
      foreach (var expression in IrTree.Expressions(statement))
        this.Collect(function, expression);

      if (statement is IrBlock inner) {
        this.Collect(function, inner, returns, known);
        continue;
      }

      switch (statement) {
        case IrStore { Array: IrLocalRef { Local: var array } } store:
          this.Written(function, Place.Of(function, array), store.Value);
          break;
        case IrReturn { Value: { } value } when returns:
          this.Written(function, Place.Result(function), value);
          break;
        case IrFieldStore store:
          this.Written(function, new(PlaceKind.Field, store.Field.Name), store.Value);
          break;
        case IrGlobalAssign assignment:
          this.Written(function, new(PlaceKind.Global, assignment.Global.Name), assignment.Value);
          break;
      }

      if (Written(statement) is ( { } local, { } written))
        foreach (var value in local.Type.IsArray ? written is IrIntrinsic literal ? literal.Arguments : [] : [written])
          this.Written(function, Place.Of(function, local), value);

      if (Given(statement) is ( { } cell, var given)) {
        this.Forget(known, statement);
        if (!this._hidden.Contains(cell.Local) && (given is null ? BigInteger.Zero : Constant(given)) is { } constant)
          known[cell] = constant;
        else
          known.Remove(cell);
        continue;
      }

      var blocks = IrTree.Blocks(statement);
      if (blocks.Count > 0 && CppCounters.CounterOf(statement) is { } counter && CppCounters.LoopOf(statement, counter) is { } loop
        && known.TryGetValue(new(counter, null), out var start) && this._counters.Of(loop, counter, start) is var (least, most, passes)) {
        this._counters.Enter(counter, (least, most));
        this.CollectPass(function, loop.Body, returns, this.Gathers(function, loop.Condition, loop.Body, passes, known));
        this._counters.Leave(counter);
        this.Collect(function, loop.Step, returns, []);
      } else
        foreach (var nested in blocks)
          this.Collect(function, nested, returns, []);

      this.Forget(known, statement);
    }
  }

  /// <summary>Collects a pass of a counted loop, in which the values some cells are given are known to be words.</summary>
  private void CollectPass(string function, IrBlock body, bool returns, HashSet<Cell> gathered) {
    Dictionary<Cell, BigInteger> known = [];
    foreach (var statement in body.Statements)
      if (Given(statement) is ( { } cell, { } value) && gathered.Contains(cell)) {
        this.Collect(function, value);
        this.Written(function, cell.Field is { } field ? new(PlaceKind.Field, field) : Place.Of(function, cell.Local), null);
      } else {
        this.Collect(function, new IrBlock([statement]), returns, known);
      }
  }

  private void Collect(string function, IrExpr expression) {
    if (Callee(expression) is { } name && this._internal.TryGetValue(name, out var callee))
      foreach (var (parameter, argument) in callee.Parameters.Zip(IrTree.Operands(expression)))
        this.Written(function, Place.Of(name, parameter), argument);

    this._counters.Note(expression);
    foreach (var operand in IrTree.Operands(expression))
      this.Collect(function, operand);
    foreach (var body in Bodies(expression))
      this.Collect(function, body, expression is IrBlockValue);
  }

  /// <summary>
  /// What a counted loop gathers a word in: eight times <c>value = value &lt;&lt; 8 | next</c>, where the variable or the
  /// field holds nothing in front of the loop and every pass moves as many bits as <c>next</c> has.
  /// </summary>
  private HashSet<Cell> Gathers(string function, IrExpr condition, IrBlock body, long passes, Dictionary<Cell, BigInteger> known) {
    var writes = Assigned(body);
    bool IsWrittenOnce(Cell cell) => cell.Field is not { } field ? writes[cell.Local] == 1
      : !writes.ContainsKey(cell.Local) && IrBodies.Statements(body).OfType<IrFieldStore>().Count(store => store.Field.Name == field) == 1 && !body.Statements.Prepend(new IrExprStmt(condition)).Any(this.Calls);
    return [.. body.Statements.Where(statement => statement is IrAssign or IrFieldStore && Given(statement) is ( { } cell, IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Add } joined)
      && known.TryGetValue(cell, out var first) && first.IsZero && IsWrittenOnce(cell)
      && (Moved(joined.Left, cell) ?? Moved(joined.Right, cell)) is { } count
      && this.Unread(function, Moved(joined.Left, cell) is null ? joined.Left : joined.Right) is { } bits && bits <= count && passes * count <= 64)
      .Select(statement => Given(statement).Cell!.Value)];
  }

  /// <summary>The bits a value has by its types and masks alone, while the places are still being collected.</summary>
  private int? Unread(string function, IrExpr value) => IrTree.Nodes(value).Any(node => Read(function, node) is not null) ? null : this.Bits(function, value);

  private static long? Moved(IrExpr value, Cell cell)
    => value is IrBinary { Op: IrBinaryOp.ShiftLeft, Left: var moved, Right: IrConst { Value: > 0 and <= 64 and var count } }
      && (cell.Field is null ? moved is IrLocalRef { Local: var local } && local == cell.Local : moved is IrFieldLoad { Target: IrLocalRef { Local: var target }, Field.Name: var field } && target == cell.Local && field == cell.Field) ? count : null;

  private static BigInteger? Constant(IrExpr value) => value switch {
    IrBigConst constant => constant.Value,
    IrConst { Type: { IsInteger: true, IsEnum: false } type } constant => IrBigInts.Of(type, constant.Value),
    IrConvert { Type: { IsBigInt: true }, Operand: { } operand } => Constant(operand),
    _ => CppWordCounters.Number(value)
  };

  // ---- values ----

  /// <summary>The number of bits that hold every value of an expression, which is then not negative; <see langword="null"/> where none is known.</summary>
  private int? Bits(string function, IrExpr value) {
    switch (value) {
      case IrBigConst { Value.Sign: >= 0 } constant:
        return (int)constant.Value.GetBitLength();
      case IrConvert { Type.IsBigInt: true } conversion:
        return Bits(conversion.Operand);
      case IrConditional choice:
        return Max(this.Bits(function, choice.WhenTrue), this.Bits(function, choice.WhenFalse));
      case IrBinary { Type.IsBigInt: true } binary:
        break;
      default:
        return Read(function, value) is { } place && this._exact.Contains(place) ? 64 : null;
    }

    var operation = (IrBinary)value;
    var left = this.Bits(function, operation.Left);
    if (operation is { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight, Right: var count })
      return (operation.Op, count) switch {
        (_, _) when left is null => null,
        (IrBinaryOp.ShiftLeft, IrConst { Value: >= 0 and <= 64 and var by }) => left + (int)by,
        (IrBinaryOp.ShiftRight, IrConst { Value: >= 0 and var by }) => (int)System.Math.Max(0, left.Value - by),
        (IrBinaryOp.ShiftLeft, _) when this.MostOf(count) is { } most and <= 64 => left + most,
        (IrBinaryOp.ShiftRight, _) when this.MostOf(count) is not null => left,
        _ => null
      };

    var right = this.Bits(function, operation.Right);
    return operation.Op switch {
      // The two's complement of a value that is not negative has no bit above its own, whatever the other one is.
      IrBinaryOp.And => left is { } a && right is { } b ? System.Math.Min(a, b) : left ?? right,
      IrBinaryOp.Or or IrBinaryOp.Xor => Max(left, right),
      IrBinaryOp.Add => Max(left, right) + 1,
      IrBinaryOp.Multiply => left + right,
      IrBinaryOp.Divide when right is not null => left,
      IrBinaryOp.Remainder when left is not null => right,
      _ => null
    };
  }

  private static int? Max(int? left, int? right) => left is { } a && right is { } b ? System.Math.Max(a, b) : null;

  /// <summary>The bits of a value of a fixed width that is not negative.</summary>
  private static int? Bits(IrExpr value) => value switch {
    IrConst { Type.IsInteger: true, Value: >= 0 } constant => (int)((BigInteger)constant.Value).GetBitLength(),
    { Type: { IsInteger: true, IsSigned: false, Bits: var bits } } => bits,
    IrBinary { Op: IrBinaryOp.And } mask => Bits(mask.Right) ?? Bits(mask.Left),
    // A length, and what a wider type, or a double, holds of a narrow one, is not negative either.
    IrArrayLength => 31,
    IrConvert { Operand: { Type.IsInteger: true } operand } widened when Bits(operand) is { } bits && bits < (widened.Type.IsFloat ? 54 : widened.Type.Bits) => bits,
    _ => null
  };

  /// <summary>Whether a count is known to be from 0 to 63.</summary>
  /// <param name="count">The count of a shift.</param>
  public bool Count(IrExpr count) => this.MostOf(count) <= 63;

  /// <summary>The most a count can be that is not negative, by its own bits or by the counters in it.</summary>
  private int? MostOf(IrExpr count) => Bits(count) is <= 6 and var bits ? (1 << bits) - 1 : (int?)this._counters.MostOf(count);

  /// <summary>Whether a call gives back its argument, or throws where that is a number with a fraction, as <c>BigInt(64 - n)</c> does.</summary>
  /// <param name="call">The call.</param>
  public bool GivesBack(IrCall call) => this._functions.GetValueOrDefault(call.Function) is { } function && IsIntegerTest(function);

  private static bool IsIntegerTest(IrFunction function) => function is {
    Parameters: [var number],
    Body.Statements: [IrIf { Condition: IrBinary { Op: IrBinaryOp.NotEqual, Left: IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [IrLocalRef { Local: var cut }] }, Right: IrLocalRef { Local: var whole } }, Then.Statements: [IrThrow], Else: null }, IrReturn { Value: IrLocalRef { Local: var given } }]
  } && cut == number && whole == number && given == number;

  // ---- reads ----

  private void Read(string function, IrBlock block, bool returns) {
    foreach (var statement in block.Statements) {
      var value = statement switch {
        IrStore { Array: IrLocalRef { Local: var array } } store when this.Holds(Place.Of(function, array)) => store.Value,
        IrFieldStore store when this.Holds(store.Field) => store.Value,
        IrGlobalAssign assignment when this.Holds(assignment.Global) => assignment.Value,
        IrReturn { Value: { } returned } when returns && this.Returns(function) => returned,
        _ when Written(statement) is ( { } local, { } written) && this.Holds(Place.Of(function, local)) => written,
        _ => null
      };
      foreach (var expression in IrTree.Expressions(statement))
        this.Read(function, expression, ReferenceEquals(expression, value));
      foreach (var inner in IrTree.Blocks(statement))
        this.Read(function, inner, returns);
    }
  }

  /// <summary>Goes through the reads of an expression, of which the low 64 bits alone are needed, or the whole value.</summary>
  private void Read(string function, IrExpr expression, bool low) {
    if (!low && Read(function, expression) is { } place)
      this._low.Remove(place);

    var operands = IrTree.Operands(expression);
    for (var index = 0; index < operands.Count; ++index)
      this.Read(function, operands[index], this.NeedsLow(function, expression, index, low));
    foreach (var body in Bodies(expression))
      this.Read(function, body, expression is IrBlockValue);
  }

  private bool NeedsLow(string function, IrExpr expression, int index, bool low) => expression switch {
    IrConvert { Type: { IsInteger: true, Bits: <= 64 }, Contract: IrConversion.Wrap, Operand.Type.IsBigInt: true } => true,
    IrBinary { Op: IrBinaryOp.And, Type.IsBigInt: true } mask => low || this.IsWord(function, mask.Left) || this.IsWord(function, mask.Right),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor, Type.IsBigInt: true } => low,
    IrBinary { Op: IrBinaryOp.ShiftLeft, Type.IsBigInt: true } shift => low && index == 0 && (Bits(shift.Right) is not null || this.MostOf(shift.Right) is not null),
    IrUnary { Type.IsBigInt: true } => low,
    IrConditional { Type.IsBigInt: true } => low && index > 0,
    IrCall or IrMethodCall => Callee(expression) is { } name && this._internal.TryGetValue(name, out var callee) && this.Holds(Place.Of(name, callee.Parameters[index])),
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } => low,
    _ => false
  };

}
