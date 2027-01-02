using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What the callers of a function tell of the integers it is given (#5032): where only calls of the module reach it, each parameter
/// starts with the range all of them pass, <c>x[a] += x[b]</c> in a quarter round that is only called with positions inside of the
/// state. The functions are walked with the callers first, so that what one was given goes on to those it calls; one that
/// is part of a circle of calls starts with nothing.
/// </summary>
internal sealed partial class CppProvenRanges {

  /// <summary>The range of each argument of the calls that were walked, by the function that is called; only of those nothing but calls reaches.</summary>
  private readonly Dictionary<string, ValueRange[]> _passed = new(StringComparer.Ordinal);

  private void WalkCallersFirst(IrModule module, long budget, bool isComplete) {
    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var callers = CppListStores.CallsOf(module, isComplete).ToDictionary(calls => calls.Key, calls => calls.Value.Select(call => call.Caller).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
    foreach (var name in callers.Keys)
      this._passed[name] = [.. functions[name].Parameters.Select(_ => ValueRange.Unreachable)];

    var (seen, walked) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
    foreach (var function in module.Functions)
      Visit(function.Name);

    void Visit(string name) {
      if (!seen.Add(name))
        return;

      var calling = callers.GetValueOrDefault(name) ?? [];
      foreach (var caller in calling)
        Visit(caller);
      this.Walk(functions[name], calling.Count > 0 && walked.IsSupersetOf(calling) ? this.GivenTo(functions[name]) : [], budget);
      walked.Add(name);
    }
  }

  private static bool IsNumber(IrLocal parameter) => parameter is { IsReference: false, Type: { IsInteger: true, IsEnum: false } };

  /// <summary>The ranges all calls of a function pass that say more than the type of the parameter.</summary>
  private List<(IrLocal Parameter, ValueRange Range)> GivenTo(IrFunction function)
    => [.. function.Parameters.Zip(this._passed[function.Name]).Where(given => IsNumber(given.First) && !given.Second.IsEmpty && given.Second != ValueRange.Of(given.First.Type))];

  /// <summary>Notes what a call passes where it stands; any number of its type where nothing is known.</summary>
  private void NoteCall(IrExpr call, FactState<ValueRange>? state) {
    if (CppWordFacts.Callee(call) is not { } called || !this._passed.TryGetValue(called, out var passed))
      return;

    foreach (var (index, argument) in IrTree.Operands(call).Index().Where(argument => argument.Item.Type.IsInteger))
      passed[index] = RangeDomain.Instance.Join(passed[index], state is not null && RangeOf(argument, state) is { IsEmpty: false } range ? range : ValueRange.Of(argument.Type));
  }

}
