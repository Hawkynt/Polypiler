using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Specialize;

public static partial class DeDynamicize {

  /// <summary>
  /// A counted loop: a counter that the loop's test bounds and that one statement of each pass steps up
  /// by a constant, and the sums - locals every assignment of which in the loop adds a term to them.
  /// </summary>
  /// <param name="Counter">The counter.</param>
  /// <param name="Step">The constant the counter is stepped by, at least 1.</param>
  /// <param name="StepValue">The step as the loop writes it.</param>
  /// <param name="Limit">The value the test compares the counter with.</param>
  /// <param name="Inclusive">Whether a pass begins with the counter at the limit itself (<c>&lt;=</c>) or only below it (<c>&lt;</c>).</param>
  /// <param name="Sums">Each sum and the assignments that add to it.</param>
  private sealed record CountedLoop(IrLocal Counter, Int128 Step, IrExpr StepValue, IrExpr Limit, bool Inclusive, IReadOnlyList<(IrLocal Sum, IReadOnlyList<IrAssign> Writes)> Sums);

  private sealed partial class Walker {

    /// <summary>The terms the assignments of the sums of the counted loops being walked add, joined over the current pass.</summary>
    private readonly Dictionary<IrAssign, (IrExpr Term, DynamicType Seen)> _terms = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The counted loop a pre-tested loop is, or <see langword="null"/>: its test compares a local with
    /// a limit (<c>i &lt; n</c>, <c>i &lt;= n</c>, or <c>n &gt; i</c>, <c>n &gt;= i</c>), and the local is
    /// assigned once in the loop, by a statement of the step or of the body itself - then the body never
    /// continues - that adds a positive constant to it. A sum is any other local the loop assigns only
    /// by adding to it a term that does not read it, in no loop nested in this one, so that each pass
    /// adds at most one term per assignment.
    /// </summary>
    private CountedLoop? Counted(IrExpr test, IrBlock body, IrBlock? step) {
      if (this._table.Classify(test) is not { Operation: DynamicOperation.Less or DynamicOperation.LessOrEqual or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual, Right: { } right } call)
        return null;
      var (counted, limit) = call.Operation is DynamicOperation.Less or DynamicOperation.LessOrEqual ? (call.Left, right) : (right, call.Left);
      if (counted is not IrLocalRef { Local: var counter } || !this.Plain(counter) || IrTree.Nodes(limit).OfType<IrLocalRef>().Any(reference => reference.Local == counter))
        return null;

      var shallow = new List<IrStmt>();
      var nested = new HashSet<IrStmt>(ReferenceEqualityComparer.Instance);
      void Visit(IrStmt statement, bool inner) {
        if (inner)
          nested.Add(statement);
        else
          shallow.Add(statement);
        var loop = statement is IrWhile or IrFor or IrDoWhile or IrForEachCollection or IrForEachSequence;
        foreach (var block in IrTree.Blocks(statement))
          foreach (var statementInside in block.Statements)
            Visit(statementInside, inner || loop);
      }

      foreach (var statement in body.Statements.Concat(step?.Statements ?? []))
        Visit(statement, false);
      var all = shallow.Concat(nested).ToList();
      var assigned = all.OfType<IrAssign>().ToLookup(assign => assign.Local);
      var otherwise = all.SelectMany(Declared).ToHashSet();

      if (assigned[counter].ToList() is not [var stepping] || otherwise.Contains(counter)
          || !(step is not null && step.Statements.Any(statement => ReferenceEquals(statement, stepping))
            || body.Statements.Any(statement => ReferenceEquals(statement, stepping)) && !all.Any(statement => statement is IrContinue))
          || this._table.Classify(stepping.Value) is not { Operation: DynamicOperation.Add, Left: IrLocalRef { Local: var stepped }, Right: { } by } || stepped != counter
          || StepOf(by) is not { } amount || amount < 1)
        return null;

      var sums = new List<(IrLocal, IReadOnlyList<IrAssign>)>();
      foreach (var writes in assigned.Where(writes => writes.Key != counter && this.Plain(writes.Key) && !otherwise.Contains(writes.Key))) {
        var sum = writes.Key;
        if (writes.All(write => !nested.Contains(write) && this._table.Classify(write.Value) is { Operation: DynamicOperation.Add, Left: IrLocalRef { Local: var into }, Right: { } term }
            && into == sum && !IrTree.Nodes(term).OfType<IrLocalRef>().Any(reference => reference.Local == sum)))
          sums.Add((sum, [.. writes]));
      }

      return new(counter, amount, by, limit, call.Operation is DynamicOperation.LessOrEqual or DynamicOperation.GreaterOrEqual, sums);
    }

    /// <summary>Whether a local is tracked and nothing but the walk's own statements write it.</summary>
    private bool Plain(IrLocal local) => this._tracked.Contains(local) && !this._escaping.Contains(local) && !this._closureWritten.Contains(local);

    /// <summary>The locals a statement itself writes other than by an assignment: as <see cref="Written"/> finds them, not in the statements nested in it.</summary>
    private static IEnumerable<IrLocal> Declared(IrStmt statement) => statement switch {
      IrDeclare declare => [declare.Local],
      IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
      IrForEachSequence loop => [loop.Element],
      IrUsing scope => [scope.Resource],
      IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
      _ => []
    };

    /// <summary>The constant a step is, boxed or not; <see langword="null"/> for every other expression.</summary>
    private static Int128? StepOf(IrExpr value) => value is IrVariantOf { Value: { } payload } ? Constant(payload) : Constant(value);

    /// <summary>Starts a pass of a counted loop: the terms of its sums are those the pass adds.</summary>
    private void Begin(CountedLoop loop) {
      foreach (var (_, writes) in loop.Sums)
        foreach (var write in writes)
          this._terms[write] = (this._table.Classify(write.Value)!.Right!, DynamicType.Nothing);
    }

    /// <summary>Joins the term an assignment of a sum adds in a state into what the pass has seen it add.</summary>
    private void Term(IrAssign assign, DynamicState<IrLocal> state) {
      if (this._terms.TryGetValue(assign, out var term))
        this._terms[assign] = (term.Term, DynamicType.Join(term.Seen, this.Eval(term.Term, state).Type, this._domain.Policy));
    }

    /// <summary>
    /// The head of a counted loop after a pass, its counter and sums bounded by counting the passes
    /// instead of widened. A pass begins only where the counter has not passed the limit, and every
    /// pass steps the counter up by the step, so a counter that starts at <c>s</c> makes at most
    /// <c>(last - s) / step + 1</c> passes, <c>last</c> the largest value of the limit's range a pass may
    /// begin with; the counter lies between <c>s</c> and <c>last + step</c>. A sum adds at most one term
    /// per assignment and pass, so it lies within its start plus that many of the smallest and the
    /// largest term. Both bounds hold only where the language adds them exactly, which its table
    /// proves: the sum of a bound and a term must be the exact sum, of the same type. Anything else -
    /// a start or a limit that is no integer of a range, a term of more than one type or none - leaves
    /// the widened head.
    /// </summary>
    private DynamicState<IrLocal> Bounded(CountedLoop loop, DynamicState<IrLocal> entry, DynamicState<IrLocal> head, DynamicState<IrLocal> grown) {
      static (DynamicExact Element, ValueRange Range)? Ranged(DynamicType type) => type is DynamicExact { Type.IsInteger: true } exact ? (exact, exact.Range ?? ValueRange.Of(exact.Type)) : null;
      static bool Fits(BigInteger value) => value >= (BigInteger)Int128.MinValue && value <= (BigInteger)Int128.MaxValue;

      if (entry[loop.Counter] is not { IsStatic: true } start || Ranged(start.Type) is not var (counter, from)
          || Ranged(this.Eval(loop.Limit, head).Type) is not var (_, limit) || Ranged(this.Eval(loop.StepValue, head).Type) is not var (step, _))
        return grown;
      var last = loop.Inclusive ? limit.Max : limit.Max - 1;
      var passes = last < from.Min ? BigInteger.Zero : ((BigInteger)last - (BigInteger)from.Min) / (BigInteger)loop.Step + 1;
      var top = Int128.Max(from.Max, last);
      if (!this.Exactly(counter, new ValueRange(from.Min, top), step, ValueRange.Of(loop.Step)))
        return grown;
      var bounded = grown.With(loop.Counter, DynamicFact.Proven(Hull(head[loop.Counter], counter, new ValueRange(from.Min, Int128.Max(from.Max, last + loop.Step)))));

      foreach (var (sum, writes) in loop.Sums) {
        var terms = writes.Select(write => this._terms[write].Seen).Where(seen => seen is not DynamicNothing).ToList();
        if (entry[sum] is not { IsStatic: true } begin || Ranged(begin.Type) is not var (element, initial)
            || terms.Select(seen => seen.Plain).Distinct().Count() > 1 || terms.Any(seen => Ranged(seen) is null))
          continue;
        var span = terms.Count == 0 ? ValueRange.Of(0) : terms.Select(seen => Ranged(seen)!.Value.Range).Aggregate((a, b) => new ValueRange(Int128.Min(a.Min, b.Min), Int128.Max(a.Max, b.Max)));
        var count = passes * writes.Count;
        var low = (BigInteger)initial.Min + count * BigInteger.Min(0, (BigInteger)span.Min);
        var high = (BigInteger)initial.Max + count * BigInteger.Max(0, (BigInteger)span.Max);
        if (!Fits(low) || !Fits(high))
          continue;
        var range = new ValueRange((Int128)low, (Int128)high);
        if (terms.Count > 0 && !this.Exactly(element, range, (DynamicExact)terms[0].Plain, span))
          continue;
        bounded = bounded.With(sum, DynamicFact.Proven(Hull(head[sum], element, range)));
      }

      return bounded;
    }

    /// <summary>Whether the language adds a value of one range to one of another exactly, in the type of the first.</summary>
    private bool Exactly(DynamicExact into, ValueRange range, DynamicExact term, ValueRange terms) {
      var exact = new ValueRange(range.Min + terms.Min, range.Max + terms.Max);
      return this._table.Result(DynamicOperation.Add, DynamicType.Exact(into.Type, into.Tag, range), DynamicType.Exact(term.Type, term.Tag, terms)) is DynamicExact result
        && result.Type == into.Type && result.Tag == into.Tag && (result.Range ?? ValueRange.Of(result.Type)) == exact;
    }

    /// <summary>A bound joined with the head's own fact where that is of the same type, so that a head never shrinks.</summary>
    private static DynamicType Hull(DynamicFact head, DynamicExact element, ValueRange range)
      => head.Type is DynamicExact known && known.Type == element.Type && known.Tag == element.Tag && (known.Range ?? ValueRange.Of(known.Type)) is var had
        ? DynamicType.Exact(element.Type, element.Tag, new ValueRange(Int128.Min(had.Min, range.Min), Int128.Max(had.Max, range.Max)))
        : DynamicType.Exact(element.Type, element.Tag, range);

  }

}
