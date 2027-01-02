using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>How a <c>std::uint64_t</c> can hold the numbers of a place.</summary>
internal enum CppWordPlace {

  /// <summary>It cannot, or the place holds no <c>bigint</c>.</summary>
  None,

  /// <summary>Every value is a word.</summary>
  Exact,

  /// <summary>Every read needs the low 64 bits alone.</summary>
  Low

}

/// <summary>
/// Which variables, parameters, results, fields, globals and elements of arrays of <c>bigint</c> a <c>std::uint64_t</c> holds
/// (<see cref="CppWords"/>). Two kinds do:
/// <list type="bullet">
/// <item>One whose every value is in <c>[0, 2^64)</c>, by the masks, the types and the counted loops that make it.</item>
/// <item>One of which every read needs the low 64 bits alone: they depend on the low 64 bits of the operands of
/// <c>+ - *</c>, <c>&amp; | ^</c>, <c>-</c>, <c>~</c> and a shift to the left (the lemma of demanded bits, O0062), and on those of
/// a number shifted to the right where a mask or a type leaves no bit from above: <c>x &gt;&gt; 56 &amp; 255</c>.</item>
/// </list>
/// Both are the largest set that agrees with itself: all of them at first, less every one a write or a read refutes.
/// </summary>
internal sealed class CppWordFacts {

  private enum PlaceKind {

    /// <summary>A variable of a function.</summary>
    Local,

    /// <summary>The elements of the arrays of a group (<see cref="CppWordArrays"/>).</summary>
    Elements,

    /// <summary>What a function gives.</summary>
    Result,

    /// <summary>The fields of one name, whatever class has them.</summary>
    Field,

    Global

  }

  /// <summary>What holds a number: a variable of the function <paramref name="Name"/>, the elements of a group, or what has that name itself.</summary>
  private readonly record struct Place(PlaceKind Kind, string Name, IrLocal? Local = null, object? Group = null) {

    public static Place Of(string function, IrLocal local) => new(PlaceKind.Local, function, local);

    public static Place Result(string function) => new(PlaceKind.Result, function);

    /// <summary>The elements of a group; <see langword="null"/> for arrays that keep their type.</summary>
    public static Place? Elements(object? group) => group is null ? null : new(PlaceKind.Elements, "", null, group);

  }

  private readonly Dictionary<string, IrFunction> _internal;

  private readonly CppWordArrays _arrays;

  /// <summary>The values each place is given, with the function they stand in; <see langword="null"/> for one a counted loop shows to be a word.</summary>
  private readonly Dictionary<Place, List<(string Function, IrExpr? Value)>> _writes = [];

  private readonly HashSet<Place> _exact = [];

  private readonly HashSet<Place> _low = [];

  /// <summary>The results others than the module get too, which keep their type: what is known of them is only their values.</summary>
  private readonly HashSet<Place> _seen = [];

  /// <summary>
  /// The variables a counted loop takes apart, <c>low = word &amp; 255; word = word &gt;&gt; 8</c>, with the low bits that are
  /// still those of the number in its last pass, as a word has nothing to move down from above bit 64, and the statement that moves them.
  /// </summary>
  private readonly Dictionary<Place, (int Left, IrStmt Move)> _apart = [];

  /// <summary>The variables each loop of the function that is looked at takes apart, with the statements that do and by how many bits, where its passes are few enough.</summary>
  private Dictionary<IrStmt, List<(IrLocal Local, IrStmt Move, int Count)>> _takes = [];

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

    var (fields, globals) = (Fields(module), Globals(module));
    this._arrays = new(module, this._internal, fields, globals);
    foreach (var place in fields.Select(name => new Place(PlaceKind.Field, name)).Concat(globals.Select(name => new Place(PlaceKind.Global, name))).Concat(this._arrays.All.Select(group => Place.Elements(group)!.Value)))
      this._writes[place] = [];

    var arguments = CppWordCounters.Arguments(this._internal, module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Select(node => (Callee(node) ?? "", node)));
    foreach (var global in module.Globals)
      if (global.Initializer is { } first) {
        this.Written("", new(PlaceKind.Global, global.Name), first);
        this.Collect("", first);
      }
    foreach (var function in module.Functions) {
      this._hidden = Hidden(function);
      this._counters.Begin(function, this._hidden, arguments.GetValueOrDefault(function.Name) ?? []);
      this._takes = this.Takes(function);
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

  /// <summary>Whether a variable, or the elements of the arrays it holds, is held in a <c>u64</c>.</summary>
  /// <param name="function">The function the variable is of.</param>
  /// <param name="local">The variable.</param>
  public bool Holds(string function, IrLocal local) => this.Holds(this.PlaceOf(function, local));

  /// <summary>Whether a variable held in a <c>u64</c> is one a counted loop takes apart, whose reads need no bit its word does not have.</summary>
  /// <param name="function">The function the variable is of.</param>
  /// <param name="local">The variable.</param>
  public bool IsTakenApart(string function, IrLocal local) => this.Holds(function, local) && this._apart.ContainsKey(Place.Of(function, local));

  /// <summary>Whether the elements of the arrays an expression of a function gives are held in <c>u64</c>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="array">The expression.</param>
  public bool HoldsElements(string function, IrExpr array) => this.Holds(Place.Elements(this._arrays.Of(function, array)));

  /// <summary>Whether the result of a function, or the elements of the arrays it gives, is returned in a <c>u64</c>.</summary>
  /// <param name="function">The function.</param>
  public bool Returns(string function) => this.Holds(Place.Result(function)) || this.Holds(Place.Elements(this._arrays.OfResult(function)));

  /// <summary>Whether a field, or the elements of the arrays it holds, is a <c>u64</c>.</summary>
  /// <param name="field">The field.</param>
  public bool Holds(IrField field) => this.Holds(field.Type.IsBigInt ? new Place(PlaceKind.Field, field.Name) : CppWordArrays.IsArray(field.Type) ? Place.Elements(this._arrays.Of(field)) : null);

  /// <summary>Whether a global, or the elements of the arrays it holds, is a <c>u64</c>.</summary>
  /// <param name="global">The global.</param>
  public bool Holds(IrGlobal global) => this.Holds(global.Type.IsBigInt ? new Place(PlaceKind.Global, global.Name) : Place.Elements(this._arrays.Of(global)));

  /// <summary>Whether every value of an expression is in <c>[0, 2^64)</c>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="value">The expression, of type <c>bigint</c>.</param>
  public bool IsWord(string function, IrExpr value) => this.Bits(function, value) <= 64;

  /// <summary>How the result and the parameters of a function are held.</summary>
  /// <param name="function">The function.</param>
  public IReadOnlyList<CppWordPlace> Places(IrFunction function) => [
    this.Of(function.ReturnType.IsBigInt ? Place.Result(function.Name) : Place.Elements(this._arrays.OfResult(function.Name))),
    .. function.Parameters.Select(parameter => this.Of(this.PlaceOf(function.Name, parameter)))
  ];

  private Place? PlaceOf(string function, IrLocal local) => local.Type.IsBigInt ? Place.Of(function, local) : Place.Elements(this._arrays.Of(function, local));

  private CppWordPlace Of(Place? held) => held is not { } place ? CppWordPlace.None
    : this._exact.Contains(place) && !this._seen.Contains(place) ? CppWordPlace.Exact
    : this._low.Contains(place) ? CppWordPlace.Low : CppWordPlace.None;

  private bool Holds(Place? held) => this.Of(held) != CppWordPlace.None;

  /// <summary>The place an expression of type <c>bigint</c> reads.</summary>
  private Place? Read(string function, IrExpr expression) => expression.Type.IsBigInt ? expression switch {
    IrLocalRef { Local: var local } => Place.Of(function, local),
    IrArrayLoad { Array: var array } => Place.Elements(this._arrays.Of(function, array)),
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } => Place.Elements(this._arrays.Of(function, list)),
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
  /// The names of the fields that hold a <c>bigint</c>, or arrays of them, and are no part of the interface of a class: each is private or
  /// internal in the source, or begins with an underscore, as JavaScript marks what others leave alone. Its class is no
  /// record, has no property for it and can be declared anew, and no first value of a global reads it.
  /// </summary>
  /// <param name="module">The module.</param>
  public static IReadOnlyList<string> Fields(IrModule module) {
    var read = First(module).OfType<IrFieldLoad>().Select(load => load.Field.Name).Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrFieldLoad>().Select(load => load.Field.Name)).ToHashSet();
    return [.. module.Types.SelectMany(type => type.Fields.Where(field => CppWordArrays.Holds(field.Type)).Select(field => (field.Name, IsInternal: type is IrClassType { IsRecord: false } owner && owner.PropertyOf(field) is null && IsInternal(field.Visibility, field.Name))))
      .GroupBy(field => field.Name, field => field.IsInternal).Where(group => group.All(isInternal => isInternal) && !read.Contains(group.Key)).Select(group => group.Key)
      .Where(name => CppWordClasses.CanChange(module, field => CppWordArrays.Holds(field.Type) && field.Name == name))];
  }

  /// <summary>The names of the globals that hold a <c>bigint</c>, or arrays of them, which C++ writes in a namespace without a name; not those of a class, and none another first value reads.</summary>
  private static IReadOnlyList<string> Globals(IrModule module) => [.. module.Globals.Where(global => CppWordArrays.Holds(global.Type)).Select(global => global.Name)
    .Except(module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).Select(field => field.Name))
    .Except(First(module).OfType<IrGlobalRef>().Select(read => read.Global.Name))
    .Except(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrGlobalRef>().Select(read => read.Global.Name))];

  private static IEnumerable<IrExpr> First(IrModule module) => module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes);

  internal static bool IsInternal(IrVisibility visibility, string name) => visibility is IrVisibility.Private or IrVisibility.Internal || name.StartsWith('_');

  /// <summary>
  /// The functions only calls of the module reach, whose parameters and result may change their types: none that is
  /// public, a constructor, used as a value, called by the first value of a global, or of a library, and of the methods
  /// those alone that are no part of the interface of their class and that a call names itself.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="withLibrary">Whether those legalization copied from Polypiler's own libraries count, which keep the types of their numbers.</param>
  public static Dictionary<string, IrFunction> Internal(IrModule module, bool withLibrary = false) {
    var types = module.Types.OfType<IrClassType>().ToList();
    var methods = types.SelectMany(type => type.Methods).Where(method => method is { Kind: IrMethodKind.Method, IsVirtual: false, Implements.Count: 0 } && IsInternal(method.Visibility, method.Name)).Select(method => method.Function).ToHashSet();
    var others = types.SelectMany(type => type.Functions).Where(function => !methods.Contains(function))
      .Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(reference => reference.Function))
      .Concat(First(module).Select(Callee).OfType<string>())
      .Concat(withLibrary ? [] : module.Implementations.Select(pair => pair.Function))
      .ToHashSet();
    return module.Functions.Where(function => (!function.IsPublic || methods.Contains(function.Name)) && function.Defaults.Count == 0 && !others.Contains(function.Name)).ToDictionary(function => function.Name);
  }

  /// <summary>The variables of a function that something else than its statements reads or writes: a closure, a reference, an expression.</summary>
  internal static HashSet<IrLocal> Hidden(IrFunction function) {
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

  /// <summary>The variables of <c>bigint</c> of a function whose every read and write the pass sees.</summary>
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

    return (isInternal ? function.Parameters.Concat(function.Locals) : function.Locals.Except(function.Parameters))
      .Where(local => !hidden.Contains(local) && local.Type.IsBigInt).Distinct();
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
        case IrStore store:
          this.Element(function, store.Array, store.Value);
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

      if (Written(statement) is ( { } local, { } written)) {
        this.Written(function, Place.Of(function, local), written);
        this._counters.Hold(local, written);
      }

      if (Given(statement) is ( { } cell, var given)) {
        this.Forget(known, statement);
        if (!this._hidden.Contains(cell.Local) && (given is null ? BigInteger.Zero : Constant(given)) is { } constant)
          known[cell] = constant;
        else
          known.Remove(cell);
        continue;
      }

      var blocks = IrTree.Blocks(statement);
      var counted = blocks.Count > 0 && CppCounters.CounterOf(statement) is { } stepped && CppCounters.LoopOf(statement, stepped) is { } stepping && known.TryGetValue(new(stepped, null), out var first) ? (stepped, stepping, first) : default((IrLocal, IrFor, BigInteger)?);
      if (counted is var (counter, loop, start) && this._counters.Of(loop, counter, start) is var (least, most, passes)) {
        foreach (var (taken, move, count) in this._takes.GetValueOrDefault(statement) ?? [])
          if (64 - (passes - 1) * count is > 0 and var left)
            this._apart[Place.Of(function, taken)] = ((int)left, move);

        this._counters.Enter(counter, (least, most));
        this.CollectPass(function, loop.Body, returns, this.Gathers(function, loop.Condition, loop.Body, passes, known));
        this._counters.Leave(counter);
        this.Collect(function, loop.Step, returns, []);
      } else {
        var rising = counted is var (up, risen, from) && from.Sign >= 0 && CppWordCounters.Rises(risen, up) ? up : null;
        if (rising is not null)
          this._counters.Enter(rising);
        foreach (var nested in blocks)
          this.Collect(function, nested, returns, []);
        if (rising is not null)
          this._counters.Leave(rising);
      }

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

  /// <summary>
  /// What the loops of a function take apart: a variable their body moves down by a constant once, which is given a whole
  /// number in front of the loop each time the loop is reached, and which nothing reads but the statements of the body in
  /// front of that move.
  /// </summary>
  private Dictionary<IrStmt, List<(IrLocal Local, IrStmt Move, int Count)>> Takes(IrFunction function) {
    var takes = new Dictionary<IrStmt, List<(IrLocal, IrStmt, int)>>(ReferenceEqualityComparer.Instance);
    Dictionary<IrLocal, int>? reads = null;
    void Block(IrBlock block, HashSet<IrLocal> given) {
      foreach (var statement in block.Statements) {
        if (CppCounters.CounterOf(statement) is { } counter && CppCounters.LoopOf(statement, counter) is { Body: var body })
          foreach (var (at, move) in body.Statements.Index())
            if (move is IrAssign { Local: var local, Value: IrBinary { Op: IrBinaryOp.ShiftRight, Left: IrLocalRef { Type.IsBigInt: true, Local: var moved }, Right: var by } } && moved == local
              && Constant(by) is { } count && count > 0 && count <= 64 && given.Contains(local) && !this._hidden.Contains(local) && Assigned(body)[local] == 1
              && Reads(body.Statements.Take(at)).GetValueOrDefault(local) + 1 == (reads ??= Reads(function.Body.Statements))[local])
              (takes.TryGetValue(statement, out var known) ? known : takes[statement] = []).Add((local, move, (int)count));
        // A block of its own, as JavaScript has one around a loop with its counter, is reached with what stands in front of it.
        foreach (var inner in statement is IrBlock same ? [same] : IrTree.Blocks(statement))
          Block(inner, inner == statement ? [.. given] : []);
        if (Written(statement) is ( { } written, not null))
          given.Add(written);
      }
    }

    Block(function.Body, [.. function.Parameters]);
    return takes;
  }

  /// <summary>How often statements read each variable.</summary>
  private static Dictionary<IrLocal, int> Reads(IEnumerable<IrStmt> statements)
    => statements.SelectMany(IrTree.Nodes).OfType<IrLocalRef>().GroupBy(read => read.Local).ToDictionary(reads => reads.Key, reads => reads.Count());

  /// <summary>Notes a value that an array is given, as an element.</summary>
  private void Element(string function, IrExpr array, IrExpr value) {
    if (value.Type.IsBigInt && Place.Elements(this._arrays.Of(function, array)) is { } place)
      this.Written(function, place, value);
  }

  /// <summary>The array an expression puts elements in, and the first of its operands that is one; <see langword="null"/> for any other expression.</summary>
  private static (IrExpr Array, int First)? Stores(IrExpr expression) => expression switch {
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListOf } => (expression, 0),
    IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, _] } => (list, 1),
    IrCollection { Op: IrCollectionOp.ListSet or IrCollectionOp.ListInsert, Arguments: [var list, _, _] } => (list, 2),
    _ => null
  };

  private void Collect(string function, IrExpr expression) {
    if (Stores(expression) is var (array, first))
      foreach (var element in IrTree.Operands(expression).Skip(first))
        this.Element(function, array, element);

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
      && this.Unread(function, Moved(joined.Left, cell) is null ? joined.Left : joined.Right, body.Statements.TakeWhile(before => before != statement), writes) is { } bits && bits <= count && passes * count <= 64)
      .Select(statement => Given(statement).Cell!.Value)];
  }

  /// <summary>
  /// The bits a value has by its types and masks alone, while the places are still being collected and none is known to be
  /// a word; of a variable those of the value a pass declares it with in front.
  /// </summary>
  private int? Unread(string function, IrExpr value, IEnumerable<IrStmt> before, Dictionary<IrLocal, int> writes) {
    IrExpr Given(IrExpr read) => read is IrLocalRef { Local: var local } && writes.GetValueOrDefault(local) == 1 && !this._hidden.Contains(local)
      && before.OfType<IrDeclare>().FirstOrDefault(declaration => declaration.Local == local) is { Initializer: { } given } ? given : read;
    return this.Bits(function, value is IrConvert conversion ? conversion with { Operand = Given(conversion.Operand) } : Given(value));
  }

  private static long? Moved(IrExpr value, Cell cell)
    => value is IrBinary { Op: IrBinaryOp.ShiftLeft, Left: var moved, Right: IrConst { Value: > 0 and <= 64 and var count } }
      && (cell.Field is null ? moved is IrLocalRef { Local: var local } && local == cell.Local : moved is IrFieldLoad { Target: IrLocalRef { Local: var target }, Field.Name: var field } && target == cell.Local && field == cell.Field) ? count : null;

  /// <summary>The number an expression of constants is; <see langword="null"/> for any other.</summary>
  /// <param name="value">The expression.</param>
  public static BigInteger? Constant(IrExpr value) => value switch {
    IrBigConst constant => constant.Value,
    IrConst { Type: { IsInteger: true, IsEnum: false } type } constant => IrBigInts.Of(type, constant.Value),
    IrConvert { Type: { IsBigInt: true }, Operand: { } operand } => Constant(operand),
    // (1n << 64n) - 1n
    IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft, Left: var moved, Right: var count } when Constant(count) is { } by && by >= 0 && by <= 1024 => Constant(moved) << (int)by,
    IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: var left, Right: var right } sum when Constant(left) is { } a && Constant(right) is { } b => sum.Op == IrBinaryOp.Add ? a + b : a - b,
    _ => CppWordCounters.Number(value)
  };

  // ---- values ----

  /// <summary>The number of bits that hold every value of an expression, which is then not negative; <see langword="null"/> where none is known.</summary>
  private int? Bits(string function, IrExpr value) {
    switch (value) {
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } when Constant(value) is { Sign: >= 0 } number:
        return (int)number.GetBitLength();
      // 2^n - 1 has n bits.
      case IrBinary { Op: IrBinaryOp.Subtract, Left: IrBinary { Op: IrBinaryOp.ShiftLeft, Left: var one, Right: var ones }, Right: var last } when Constant(one)?.IsOne == true && Constant(last)?.IsOne == true && this.MostOf(ones) is { } bits:
        return bits;
      case IrBigConst { Value.Sign: >= 0 } constant:
        return (int)constant.Value.GetBitLength();
      case IrConvert { Type.IsBigInt: true } conversion:
        return this.Bits(conversion.Operand);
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
  private int? Bits(IrExpr value) => value switch {
    IrConst { Type.IsInteger: true, Value: >= 0 } constant => (int)((BigInteger)constant.Value).GetBitLength(),
    IrConstRef { Type: { IsInteger: true, IsEnum: false }, Constant: var named } => Bits(named),
    IrArrayLoad { Type: { IsInteger: true, IsEnum: false }, Array: IrConstRef { Constant: var table } } => Bits(table),
    IrCall { Type.IsInteger: true } call when this.Masked(call) is { } bits => bits,
    { Type: { IsInteger: true, IsSigned: false, Bits: var bits } } => bits,
    IrBinary { Op: IrBinaryOp.And } mask => this.Bits(mask.Right) ?? this.Bits(mask.Left),
    // A length, and what a wider type, or a double, holds of a narrow one, is not negative either.
    IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } => 31,
    IrConvert { Operand: { Type.IsInteger: true } operand } widened when this.Bits(operand) is { } bits && bits < (widened.Type.IsFloat ? 54 : widened.Type.Bits) => bits,
    _ => null
  };

  /// <summary>The bits of a constant of the module, of a table those of its largest element; <see langword="null"/> where a value is negative.</summary>
  private static int? Bits(IrModuleConst constant) {
    var type = constant.Type.Element ?? constant.Type;
    var values = constant.Values.Select(value => IrBigInts.Of(type, value)).ToList();
    return values.Any(value => value.Sign < 0) ? null : values.Max(value => (int?)value.GetBitLength());
  }

  /// <summary>The bits of what a function gives that does nothing but lay one argument on the other as a mask, as <c>And32(x, 255)</c> does; <see langword="null"/> for any other call.</summary>
  private int? Masked(IrCall call) {
    if (this._functions.GetValueOrDefault(call.Function) is not { Parameters: [var one, var other], Body.Statements: [IrReturn { Value: { } result }] })
      return null;

    int? Of(IrExpr value) => value switch {
      IrConvert { Type: { IsInteger: true, Bits: var width }, Operand: { Type.IsInteger: true } operand } when Of(operand) is { } bits && bits < width => bits,
      IrBinary { Op: IrBinaryOp.And, Left: IrLocalRef { Local: var left }, Right: IrLocalRef { Local: var right } } when left == one && right == other => this.Bits(call.Arguments[1]) ?? this.Bits(call.Arguments[0]),
      _ => null
    };
    return Of(result);
  }

  /// <summary>Whether a count is known to be from 0 to 63.</summary>
  /// <param name="count">The count of a shift.</param>
  public bool Count(IrExpr count) => this.MostOf(count) <= 63;

  /// <summary>The most a count can be that is not negative, by its own bits or by the counters in it; <see langword="null"/> where it may be negative or nothing is known.</summary>
  /// <param name="count">The count of a shift.</param>
  public int? MostOf(IrExpr count) => CppWordCounters.Number(count) is >= 0 and var number ? (int)number : (int?)this._counters.MostOf(count) ?? (this.Bits(count) is <= 6 and var bits ? (1 << bits) - 1 : null);

  /// <summary>Whether a call gives back its argument, or throws where that is a number with a fraction, as <c>BigInt(64 - n)</c> does.</summary>
  /// <param name="call">The call.</param>
  public bool GivesBack(IrCall call) => this._functions.GetValueOrDefault(call.Function) is { } function && IsIntegerTest(function);

  /// <summary>Whether a function gives back its argument, or throws where that is a number with a fraction.</summary>
  /// <param name="function">The function.</param>
  public static bool IsIntegerTest(IrFunction function) => function is {
    Parameters: [var number],
    Body.Statements: [IrIf { Condition: IrBinary { Op: IrBinaryOp.NotEqual, Left: IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [IrLocalRef { Local: var cut }] }, Right: IrLocalRef { Local: var whole } }, Then.Statements: [IrThrow], Else: null }, IrReturn { Value: IrLocalRef { Local: var given } }]
  } && cut == number && whole == number && given == number;

  // ---- reads ----

  private void Read(string function, IrBlock block, bool returns) {
    foreach (var statement in block.Statements) {
      // What moves the next bits of a variable down reads none of them itself. A function and its copy may share it.
      if (statement is IrAssign { Local: var taken } && this._apart.TryGetValue(Place.Of(function, taken), out var apart) && ReferenceEquals(apart.Move, statement))
        continue;

      var value = statement switch {
        IrStore store when this.HoldsElements(function, store.Array) => store.Value,
        IrFieldStore store when this.Holds(store.Field) => store.Value,
        IrGlobalAssign assignment when this.Holds(assignment.Global) => assignment.Value,
        IrReturn { Value: { } returned } when returns && this.Returns(function) => returned,
        _ when Written(statement) is ( { } local, { } written) && this.Holds(function, local) => written,
        _ => null
      };
      foreach (var expression in IrTree.Expressions(statement))
        this.Read(function, expression, ReferenceEquals(expression, value) ? 64 : null);
      foreach (var inner in IrTree.Blocks(statement))
        this.Read(function, inner, returns);
    }
  }

  /// <summary>Goes through the reads of an expression, of which <paramref name="needed"/> low bits are needed; <see langword="null"/> for the whole value.</summary>
  private void Read(string function, IrExpr expression, int? needed) {
    if (Read(function, expression) is { } place && !(needed <= (this._apart.TryGetValue(place, out var apart) ? apart.Left : 64)))
      this._low.Remove(place);

    var operands = IrTree.Operands(expression);
    for (var index = 0; index < operands.Count; ++index)
      this.Read(function, operands[index], this.Needed(function, expression, index, needed));
    foreach (var body in Bodies(expression))
      this.Read(function, body, expression is IrBlockValue);
  }

  /// <summary>The low bits of an operand that decide the low bits needed of an expression.</summary>
  private int? Needed(string function, IrExpr expression, int index, int? needed) => expression switch {
    IrConvert { Type: { IsInteger: true, Bits: <= 64 and var bits }, Contract: IrConversion.Wrap, Operand.Type.IsBigInt: true } => Least(needed, bits),
    IrBinary { Op: IrBinaryOp.And, Type.IsBigInt: true } mask => index == 0 ? this.Masks(function, mask, needed).Left : this.Masks(function, mask, needed).Right,
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor, Type.IsBigInt: true } => needed,
    IrBinary { Op: IrBinaryOp.ShiftLeft, Type.IsBigInt: true } shift => index == 0 && (this.Bits(shift.Right) is not null || this.MostOf(shift.Right) is not null) ? needed : null,
    // More than a word is the whole value, so that the sum of several counts stays a small number.
    IrBinary { Op: IrBinaryOp.ShiftRight, Type.IsBigInt: true } shift => index == 0 && needed + this.MostOf(shift.Right) is <= 64 and var reached ? reached : null,
    IrUnary { Type.IsBigInt: true } => needed,
    IrConditional { Type.IsBigInt: true } => index > 0 ? needed : null,
    _ when IsMachine(expression) => this.OfMachine(expression, index, needed),
    IrCall or IrMethodCall => Callee(expression) is { } name && this._internal.TryGetValue(name, out var callee) && this.Holds(name, callee.Parameters[index]) ? 64 : null,
    _ => Stores(expression) is var (array, first) && index >= first && this.HoldsElements(function, array) ? 64 : null
  };

  /// <summary>Whether an expression computes a machine integer of its operands, which <see cref="OfMachine"/> knows about.</summary>
  /// <param name="expression">The expression.</param>
  public static bool IsMachine(IrExpr expression) => expression is { Type: { IsInteger: true, IsEnum: false } } and (IrBinary or IrUnary or IrConvert or IrConditional or IrIntrinsic { Op: IrIntrinsicOp.ZeroExtend or IrIntrinsicOp.SignExtend });

  /// <summary>The low bits of an operand that decide the low bits needed of an expression of a machine integer, as of <c>(std::int64_t)(x &gt;&gt; 56) &amp; 255</c>.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="index">The operand.</param>
  /// <param name="needed">The low bits needed of it; <see langword="null"/> for all.</param>
  public int? OfMachine(IrExpr expression, int index, int? needed) => expression switch {
    // As with the integers of any size, the side that bounds the other one is not cut by it.
    IrBinary { Op: IrBinaryOp.And } mask when this.Bits(mask.Right) is { } bits => index == 0 ? Least(needed, bits) : needed,
    IrBinary { Op: IrBinaryOp.And } mask => index == 1 ? Least(needed, this.Bits(mask.Left)) : needed,
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor } or IrUnary => needed,
    IrConvert { Contract: IrConversion.Wrap, Operand.Type: { IsInteger: true, IsEnum: false } } => Least(needed, expression.Type.Bits),
    IrConditional => index > 0 ? needed : null,
    IrIntrinsic { Arguments: [_, IrConst { Value: > 0 and <= 64 and var width }] } => index == 0 ? Least(needed, (int)width) : null,
    _ => null
  };

  /// <summary>
  /// The low bits of both sides of a mask that decide the low bits needed of it. The side whose bits are known cuts the other
  /// one, and is needed as a whole itself: were both cut, a bit above could come through where both have one.
  /// </summary>
  /// <param name="function">The function the mask stands in.</param>
  /// <param name="mask">The conjunction.</param>
  /// <param name="needed">The low bits needed of it; <see langword="null"/> for all.</param>
  public (int? Left, int? Right) Masks(string function, IrBinary mask, int? needed) {
    var (left, right) = (this.Bits(function, mask.Left), this.Bits(function, mask.Right));
    return right is not null ? (Least(needed, right), Least(needed, right <= 64 ? 64 : null)) : (Least(needed, left <= 64 ? 64 : null), Least(needed, left));
  }

  private static int? Least(int? one, int? other) => one is { } a && other is { } b ? System.Math.Min(a, b) : one ?? other;

}
