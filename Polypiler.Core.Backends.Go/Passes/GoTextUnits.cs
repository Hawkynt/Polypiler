using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0012 the Go backend runs for the code units of a string (#4245): a loop up to the length of a string
/// that reads its units reads them from <c>units := utf16.Encode([]rune(s))</c>, taken once in front of it. Go's
/// strings are UTF-8, so a unit is found by walking the string from its start, and the loop took the square of its
/// length. Taking the units has no effect, and only those of <c>null</c> trap: a string that is never <c>null</c> may be
/// taken early.
/// </summary>
/// <remarks>
/// The loop walks the whole string by its condition, so taking all units costs no more than it does. One whose condition
/// reads a unit may stop at the first, and stays.
/// </remarks>
public sealed class GoTextUnits {

  private readonly HashSet<string> _taken;

  private readonly Func<IrLocal, bool> _mayBeNull;

  /// <summary>The variables something but an assignment of the function may write, or that a closure has a namesake of.</summary>
  private readonly HashSet<IrLocal> _shared;

  /// <summary>The variables declared with the length of a string, by that string.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _lengths = [];

  /// <summary>Those of them that keep it.</summary>
  private readonly HashSet<IrLocal> _held;

  /// <summary>The strings whose units are bytes already.</summary>
  private readonly HashSet<IrLocal> _ascii;

  private readonly List<IrLocal> _units = [];

  private GoTextUnits(IrFunction function, IReadOnlyList<IrExpr> nodes, Lazy<GoNullness> nulls) {
    this._mayBeNull = local => nulls.Value.MayBeNull(function.Name, local);
    var closed = nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals)).ToList();
    this._taken = function.Parameters.Concat(function.Locals).Concat(closed).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    this._shared = [.. closed, .. IrReferences.Bound(function)];
    foreach (var declaration in Statements(function.Body).OfType<IrDeclare>())
      if (declaration.Initializer is { } value && Measured(value) is { } text)
        this._lengths[declaration.Local] = text;

    var written = TreeDataflow<ValueRange>.Assigned(function.Body).Concat(function.Parameters).CountBy(local => local).ToDictionary();
    this._held = [.. this._lengths.Keys.Where(length => written[length] == 1 && !this._shared.Contains(length))];
    var known = GoAsciiTexts.Of(function);
    this._ascii = [.. nodes.Where(known.Knows).Select(Read).OfType<IrLocal>()];
  }

  /// <summary>The module with the units of such strings taken in front of their loops.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var nulls = new Lazy<GoNullness>(() => GoNullness.Of(module));
    var functions = module.Functions.Select(function => Function(function, nulls)).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  private static IrFunction Function(IrFunction function, Lazy<GoNullness> nulls) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    // The statements of a block value are not among those a walk over the statements of the function sees.
    if (!nodes.Any(node => Read(node) is not null) || nodes.Any(node => node is IrBlockValue) || !Statements(function.Body).Any(IsLoop))
      return function;

    var plain = Named(function, nodes);
    var units = new GoTextUnits(plain, ReferenceEquals(plain, function) ? nodes : [.. IrTree.Nodes(plain.Body)], nulls);
    var body = units.Block(plain.Body);
    return units._units.Count == 0 ? function : plain with { Body = body, Locals = [.. plain.Locals, .. units._units] };
  }

  /// <summary>A function without the variables that only name another string for a while, as the frontend makes one for <c>s.charAt(i++)</c>.</summary>
  private static IrFunction Named(IrFunction function, IReadOnlyList<IrExpr> nodes) {
    var closed = nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals)).Concat(IrReferences.Bound(function)).ToHashSet();
    var written = TreeDataflow<ValueRange>.Assigned(function.Body).Concat(function.Parameters).CountBy(local => local).ToDictionary();
    var gone = new HashSet<IrLocal>();
    var body = Block(function.Body);
    return gone.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals.Where(local => !gone.Contains(local))] };

    IrBlock Block(IrBlock block) {
      var output = new List<IrStmt>(block.Statements);
      for (var at = 0; at < output.Count; ++at)
        if (output[at] is IrDeclare { Local: { Type: var type } copy, Initializer: IrLocalRef { Local: var text } } && type == IrType.String && text.Type == type && written[copy] == 1 && !closed.Contains(copy) && !closed.Contains(text)
          && !output.Skip(at + 1).Any(later => TreeDataflow<ValueRange>.Assigned(later).Contains(text))) {
          gone.Add(copy);
          output.RemoveAt(at);
          for (var later = at--; later < output.Count; ++later)
            output[later] = Replaced(output[later], expression => expression is IrLocalRef { Local: var read } && read == copy ? new IrLocalRef(text) : expression);
        }

      return new([.. output.Select(statement => statement is IrBlock inner ? Block(inner) : IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Block)]) : statement)]);
    }
  }

  private static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => (statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Statements).Prepend(statement));

  private IrBlock Block(IrBlock block) {
    var output = block.Statements.ToList();
    for (var at = 0; at < output.Count; ++at) {
      while (IsLoop(output[at]) && this.Walked(output[at]) is { } text)
        at = this.Taken(output, at, text);

      output[at] = output[at] is IrBlock inner ? this.Block(inner)
        : IrTree.Blocks(output[at]) is { Count: > 0 } blocks ? IrTree.With(output[at], IrTree.Expressions(output[at]), [.. blocks.Select(this.Block)]) : output[at];
    }

    return new(output);
  }

  /// <summary>Whether a statement is a loop, or the block around one and the counters it starts with.</summary>
  private static bool IsLoop(IrStmt statement) => statement is IrFor or IrWhile || (statement is IrBlock { Statements: [.., IrFor or IrWhile] and var scope } && scope.SkipLast(1).All(counter => counter is IrDeclare));

  /// <summary>A string a loop walks, or one of the loops in it, that keeps its value there; <see langword="null"/> where it has none.</summary>
  private IrLocal? Walked(IrStmt loop) {
    var written = TreeDataflow<ValueRange>.Assigned(loop);
    return Statements(new([loop])).SelectMany(this.WalkedBy).FirstOrDefault(text => text.Type == IrType.String && !written.Contains(text) && !this._shared.Contains(text) && !this._ascii.Contains(text) && !this._mayBeNull(text));
  }

  /// <summary>The strings the condition of a loop compares with the length of, without reading them, and whose units its passes read.</summary>
  private IEnumerable<IrLocal> WalkedBy(IrStmt loop) {
    if (loop is not (IrFor or IrWhile))
      return [];

    var condition = IrTree.Expressions(loop).SelectMany(IrTree.Nodes).ToList();
    var bounds = condition.OfType<IrBinary>().Where(comparison => comparison.Op is >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual).SelectMany(IrTree.Nodes)
      .Select(node => Measured(node) ?? (node is IrLocalRef { Local: var length } ? this._lengths.GetValueOrDefault(length) : null)).OfType<IrLocal>();
    var read = IrTree.Blocks(loop).SelectMany(IrTree.Nodes).Select(Read).OfType<IrLocal>().ToHashSet();
    return bounds.Except(condition.Select(Read).OfType<IrLocal>()).Where(read.Contains);
  }

  /// <summary>Takes the units of a string for a loop and what stands around it.</summary>
  /// <param name="output">The statements of the block, rebuilt here.</param>
  /// <param name="at">Where the loop stands.</param>
  /// <param name="text">The string.</param>
  /// <returns>Where the loop stands now.</returns>
  private int Taken(List<IrStmt> output, int at, IrLocal text) {
    bool IsWritten(IrStmt statement) => TreeDataflow<ValueRange>.Assigned(statement).Contains(text);
    // Where the length was asked for, which the units have as well.
    var first = at;
    for (var before = at - 1; before >= 0 && !IsWritten(output[before]); --before)
      if (output[before] is IrDeclare { Initializer: { } value } && Measured(value) == text)
        first = before;

    // The declaration of the counter stays beside its loop, which the writer makes one clause of.
    if (first == at && at > 0 && output[at - 1] is IrDeclare && !IsWritten(output[at - 1]))
      --first;

    var end = output.FindIndex(at, IsWritten);
    // C# reads a char where JavaScript reads a number of 16 bits.
    var type = IrTree.Nodes(new IrBlock([output[at]])).First(node => Read(node) == text).Type;
    var units = this.Named(IrType.Array(type));
    for (var index = first; index < (end < 0 ? output.Count : end); ++index)
      output[index] = Replaced(output[index], expression => Measured(expression) == text ? new IrArrayLength(new IrLocalRef(units))
        : Read(expression) == text ? Typed(new IrArrayLoad(new IrLocalRef(units), ((IrIntrinsic)expression).Arguments[1]), expression.Type) : expression);

    // A variable of the length says nothing the units do not.
    for (var index = (end < 0 ? output.Count : end) - 1; index >= first; --index)
      if (output[index] is IrDeclare { Initializer: IrArrayLength { Array: IrLocalRef { Local: var measured } }, Local: var length } && measured == units && this._held.Contains(length)
        && (end < 0 || !output.Skip(end).SelectMany(later => IrTree.Nodes(new IrBlock([later]))).Any(node => node is IrLocalRef { Local: var read } && read == length))) {
        output.RemoveAt(index);
        if (index < at)
          --at;
        --end;
        for (var later = index; later < output.Count; ++later)
          output[later] = Replaced(output[later], expression => expression is IrLocalRef { Local: var read } && read == length ? new IrArrayLength(new IrLocalRef(units)) : expression);
      }

    output.Insert(first, new IrDeclare(units, new IrIntrinsic(IrIntrinsicOp.StrToCodeUnits, units.Type, [new IrLocalRef(text)])));
    return at + 1;
  }

  /// <summary>The variable an expression is the length of; <see langword="null"/> where it is something else.</summary>
  private static IrLocal? Measured(IrExpr expression) => expression is IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrLocalRef text] } ? text.Local : null;

  /// <summary>The variable an expression is a code unit of; <see langword="null"/> where it is something else.</summary>
  private static IrLocal? Read(IrExpr expression) => expression is IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt, Arguments: [IrLocalRef text, _] } ? text.Local : null;

  /// <summary>A statement with other expressions, each asked for behind its operands. A closure sees none of the variables: it would have captured them.</summary>
  private static IrStmt Replaced(IrStmt statement, Func<IrExpr, IrExpr> replacement) {
    return Statement(statement);

    IrStmt Statement(IrStmt current)
      => current is IrBlock block ? Inner(block) : IrTree.With(current, [.. IrTree.Expressions(current).Select(Expression)], [.. IrTree.Blocks(current).Select(Inner)]);

    IrBlock Inner(IrBlock block) => new([.. block.Statements.Select(Statement)]);

    IrExpr Expression(IrExpr expression) => replacement(IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(Expression)]) : expression);
  }

  private static IrExpr Typed(IrExpr unit, IrType type) => unit.Type == type ? unit : new IrConvert(type, unit);

  private IrLocal Named(IrType type) {
    var name = "units";
    for (var number = 2; !this._taken.Add(name); ++number)
      name = $"units${number}";

    var local = new IrLocal(name, type);
    this._units.Add(local);
    return local;
  }

}
