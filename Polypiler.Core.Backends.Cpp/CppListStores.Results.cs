using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What the functions of a module tell of the lists they make (#4218): <c>CreateArray(16, 0)</c> gives 16 elements and
/// <c>nulls0(n)</c> as many as <c>n</c> says, a new array or a counted loop of appends.
/// </summary>
internal sealed partial class CppListStores {

  /// <summary>Puts arguments in the places of the parameters.</summary>
  private sealed class Arguments(IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrExpr> arguments) : CppMapper {

    private readonly Dictionary<IrLocal, IrExpr> _given = parameters.Zip(arguments).ToDictionary(pair => pair.First, pair => pair.Second);

    protected override IrExpr Value(IrExpr expression) => expression is IrLocalRef { Local: var local } && this._given.TryGetValue(local, out var argument) ? argument : this.Inside(expression);

    public IrExpr In(IrExpr expression) => this.Value(expression);

  }

  /// <summary>Puts the numbers in the places of the calls that only test them.</summary>
  private sealed class Numbers(CppListStores stores) : CppMapper {

    protected override IrExpr Value(IrExpr expression) => expression is IrCall { Type.IsInteger: true } call && stores.Given(call) is var (number, _) ? this.Value(number) : this.Inside(expression);

    public IrExpr In(IrExpr expression) => this.Value(expression);

  }

  /// <summary>Remembers how many elements the list or array a place is given has.</summary>
  private void Remember(Place place, IrExpr value, State state) {
    if (this.LengthOf(value, state) is not { } length)
      return;

    // A number below zero is a very great one without a sign, so the list has at least as many elements as the signed one says.
    while (length is IrConvert { Type.IsSigned: false, Contract: IrConversion.Wrap, Operand: { Type: { IsInteger: true, IsSigned: true } from } signed } wrapped && from.Bits <= wrapped.Type.Bits)
      length = signed;

    if ((CppLengthTerm.Constant(length) ?? CppNamedNumbers.Computed(new Numbers(this).In(length))) is { } count) {
      if (count >= 0 && count <= int.MaxValue)
        state.Least[place] = (int)count;
    } else if (this.TermOf(length, state) is { } term && !this.ChangesOf(value).Writes(term) && !term.Reads.Any(read => read is IrLocalRef { Local: var local } && local == place.Local))
      state.Made[place] = term with { Value = this.Resolved(length, state) };
  }

  /// <summary>The number of elements of a list or an array as it is made, or <see langword="null"/>.</summary>
  private IrExpr? LengthOf(IrExpr value, State state) => value switch {
    IrNewArray created => created.Length,
    IrCollection { Op: IrCollectionOp.ListNew } => new IrConst(IrType.I32, 0),
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [var array] } => this.LengthOf(array, state),
    IrCall call when this.ResultOf(call.Function) is { } result => this.Simple(new Arguments(this._functions[call.Function].Parameters, call.Arguments).In(result), state),
    { Type.IsArray: true } when this.PlaceOf(value, state) is { } place => state.Least.TryGetValue(place, out var least) ? new IrConst(IrType.I32, least) : state.Made.GetValueOrDefault(place)?.Value ?? new IrArrayLength(value),
    _ => CppFrameArrays.Elements(value) is { Count: > 0 and var count } ? new IrConst(IrType.I32, count) : null
  };

  /// <summary>The length of an array that was put in the place of a parameter by what it is made of.</summary>
  private IrExpr? Simple(IrExpr length, State state) => length is IrArrayLength { Array: var array } ? this.LengthOf(array, state) : length;

  /// <summary>A number with its variables replaced by what they were made from.</summary>
  private IrExpr Resolved(IrExpr value, State state) {
    var known = state.Indexes.ToList();
    return new Arguments([.. known.Select(pair => pair.Key)], [.. known.Select(pair => pair.Value)]).In(value);
  }

  /// <summary>What a return tells of the list or array it gives back: the least number of elements, and their number.</summary>
  private (int Least, CppLengthTerm? Made) Returned(IrExpr result, State state) {
    var place = this.PlaceOf(result, state);
    if (place is null || !(state.Least.ContainsKey(place) || state.Made.ContainsKey(place))) {
      place = new(result.Type, null, null, "");
      state = state.Copy();
      this.Remember(place, result, state);
    }

    return (state.Least.GetValueOrDefault(place), state.Made.GetValueOrDefault(place));
  }

  /// <summary>The number of elements of the list or array a function gives back, in terms of its parameters.</summary>
  private IrExpr? ResultOf(string name) {
    if (this._results.TryGetValue(name, out var known))
      return known;

    this._results[name] = null;
    if (!this._functions.TryGetValue(name, out var function))
      return null;

    // What a finally block does comes behind the return.
    if (function.ReturnType is { IsList: false, IsArray: false } || IrSequences.IsIterator(function) || Statements(function.Body).Any(statement => statement is IrTry or IrUsing))
      return null;

    var walk = new CppListStores(this);
    walk.Settle(function);
    return this._results[name] = walk.Result(function);
  }

  /// <summary>What all returns of the function that was walked have in common.</summary>
  private IrExpr? Result(IrFunction function) {
    if (this._returned.Count == 0)
      return null;

    var (made, written) = (this._returned[0].Made, this.ChangesOf(function.Body.Statements).Locals);
    if (made is not null && this._returned.All(result => made.Equals(result.Made))
      && IrTree.Nodes(made.Value!).OfType<IrLocalRef>().All(read => function.Parameters.Contains(read.Local) && !read.Local.IsReference && !written.Contains(read.Local)))
      return made.Value;

    return this._returned.Min(result => result.Least) is > 0 and var least ? new IrConst(IrType.I32, least) : null;
  }

  /// <summary>The number a call gives back where its function does nothing but test it, such as <c>PlyJsInteger(n)</c>.</summary>
  private (IrExpr Number, bool IsWhole)? Given(IrCall call) {
    if (!this._functions.TryGetValue(call.Function, out var function))
      return null;

    if (!this._numbers.TryGetValue(call.Function, out var known))
      this._numbers[call.Function] = known = this.Tested(function);

    return known is var (number, isWhole) ? (new Arguments(function.Parameters, call.Arguments).In(number), isWhole) : null;
  }

  private (IrExpr Number, bool IsWhole)? Tested(IrFunction function) {
    if (function.Body.Statements is not { Count: > 0 } statements || statements[^1] is not IrReturn { Value: { } number }
      || !(number is IrConst || (number is IrLocalRef { Local: { IsReference: false } local } && function.Parameters.Contains(local))))
      return null;

    var tests = statements.SkipLast(1).ToList();
    return tests.All(test => test is IrIf { Then.Statements: [IrThrow], Else: null }) && !(number is IrLocalRef { Local: var given } && this.ChangesOf(statements).Locals.Contains(given))
      ? (number, tests.Any(test => test is IrIf { Condition: IrBinary { Op: IrBinaryOp.NotEqual, Left: IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var whole] }, Right: var same } } && whole == number && same == number))
      : null;
  }

  /// <summary>A loop that counts from zero to a number and appends to a list in every pass leaves at least so many elements in it.</summary>
  /// <param name="statement">The loop.</param>
  /// <param name="before">The statement in front of it.</param>
  /// <param name="state">What is known behind it.</param>
  private void Filled(IrStmt statement, IrStmt? before, State state) {
    if (before is not IrDeclare { Local: var counter, Initializer: IrConst { Value: 0 } } || this._captured.Contains(counter)
      || CppCounters.LoopOf(statement, counter) is not { Condition: IrBinary { Op: IrBinaryOp.Less } condition } loop
      || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsUp: true, IsByOne: true }
      || IrBodies.Statements(loop.Body).Any(inner => inner is IrBreak or IrContinue)
      || this.ChangesOf(loop.Body.Statements).Locals.Contains(counter)
      || !Equals(this.TermOf(condition.Left, new()), this.TermOf(new IrLocalRef(counter), new())))
      return;

    var changes = this.ChangesOf([statement]);
    foreach (var appends in loop.Body.Statements.Select(inner => inner is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd } append } ? this.PlaceOf(append.Arguments[0], state) : null).OfType<Place>().GroupBy(list => list)) {
      var list = appends.Key;
      if (changes.Everything || changes.Shortened.Contains(list.List) || changes.Writes(list))
        continue;

      if (CppLengthTerm.Constant(condition.Right) is { } end) {
        if (end > 0 && state.Least.GetValueOrDefault(list) + end * appends.Count() is var least && least <= int.MaxValue)
          state.Least[list] = (int)least;
      } else if (this.TermOf(condition.Right, state) is { } term && !changes.Writes(term))
        state.Made[list] = term with { Value = this.Resolved(condition.Right, state) };
    }
  }

}
