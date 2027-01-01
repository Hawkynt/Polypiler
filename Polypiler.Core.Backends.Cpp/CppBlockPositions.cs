using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 for the position of a block (#4864): <c>for (let i = 0; i &lt; data.length; i += size)</c> with slices
/// <c>data.slice(i, i + size)</c>. The step is a variable of 32 bits, so no number bounds what the position gets to where it
/// is below zero: with such a step the loop never ends by its condition. But a comparison and a slice give the same
/// for every number below the least <c>i32</c>, so that an <c>i64</c> does what the <c>f64</c> did, and the slices take it as it is.
/// Such a loop is taken to end, by an exception or a <c>return</c>, before its position is below the least <c>i64</c>: with a step
/// of -2^15 that are the passes <see cref="CppWholeNumbers"/> takes the time for, with one of -2^31 it is 2^32 of them.
/// </summary>
internal sealed class CppBlockPositions : CppMapper {

  private readonly IReadOnlySet<string> _slices;
  private readonly IrLocal? _position;
  private readonly IrLocal? _integer;

  /// <summary>Goes through a function: with the slices alone for the calls, with a position for what reads it as well.</summary>
  private CppBlockPositions(IReadOnlySet<string> slices, IrLocal? position = null, IrLocal? integer = null) => (this._slices, this._position, this._integer) = (slices, position, integer);

  /// <summary>The module with the positions of blocks as integers.</summary>
  /// <param name="module">The module, each of its variables with a name of its own (<see cref="CppScopedVariables"/>).</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var slices = module.Functions.Select(Far).OfType<IrFunction>().ToDictionary(function => function.Name, StringComparer.Ordinal);
    foreach (var name in Named(module))
      slices.Remove(name);
    if (slices.Count == 0)
      return module;

    var names = slices.Keys.ToHashSet(StringComparer.Ordinal);
    var positions = module.Functions.Select(function => (Function: function, Locals: names.Contains(function.Name) ? [] : Positions(function, names))).ToList();
    // A slice no position gets to keeps its bounds: 32 bits are clamped with fewer instructions.
    names = [.. positions.Where(found => found.Locals.Count > 0).SelectMany(found => IrTree.Nodes(found.Function.Body).OfType<IrCall>()
      .Where(call => names.Contains(call.Function) && call.Arguments.Skip(1).Any(argument => Bound(argument) is { } bound && SumOf(bound) is { } position && found.Locals.Contains(position)))).Select(call => call.Function)];
    return names.Count == 0 ? module : module with {
      Functions = [.. positions.Select(found => names.Contains(found.Function.Name) ? slices[found.Function.Name]
        : found.Locals.Aggregate(found.Function, (now, position) => Retyped(now, position, names)) is var function && new CppBlockPositions(names).Block(function.Body) is var body && !body.Equals(function.Body) ? function with { Body = body } : function)]
    };
  }

  /// <summary>Whether a function slices between two positions of 64 bits, as a list or as a view.</summary>
  /// <param name="function">The function.</param>
  public static bool IsFar(IrFunction function) => function is { IsPublic: false, Parameters: [var list, _, ..] } && function.Parameters.Skip(1).All(bound => bound.Type == IrType.I64)
    && (CppListCopies.SliceOf(function) is not null || (list.Type.IsView && function.Body.Statements is [.., IrReturn { Value: IrIntrinsic { Op: IrIntrinsicOp.Slice } }]));

  /// <summary>
  /// The sums with a position in a loop, and the one that steps it, which are below 2^34 as the pass begins with the position below
  /// an integer of 32 bits; the slices that are given it say that it is one.
  /// </summary>
  /// <param name="module">The module as it is written.</param>
  public static IEnumerable<IrExpr> Sums(IrModule module) {
    var slices = module.Functions.Where(IsFar).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    return slices.Count == 0 ? [] : module.Functions.SelectMany(function => slices.Contains(function.Name) ? OfLength(function) : OfPositions(function, slices));
  }

  /// <summary>The sums with the positions of a function. Two of one name are two: each is looked at from its declaration on to the end of that block.</summary>
  private static IEnumerable<IrExpr> OfPositions(IrFunction function, IReadOnlySet<string> slices) {
    foreach (var block in IrBodies.Statements(function.Body).SelectMany(statement => statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).Prepend(function.Body))
      for (var index = 0; index < block.Statements.Count; ++index)
        if (block.Statements[index] is IrDeclare { Local: var local, Initializer: IrConst } && local.Type == IrType.I64 && new IrBlock([.. block.Statements.Skip(index)]) is var scope)
          foreach (var loop in Loops(scope).Where(loop => loop.Counter == local && IsPosition(function, scope, local, loop.Statement, slices)))
            foreach (var sum in IrTree.Nodes(new IrBlock([loop.Statement])).Where(node => node is IrBinary && SumOf(node) == local))
              yield return sum;
  }

  /// <summary>The sum of a length and a bound below zero in a function that slices.</summary>
  private static IEnumerable<IrExpr> OfLength(IrFunction function) => IrTree.Nodes(function.Body).OfType<IrConditional>()
    .Where(choice => choice is { Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var bound }, Right: IrConst { Value: 0 } } } && function.Parameters.Skip(1).Contains(bound))
    .SelectMany(choice => IrTree.Nodes(choice.WhenTrue)).Where(node => node is IrBinary { Op: IrBinaryOp.Add, Left: IrConvert { Operand.Type.Kind: IrTypeKind.I32 }, Right: IrLocalRef });

  // ---- The positions ----------------------------------------------------------------------------

  private static HashSet<IrLocal> Positions(IrFunction function, IReadOnlySet<string> slices) => [.. Loops(function.Body).Where(loop => loop.Counter.Type == IrType.F64 && IsPosition(function, function.Body, loop.Counter, loop.Statement, slices)).Select(loop => loop.Counter)];

  /// <summary>The loops in a block that end a pass with the step of a variable by another number.</summary>
  private static IEnumerable<(IrStmt Statement, IrLocal Counter)> Loops(IrBlock block) => IrBodies.Statements(block)
    .Select(statement => (statement, CppCounters.MovedBy(statement))).Where(loop => loop.Item2 is not null).Select(loop => (loop.statement, loop.Item2!));

  /// <summary>Whether a variable is the position of a loop that only slices and comparisons read.</summary>
  /// <param name="function">The function.</param>
  /// <param name="scope">Where the variable is in scope, its declaration included, or the whole function.</param>
  /// <param name="local">The variable.</param>
  /// <param name="loop">The loop.</param>
  /// <param name="slices">The functions that slice.</param>
  private static bool IsPosition(IrFunction function, IrBlock scope, IrLocal local, IrStmt loop, IReadOnlySet<string> slices) {
    if (local.IsReference || function.Parameters.Contains(local) || CppWordFacts.Hidden(function).Contains(local) || loop is IrFor { PerIteration: var anew } && anew.Contains(local)
      || !IsBelow(loop is IrFor counted ? counted.Condition : ((IrWhile)loop).Condition, local))
      return false;

    var nodes = IrTree.Nodes(scope).ToList();
    var statements = nodes.OfType<IrBlockValue>().Select(value => value.Body).Prepend(scope).SelectMany(IrBodies.Statements);
    var writes = statements.Where(statement => statement switch {
      IrDeclare declaration => declaration.Local == local,
      IrAssign assignment => assignment.Local == local,
      // The element of such a loop may have the name of a variable outside of it.
      IrForEachCollection each => each.Element == local || each.Value == local,
      IrForEachSequence each => each.Element == local,
      _ => false
    }).ToList();
    if (writes is not [IrDeclare { Initializer: IrConst first }, IrAssign { Value: IrBinary { Op: IrBinaryOp.Add } step }] || !IsStart(first) || SumOf(step) != local)
      return false;

    var reads = nodes.SelectMany(node => Reads(node, slices)).Count(read => SumOf(read) == local);
    return nodes.Count(node => node is IrLocalRef { Local: var read } && read == local) == reads + 1;
  }

  /// <summary>Whether a whole number of at most 32 bits with a sign is what a position starts with.</summary>
  private static bool IsStart(IrConst first) => first.Type.Kind == IrTypeKind.F64 ? WholeOf(first) is not null : first.Value is >= int.MinValue and <= int.MaxValue;

  /// <summary>Whether a condition holds only while a variable is less than, or at most, an integer of at most 32 bits.</summary>
  private static bool IsBelow(IrExpr condition, IrLocal local) => condition is IrBinary binary && (binary.Op switch {
    IrBinaryOp.LogicalAnd => IsBelow(binary.Left, local) || IsBelow(binary.Right, local),
    IrBinaryOp.Less or IrBinaryOp.LessOrEqual => binary.Left is IrLocalRef { Local: var below } && below == local && IsNumber(binary.Right),
    IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual => binary.Right is IrLocalRef { Local: var below } && below == local && IsNumber(binary.Left),
    _ => false
  });

  /// <summary>What a node reads in a way that does not tell the numbers below the least <c>i32</c> apart.</summary>
  private static IEnumerable<IrExpr> Reads(IrExpr node, IReadOnlySet<string> slices) => node switch {
    IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison => IsNumber(comparison.Right) ? [comparison.Left] : IsNumber(comparison.Left) ? [comparison.Right] : [],
    IrCall call when slices.Contains(call.Function) => call.Arguments.Skip(1).Select(Bound).OfType<IrExpr>(),
    _ => []
  };

  /// <summary>What a bound of a slice is before it is saturated; <see langword="null"/> where it is no such number.</summary>
  private static IrExpr? Bound(IrExpr argument) => argument switch {
    IrConvert { Contract: IrConversion.Saturate, Operand: { Type.Kind: IrTypeKind.F64 } sum } when argument.Type == IrType.I32 => sum,
    { Type.Kind: IrTypeKind.I64 } => argument,
    _ => null
  };

  /// <summary>The variable a sum of it and integers of at most 32 bits is made of; <see langword="null"/> for any other expression.</summary>
  private static IrLocal? SumOf(IrExpr value) => value switch {
    IrLocalRef { Local: var local } when local.Type == IrType.F64 || local.Type == IrType.I64 => local,
    IrBinary { Op: IrBinaryOp.Add } sum => IsNumber(sum.Right) ? SumOf(sum.Left) : IsNumber(sum.Left) ? SumOf(sum.Right) : null,
    _ => null
  };

  /// <summary>Whether a number is an integer of at most 32 bits, as an <c>f64</c> or an <c>i64</c>.</summary>
  private static bool IsNumber(IrExpr value) => value switch {
    IrConvert { Operand.Type: { IsInteger: true, IsEnum: false, Bits: <= 32 } } => value.Type == IrType.F64 || value.Type == IrType.I64,
    IrConst { Type.Kind: IrTypeKind.F64 } constant => WholeOf(constant) is not null,
    IrConst { Type.Kind: IrTypeKind.I64, Value: >= int.MinValue and <= int.MaxValue } => true,
    _ => false
  };

  private static long? WholeOf(IrConst constant) => BitConverter.Int64BitsToDouble(constant.Value) is var number && number == Math.Truncate(number) && number is >= int.MinValue and <= int.MaxValue ? (long)number : null;

  // ---- What they become -------------------------------------------------------------------------

  private static IrFunction Retyped(IrFunction function, IrLocal position, IReadOnlySet<string> slices) {
    var taken = function.Parameters.Concat(function.Locals).ToHashSet();
    var integer = position with { Type = IrType.I64 };
    for (var number = 2; taken.Contains(integer); ++number)
      integer = integer with { Name = $"{position.Name}${number}" };
    return function with { Locals = [.. function.Locals.Select(local => local == position ? integer : local)], Body = new CppBlockPositions(slices, position, integer).Block(function.Body) };
  }

  protected override IrStmt Statement(IrStmt statement) => statement switch {
    IrDeclare { Local: var local, Initializer: IrConst first } declaration when local == this._position => declaration with { Local = this._integer!, Initializer = this.Whole(first) },
    IrAssign { Local: var local, Value: var step } assignment when local == this._position => assignment with { Local = this._integer!, Value = this.Whole(step) },
    _ => base.Statement(statement)
  };

  protected override IrExpr Value(IrExpr expression) => expression switch {
    IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when this.IsOfPosition(comparison.Left) || this.IsOfPosition(comparison.Right) => comparison with { Left = this.Whole(comparison.Left), Right = this.Whole(comparison.Right) },
    IrConvert conversion when Bound(conversion) is { } sum && this.IsOfPosition(sum) => this.Whole(sum),
    // The calls come last, when every position is known.
    IrCall call when this._position is null && this._slices.Contains(call.Function) => call with { Arguments = [this.Value(call.Arguments[0]), .. call.Arguments.Skip(1).Select(this.Value).Select(Widened)] },
    _ => this.Inside(expression)
  };

  private bool IsOfPosition(IrExpr value) => this._position is not null && SumOf(value) == this._position;

  /// <summary>A sum of a position, or a number beside one, as an <c>i64</c>.</summary>
  private IrExpr Whole(IrExpr value) => value switch {
    IrLocalRef => new IrLocalRef(this._integer!) { Origins = value.Origins },
    IrConst constant => new IrConst(IrType.I64, WholeOf(constant)!.Value) { Origins = value.Origins },
    IrBinary sum => sum with { Left = this.Whole(sum.Left), Right = this.Whole(sum.Right) },
    _ => new IrConvert(IrType.I64, this.Value(((IrConvert)value).Operand)) { Origins = value.Origins }
  };

  private static IrExpr Widened(IrExpr bound) => bound switch {
    { Type.Kind: IrTypeKind.I64 } => bound,
    IrConst constant => constant with { Type = IrType.I64 },
    _ => new IrConvert(IrType.I64, bound)
  };

  // ---- The slices -------------------------------------------------------------------------------

  /// <summary>The functions something else than a call names, whose parameters have to stay.</summary>
  private static IEnumerable<string> Named(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).SelectMany(node => node is IrCall call ? new IrExpr[] { new IrFunctionRef(node.Type, call.Function), node } : [node]))
    .OfType<IrFunctionRef>().Select(reference => reference.Function);

  /// <summary>The function that slices between positions of 64 bits; <see langword="null"/> for one that is none or reads a bound in another way.</summary>
  private static IrFunction? Far(IrFunction function) {
    if (CppListCopies.SliceOf(function) is null || function.Parameters.Count < 2 || function.Parameters.Skip(1).Any(bound => bound.Type != IrType.I32))
      return null;

    var bounds = function.Parameters.Skip(1).ToDictionary(bound => bound, bound => bound with { Type = IrType.I64 });
    var body = new Bounds(bounds).In(function.Body);
    return IrTree.Nodes(body).Any(node => node is IrLocalRef { Local: var read } && bounds.ContainsKey(read)) ? null : function with { Parameters = [function.Parameters[0], .. bounds.Values], Body = body };
  }

  /// <summary>Clamps positions of 64 bits where a function clamps those of 32.</summary>
  private sealed class Bounds(Dictionary<IrLocal, IrLocal> far) : CppMapper {

    public IrBlock In(IrBlock body) => this.Block(body);

    protected override IrExpr Value(IrExpr expression) {
      // s < 0 ? i32(max(i64(n) + i64(s), 0)) : min(s, n)
      if (expression is not IrConditional {
            Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var tested }, Right: IrConst { Value: 0 } } below,
            WhenTrue: IrConvert { Operand: IrIntrinsic { Op: IrIntrinsicOp.Max, Type.Kind: IrTypeKind.I64, Arguments: [IrBinary { Op: IrBinaryOp.Add, Left: var length, Right: IrConvert { Operand: IrLocalRef { Local: var added } } } sum, var zero] } most } cut,
            WhenFalse: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [IrLocalRef { Local: var clamped }, var end] } least
          } choice || tested != added || tested != clamped || !far.TryGetValue(tested, out var bound))
        return this.Inside(expression);

      var read = new IrLocalRef(bound);
      return choice with {
        Condition = below with { Left = read, Right = new IrConst(IrType.I64, 0) },
        WhenTrue = cut with { Operand = most with { Arguments = [sum with { Left = length, Right = read }, zero] } },
        WhenFalse = cut with { Operand = least with { Type = IrType.I64, Arguments = [read, new IrConvert(IrType.I64, end)] } }
      };
    }

  }

}
