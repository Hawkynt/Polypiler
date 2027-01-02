using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What the callers of a function tell of the arrays, lists and views it is given (#4927): where only calls of the module reach
/// it, each parameter starts with the least number of elements any of them passes. The functions are walked with the callers
/// first, so that what one was given goes on to those it calls; one that is part of a circle of calls through others starts with nothing.
/// </summary>
internal sealed partial class CppListStores {

  /// <summary>The calls of each function nothing but calls reaches, with the function each stands in; <see langword="null"/> in a walk that settles writes.</summary>
  private Dictionary<string, List<(string Caller, IrExpr Call)>>? _calls;

  /// <summary>The least number of elements of each argument of the calls that were walked, 0 where it is not known.</summary>
  private readonly Dictionary<IrExpr, int[]> _passed = new(ReferenceEqualityComparer.Instance);

  /// <summary>The functions whose calls were all walked.</summary>
  private readonly HashSet<string> _walked = new(StringComparer.Ordinal);

  /// <summary>The least number of elements each parameter of the function that is walked is given, the largest number where nothing calls it.</summary>
  private List<int> _given = [];

  /// <summary>The calls of each function nothing but calls of the module reaches, with the function each stands in.</summary>
  internal static Dictionary<string, List<(string Caller, IrExpr Call)>> CallsOf(IrModule module, bool isComplete) {
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).Select(node => (Caller: function.Name, Call: node))).ToList();
    var known = CppWordFacts.Internal(module, withLibrary: isComplete).Keys.Except(nodes.Select(node => node.Call).OfType<IrBoundMethod>().Select(bound => bound.Method.Function)).ToHashSet(StringComparer.Ordinal);
    return nodes.Where(node => CppWordFacts.Callee(node.Call) is { } called && known.Contains(called)).GroupBy(node => CppWordFacts.Callee(node.Call)!, StringComparer.Ordinal).ToDictionary(calls => calls.Key, calls => calls.ToList(), StringComparer.Ordinal);
  }

  /// <summary>Walks the functions of a module, each behind those that call it.</summary>
  private void SettleCallersFirst(IrModule module, bool isComplete) {
    this._calls = CallsOf(module, isComplete);
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var function in module.Functions)
      Walk(function.Name);

    void Walk(string name) {
      if (!seen.Add(name))
        return;

      foreach (var (caller, _) in this._calls.GetValueOrDefault(name) ?? [])
        Walk(caller);
      this.SettleGiven(this._functions[name]);
    }
  }

  /// <summary>
  /// Walks a function with what its calls pass. Its calls of itself are only known behind the walk: where one of them passes less
  /// than was taken for known, it is walked again with that, and what holds in every walk is what is left of the first one.
  /// </summary>
  private void SettleGiven(IrFunction function) {
    // The body of a sequence runs when it is asked for an element, and a list may be shorter by then.
    var isLate = Statements(function.Body).Any(statement => statement is IrYield or IrYieldFrom);
    var passed = this.PassedTo(function, call => call.Caller != function.Name);
    do {
      this._given = isLate ? [] : passed;
      this.Settle(function);
      this._walked.Add(function.Name);
      passed = this.PassedTo(function, _ => true);
    } while (!isLate && !passed.SequenceEqual(this._given));
  }

  /// <summary>The least number of elements some of the calls of a function pass for each parameter: none where one of them was not walked, and the largest number where there are no calls.</summary>
  private List<int> PassedTo(IrFunction function, Func<(string Caller, IrExpr Call), bool> counts) {
    var calls = (this._calls!.GetValueOrDefault(function.Name) ?? []).Where(counts).Select(call => this._walked.Contains(call.Caller) ? this._passed.GetValueOrDefault(call.Call) : null).ToList();
    return [.. function.Parameters.Select((_, index) => calls.Select(passed => passed?[index] ?? 0).DefaultIfEmpty(int.MaxValue).Min())];
  }

  /// <summary>What is known where the function that is walked starts.</summary>
  private State Entry(IrFunction function) {
    var state = new State();
    foreach (var (parameter, least) in function.Parameters.Zip(this._given))
      if (least is > 0 and < int.MaxValue)
        state.Least[new(parameter.Type, parameter, null, null)] = least;
    return state;
  }

  /// <summary>Notes what an argument that was just evaluated passes to the function that is called.</summary>
  /// <param name="passed">What the arguments pass.</param>
  /// <param name="operands">The arguments up to this one, the receiver of a method in front of them.</param>
  /// <param name="state">What is known behind it.</param>
  private void NoteArgument(int[] passed, IReadOnlyList<IrExpr> operands, State state) {
    var changes = this.ChangesOf(operands[^1]);
    for (var index = 0; index < operands.Count - 1; ++index)
      if (operands[index].Type.IsList && (changes.Everything || changes.Shortened.Contains(operands[index].Type)))
        passed[index] = 0;
    passed[operands.Count - 1] = this.LeastOf(operands[^1], state);
  }

  /// <summary>The least number of elements of an argument, 0 where it is not known or the argument has none.</summary>
  private int LeastOf(IrExpr value, State state) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var whole] } => this.LeastOf(whole, state),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [_, _, var length] } => CppNamedNumbers.Computed(length) is { } count && count > 0 && count <= int.MaxValue ? (int)count : 0,
    IrGlobalRef { Global: { Type.IsArray: true, Mutability: not IrGlobalMutability.Mutable, Initializer: { } first } } => this.LeastOf(first, new()),
    _ => this.Returned(value, state).Least
  };

}
