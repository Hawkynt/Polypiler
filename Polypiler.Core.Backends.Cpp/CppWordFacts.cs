using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Which variables, parameters, results and elements of arrays of <c>bigint</c> a <c>std::uint64_t</c> holds
/// (<see cref="CppWords"/>). Two kinds do:
/// <list type="bullet">
/// <item>One whose every value is in <c>[0, 2^64)</c>, by the masks, the types and the counted loops that make it.</item>
/// <item>One of which every read needs the low 64 bits alone: they depend on the low 64 bits of the operands of
/// <c>+ - *</c>, <c>&amp; | ^</c>, <c>-</c>, <c>~</c> and a shift to the left (the lemma of demanded bits, O0062).</item>
/// </list>
/// Both are the largest set that agrees with itself: all of them at first, less every one a write or a read refutes.
/// </summary>
internal sealed class CppWordFacts {

  /// <summary>A variable of a function, or its result where <paramref name="Local"/> is <see langword="null"/>; one of an array stands for its elements.</summary>
  private readonly record struct Place(string Function, IrLocal? Local);

  private readonly Dictionary<string, IrFunction> _internal;

  /// <summary>The values each place is given, with the function they stand in; <see langword="null"/> for one a counted loop shows to be a word.</summary>
  private readonly Dictionary<Place, List<(string Function, IrExpr? Value)>> _writes = [];

  private readonly HashSet<Place> _exact = [];

  private readonly HashSet<Place> _low = [];

  /// <summary>Finds the places of a module.</summary>
  /// <param name="module">The module.</param>
  public CppWordFacts(IrModule module) {
    this._internal = Internal(module);
    foreach (var function in module.Functions) {
      foreach (var local in Candidates(function, this._internal.ContainsKey(function.Name)))
        this._writes[new(function.Name, local)] = [];
      if (function.ReturnType.IsBigInt && this._internal.ContainsKey(function.Name))
        this._writes[new(function.Name, null)] = [];
    }

    foreach (var function in module.Functions)
      this.Collect(function.Name, function.Body, true);

    this._exact.UnionWith(this._writes.Keys);
    while (this._exact.RemoveWhere(place => this._writes[place].Any(write => write.Value is { } value && !this.IsWord(write.Function, value))) > 0) { }

    this._low.UnionWith(this._writes.Keys.Where(place => !this._exact.Contains(place)));
    for (var before = -1; before != this._low.Count;) {
      before = this._low.Count;
      foreach (var function in module.Functions)
        this.Read(function.Name, function.Body, true);
    }
  }

  /// <summary>Whether a variable, or the elements of one that is an array, is held in a <c>u64</c>.</summary>
  /// <param name="function">The function the variable is of.</param>
  /// <param name="local">The variable.</param>
  public bool Holds(string function, IrLocal local) => this.Holds(new Place(function, local));

  /// <summary>Whether the result of a function is returned in a <c>u64</c>.</summary>
  /// <param name="function">The function.</param>
  public bool Returns(string function) => this.Holds(new Place(function, null));

  /// <summary>Whether every value of an expression is in <c>[0, 2^64)</c>.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="value">The expression, of type <c>bigint</c>.</param>
  public bool IsWord(string function, IrExpr value) => this.Bits(function, value) <= 64;

  private bool Holds(Place place) => this._exact.Contains(place) || this._low.Contains(place);

  /// <summary>
  /// The functions only calls of the module reach, whose parameters and result may change their types: none that is
  /// public, a method, a constructor, used as a value, called by the first value of a global, or of a library.
  /// </summary>
  private static Dictionary<string, IrFunction> Internal(IrModule module) {
    var others = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function)))
      .Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(reference => reference.Function))
      .Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).OfType<IrCall>().Select(call => call.Function))
      .Concat(module.Implementations.Select(pair => pair.Function))
      .ToHashSet();
    return module.Functions.Where(function => !function.IsPublic && function.Defaults.Count == 0 && !others.Contains(function.Name)).ToDictionary(function => function.Name);
  }

  /// <summary>The variables of a function whose every read and write the pass sees.</summary>
  private static IEnumerable<IrLocal> Candidates(IrFunction function, bool isInternal) {
    var hidden = IrReferences.Bound(function);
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

  private void Collect(string function, IrBlock block, bool returns, Dictionary<IrLocal, BigInteger> known) {
    foreach (var statement in block.Statements) {
      foreach (var expression in IrTree.Expressions(statement))
        this.Collect(function, expression);

      if (statement is IrBlock inner) {
        this.Collect(function, inner, returns, known);
        continue;
      }

      switch (statement) {
        case IrStore { Array: IrLocalRef { Local: var array } } store:
          this.Written(function, new(function, array), store.Value);
          break;
        case IrReturn { Value: { } value } when returns:
          this.Written(function, new(function, null), value);
          break;
      }

      if (Written(statement) is ( { } local, var written)) {
        if (written is not null)
          foreach (var value in local.Type.IsArray ? written is IrIntrinsic literal ? literal.Arguments : [] : [written])
            this.Written(function, new(function, local), value);

        if ((written is null ? BigInteger.Zero : Constant(written)) is { } constant)
          known[local] = constant;
        else
          known.Remove(local);
        continue;
      }

      var blocks = IrTree.Blocks(statement);
      if (blocks.Count == 0)
        continue;

      if (CppCounters.CounterOf(statement) is { } counter && CppCounters.LoopOf(statement, counter) is { } loop && this.Gathers(function, loop, counter, known) is { } gathered) {
        this.Written(function, new(function, gathered), null);
        known.Remove(gathered);
        foreach (var part in loop.Body.Statements)
          if (Written(part) is ( { } joined, { } value) && joined == gathered)
            this.Collect(function, value);
          else
            this.Collect(function, new IrBlock([part]), returns, []);
        this.Collect(function, loop.Step, returns, []);
      } else
        foreach (var nested in blocks)
          this.Collect(function, nested, returns, []);

      foreach (var changed in IrBodies.Writes(new IrBlock([statement])).Keys)
        known.Remove(changed);
    }
  }

  private void Collect(string function, IrExpr expression) {
    if (expression is IrCall call && this._internal.TryGetValue(call.Function, out var callee))
      foreach (var (parameter, argument) in callee.Parameters.Zip(call.Arguments))
        this.Written(function, new(callee.Name, parameter), argument);

    foreach (var operand in IrTree.Operands(expression))
      this.Collect(function, operand);
    foreach (var body in Bodies(expression))
      this.Collect(function, body, expression is IrBlockValue);
  }

  /// <summary>
  /// The variable a counted loop gathers a word in: eight times <c>value = value &lt;&lt; 8 | next</c>, where the
  /// variable holds nothing in front of the loop and every pass moves as many bits as <c>next</c> has.
  /// </summary>
  private IrLocal? Gathers(string function, IrFor loop, IrLocal counter, Dictionary<IrLocal, BigInteger> known) {
    if (loop.Condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var tested }, Right: IrConst { Type.IsInteger: true, Value: var end } } || tested != counter
      || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsByOne: true, IsUp: true }
      || !known.TryGetValue(counter, out var start) || IrBodies.Writes(loop.Body).ContainsKey(counter))
      return null;

    var passes = (BigInteger)end - start;
    foreach (var statement in loop.Body.Statements)
      if (statement is IrAssign { Local: var local, Value: IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Add } joined }
        && known.TryGetValue(local, out var first) && first.IsZero && IrBodies.Writes(loop.Body)[local] == 1
        && (Moved(joined.Left, local) ?? Moved(joined.Right, local)) is { } count
        && this.Unread(function, Moved(joined.Left, local) is null ? joined.Left : joined.Right) is { } bits && bits <= count && passes * count <= 64)
        return local;

    return null;
  }

  /// <summary>The bits a value has by its types and masks alone, while the places are still being collected.</summary>
  private int? Unread(string function, IrExpr value) => IrTree.Nodes(value).Any(node => node is IrLocalRef { Type.IsBigInt: true } or IrArrayLoad { Type.IsBigInt: true } or IrCall { Type.IsBigInt: true }) ? null : this.Bits(function, value);

  private static long? Moved(IrExpr value, IrLocal local)
    => value is IrBinary { Op: IrBinaryOp.ShiftLeft, Left: IrLocalRef { Local: var moved }, Right: IrConst { Value: > 0 and <= 64 and var count } } && moved == local ? count : null;

  private static BigInteger? Constant(IrExpr value) => value switch {
    IrBigConst constant => constant.Value,
    IrConst { Type: { IsInteger: true, IsEnum: false } type } constant => IrBigInts.Of(type, constant.Value),
    IrConvert { Type: { IsBigInt: true }, Operand: { } operand } => Constant(operand),
    _ => null
  };

  // ---- values ----

  /// <summary>The number of bits that hold every value of an expression, which is then not negative; <see langword="null"/> where none is known.</summary>
  private int? Bits(string function, IrExpr value) {
    switch (value) {
      case IrBigConst { Value.Sign: >= 0 } constant:
        return (int)constant.Value.GetBitLength();
      case IrLocalRef { Type.IsBigInt: true } read:
        return this.Word(new(function, read.Local));
      case IrArrayLoad { Type.IsBigInt: true, Array: IrLocalRef { Local: var array } }:
        return this.Word(new(function, array));
      case IrCall { Type.IsBigInt: true } call:
        return this.Word(new(call.Function, null));
      case IrConvert { Type.IsBigInt: true } conversion:
        return Bits(conversion.Operand);
      case IrConditional choice:
        return Max(this.Bits(function, choice.WhenTrue), this.Bits(function, choice.WhenFalse));
      case IrBinary { Type.IsBigInt: true } binary:
        break;
      default:
        return null;
    }

    var operation = (IrBinary)value;
    var left = this.Bits(function, operation.Left);
    if (operation is { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight, Right: var count })
      return (operation.Op, count) switch {
        (_, _) when left is null => null,
        (IrBinaryOp.ShiftLeft, IrConst { Value: >= 0 and <= 64 and var by }) => left + (int)by,
        (IrBinaryOp.ShiftRight, IrConst { Value: >= 0 and var by }) => (int)System.Math.Max(0, left.Value - by),
        (IrBinaryOp.ShiftRight, _) when Count(count) => left,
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

  private int? Word(Place place) => this._exact.Contains(place) ? 64 : null;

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
  public static bool Count(IrExpr count) => Bits(count) <= 6;

  // ---- reads ----

  private void Read(string function, IrBlock block, bool returns) {
    foreach (var statement in block.Statements) {
      var value = statement switch {
        IrStore { Array: IrLocalRef { Local: var array } } store when this.Holds(new Place(function, array)) => store.Value,
        IrReturn { Value: { } returned } when returns && this.Holds(new Place(function, null)) => returned,
        _ when Written(statement) is ( { } local, { } written) && this.Holds(new Place(function, local)) => written,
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
    if (!low)
      switch (expression) {
        case IrLocalRef { Type.IsBigInt: true } read:
          this._low.Remove(new(function, read.Local));
          break;
        case IrArrayLoad { Type.IsBigInt: true, Array: IrLocalRef { Local: var array } }:
          this._low.Remove(new(function, array));
          break;
        case IrCall { Type.IsBigInt: true } call:
          this._low.Remove(new(call.Function, null));
          break;
      }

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
    IrBinary { Op: IrBinaryOp.ShiftLeft, Type.IsBigInt: true } shift => low && index == 0 && Bits(shift.Right) is not null,
    IrUnary { Type.IsBigInt: true } => low,
    IrConditional { Type.IsBigInt: true } => low && index > 0,
    IrCall call => this._internal.TryGetValue(call.Function, out var callee) && this.Holds(new Place(callee.Name, callee.Parameters[index])),
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } => low,
    _ => false
  };

}
