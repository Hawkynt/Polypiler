using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The new lists a loop fills by its counter (#4666): <c>const r = []; for (let i = 0; i &lt; n; i++) r[i] = x</c>. A write of
/// JavaScript appends at the length, so it comes as a test of the index with an append on one side. Here the index is the length
/// in every pass: both are 0 in front of the first one, and a pass that comes to its end adds one to each. The write is the append.
/// </summary>
internal sealed class CppIndexFills : CppMapper {

  /// <summary>The variables a closure captures or a reference is bound to, which something else than the statements may write.</summary>
  private readonly HashSet<IrLocal> _shared;

  /// <summary>How often the function reads each variable.</summary>
  private readonly Dictionary<IrLocal, int> _reads;

  /// <summary>The temporaries that are written in their places.</summary>
  private readonly HashSet<IrLocal> _folded = [];

  /// <summary>The statements in front of the block that is rebuilt, where it stands in another block by itself.</summary>
  private IReadOnlyList<IrStmt> _around = [];

  private bool _isChanged;

  private CppIndexFills(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    this._shared = [.. nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures), .. IrReferences.Bound(function)];
    this._reads = Reads(nodes);
  }

  /// <summary>The module with the writes that always append as appends.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var isChanged = false;
    var functions = module.Functions.Select(function => {
      if (!IrTree.Nodes(function.Body).Any(node => node is IrCollection { Op: IrCollectionOp.ListSet }))
        return function;

      var fills = new CppIndexFills(function);
      var body = fills.Block(function.Body);
      if (!fills._isChanged)
        return function;

      isChanged = true;
      return function with { Locals = [.. function.Locals.Where(local => !fills._folded.Contains(local))], Body = body };
    }).ToList();
    return isChanged ? module with { Functions = functions } : module;
  }

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression);

  protected override IrBlock Block(IrBlock block) {
    var around = this._around;
    this._around = [];
    var statements = new List<IrStmt>();
    foreach (var statement in block.Statements) {
      // A loop with its counter is a block of its own.
      this._around = statement is IrBlock ? [.. around, .. statements] : [];
      var inside = this.Statement(statement);
      this._around = [];
      statements.Add(this.Filled(inside, [.. around, .. statements]) ?? inside);
    }

    return new(statements) { Origins = block.Origins };
  }

  private static Dictionary<IrLocal, int> Reads(IEnumerable<IrExpr> nodes) => nodes.OfType<IrLocalRef>().CountBy(read => read.Local).ToDictionary();

  /// <summary>The append of a write that is one where the index is the length, with the list, the index and the value.</summary>
  private static (IrLocal List, IrExpr Index, IrCollection Append)? AppendOf(IrStmt statement) => statement is IrIf {
    Condition: IrBinary { Op: IrBinaryOp.Equal, Left: var index, Right: IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef { Local: var list }] } },
    Then.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef { Local: var appended }, _] } append }]
  } && appended == list ? (list, index, append) : null;

  /// <summary>A loop that fills a new list by its counter, with the append in place of the write; <see langword="null"/> for any other statement.</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="before">The statements in front of it.</param>
  private IrStmt? Filled(IrStmt statement, IReadOnlyList<IrStmt> before) {
    if (CppCounters.CounterOf(statement) is not { } counter || CppCounters.LoopOf(statement, counter) is not { } loop || this._shared.Contains(counter) || !IsCount(counter.Type)
      || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsByOne: true, IsUp: true } || NumberOf(counter, before) is not IrConst { Value: 0 }
      || Written(loop).Contains(counter))
      return null;

    var pass = loop.Body.Statements.ToList();
    var isFilled = false;
    for (var index = 0; index < pass.Count; ++index)
      if (CppCounters.Continues(pass[index]))
        break;
      else if (AppendOf(pass[index]) is var (list, at, append) && this.IsLength(at, counter, pass, index) && this.IsNew(list, before) && IsFilledOnce(list, at, append, loop, pass, index)) {
        index = this.Append(list, at, append, pass, index);
        isFilled = true;
      }

    if (!isFilled)
      return null;

    this._isChanged = true;
    var body = new IrBlock(pass) { Origins = loop.Body.Origins };
    return statement is IrWhile tested ? tested with { Body = body with { Statements = [.. pass, tested.Body.Statements[^1]] } } : loop with { Body = body };
  }

  /// <summary>What the last statement that writes a number, itself and not in what it runs, gives it; <see langword="null"/> where that is not known.</summary>
  private static IrExpr? NumberOf(IrLocal local, IEnumerable<IrStmt> before) => GivenBy(before.LastOrDefault(statement => CppWholeNumbers.WrittenOrDeclared([statement]).Contains(local)), local);

  private static IrExpr? GivenBy(IrStmt? statement, IrLocal local) => statement switch {
    IrDeclare declaration when declaration.Local == local => declaration.Initializer,
    IrAssign assignment when assignment.Local == local => assignment.Value,
    _ => null
  };

  private static HashSet<IrLocal> Written(IrFor loop) => [.. CppWholeNumbers.WrittenOrDeclared([new IrExprStmt(loop.Condition), .. loop.Body.Statements])];

  /// <summary>Whether a variable holds a new list no statement has named since.</summary>
  private bool IsNew(IrLocal list, IReadOnlyList<IrStmt> before)
    => !this._shared.Contains(list) && GivenBy(before.LastOrDefault(statement => IrClosures.Named(statement).Contains(list)), list) is IrCollection { Op: IrCollectionOp.ListNew };

  /// <summary>Whether an index is the counter, itself or by a temporary of the pass; no list has an element behind the last <c>i32</c>.</summary>
  private bool IsLength(IrExpr index, IrLocal counter, List<IrStmt> pass, int end) => Whole(index) switch {
    IrLocalRef { Local: var local } when local == counter => true,
    IrLocalRef { Local: var made } => !this._shared.Contains(made) && Whole(NumberOf(made, pass[..end]) ?? index) is IrLocalRef { Local: var origin } && origin == counter,
    _ => false
  };

  /// <summary>A number without the conversions that keep every length as it is.</summary>
  private static IrExpr Whole(IrExpr value)
    => value is IrConvert { Operand: var operand } && IsCount(value.Type) ? Whole(operand) : value;

  /// <summary>Whether a type has every length of a list; a counter of a smaller one starts again before the list is full.</summary>
  private static bool IsCount(IrType type) => type == IrType.F64 || type is { IsInteger: true, IsEnum: false, Bits: >= 32 };

  /// <summary>Whether nothing in a loop but the write at an index gives the list an element, takes one, or lets anything else have the list.</summary>
  private static bool IsFilledOnce(IrLocal list, IrExpr at, IrCollection append, IrFor loop, List<IrStmt> pass, int index) {
    if (Written(loop).Contains(list))
      return false;

    var others = pass.Where((statement, place) => place != index && !(place < index && IsFiller(statement, list, at))).Concat([new IrExprStmt(loop.Condition), new IrExprStmt(append.Arguments[1])]).SelectMany(IrTree.Nodes).ToList();
    return others.Count(node => node is IrLocalRef { Local: var named } && named == list)
      == others.Count(node => node is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount or IrCollectionOp.ListSet, Arguments: [IrLocalRef { Local: var read }, ..] } && read == list);
  }

  /// <summary>Whether a statement appends <c>null</c> as long as the list is shorter than the index, as JavaScript leaves holes; it never does where that is the length.</summary>
  private static bool IsFiller(IrStmt statement, IrLocal list, IrExpr at) => statement is IrWhile {
    Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef { Local: var counted }] }, Right: var index },
    Body.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [_, IrNull or IrNone] } }]
  } && counted == list && index == at;

  /// <summary>Writes the append in place of the write, without what only the write asked for: the filler, and the temporaries of the index and the value.</summary>
  /// <returns>The place of the append.</returns>
  private int Append(IrLocal list, IrExpr at, IrCollection append, List<IrStmt> pass, int index) {
    var write = pass[index];
    var start = index;
    while (start > 0 && IsFiller(pass[start - 1], list, at))
      --start;

    var reads = Reads(pass[start..(index + 1)].SelectMany(IrTree.Nodes));
    if (start > 0 && append.Arguments[1] is IrLocalRef { Local: var value } && pass[start - 1] is IrDeclare { Initializer: { } made } declaration && declaration.Local == value && this.IsOnlyIn(reads, value)) {
      append = append with { Arguments = [append.Arguments[0], made] };
      this._folded.Add(value);
      --start;
    }

    pass.RemoveRange(start, index - start);
    pass[start] = new IrExprStmt(append) { Origins = write.Origins };
    if (at is IrLocalRef { Local: var number } && this.IsOnlyIn(reads, number) && pass.FindIndex(0, start, statement => statement is IrDeclare named && named.Local == number) is var place and >= 0) {
      this._folded.Add(number);
      pass.RemoveAt(place);
      --start;
    }

    return start;
  }

  /// <summary>Whether a temporary is read by the statements that go and by no others.</summary>
  private bool IsOnlyIn(Dictionary<IrLocal, int> reads, IrLocal local) => !this._shared.Contains(local) && this._reads[local] == reads[local];

}
