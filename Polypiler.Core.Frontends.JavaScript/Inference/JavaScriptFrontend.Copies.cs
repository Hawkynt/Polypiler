using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The copies of a function that JavaScript uses as a generic: a function the file does not export,
/// that is no member of a class and that its calls pass values of several kinds - an
/// <c>Int32Array</c> here, a <c>Float64Array</c> there - gets one copy per combination of the kinds
/// its calls pass, each typed on its own, and each call calls the copy of its kind; so does one whose array parameter the function
/// writes and its calls pass arrays of different elements, <c>ClearArray</c> of bytes and of words (#2611). A copy is named
/// in the IR as an instantiation is, <c>middle&lt;i32[]&gt;</c>, without an origin. An exported
/// function keeps one type per parameter, which a caller outside the file relies on.
/// </summary>
public static partial class JavaScriptFrontend {

  /// <summary>
  /// The calls that need a copy of the function they call: of each function that is not public, no
  /// member and not called from an initializer, and whose parameters take values of two kinds, every
  /// call by its callee with the number of the combination of kinds it passes. Empty when no function needs copies.
  /// </summary>
  private static Dictionary<CallSite, (IFunction Function, int Copy)> Wanted(TypeInference inference, List<FunctionModel> models) {
    var wanted = new Dictionary<CallSite, (IFunction Function, int Copy)>();
    var initialized = inference.Initializers.Flows.Where(flow => flow.Kind == FlowKind.Argument).Select(flow => flow.Callee).ToHashSet();
    foreach (var model in models.Where(model => model.Candidate is { Class: null, IsNested: false } && !initialized.Contains(model.Candidate)
        // A parameter JSDoc states keeps one type: calls that pass an Array and a typed array to its T[] are refused, not copied (#1374);
        // a view and an array of its own of the stated elements, both typed arrays to JavaScript, are copied (#2839).
        && (!model.IsPublic && model.Parameters.Exists(parameter => (Undecided(parameter) && Split(parameter.Entry)) || inference.IsCopiedPerArray(model, parameter)
            || StatedArray(parameter) && parameter.Entry.Kind == JsKind.Conflict && PassesView(inference, models, model, parameter))
          || model.IsPublic && model.Parameters.Exists(StatedArray)))) {
      // An array the function writes an element of is the caller's: a list of bytes and one of words are two copies, not one of words (#2611).
      var fine = !model.Parameters.Exists(parameter => Undecided(parameter) && Split(parameter.Entry));
      var calls = models
        .SelectMany(caller => caller.Flows.Where(flow => flow.Kind == FlowKind.Argument && flow.Callee == model.Candidate && flow.Source is CallExpression).Select(flow => (Caller: caller, Call: (CallExpression)flow.Source!)))
        .DistinctBy(entry => entry.Call)
        .Select(entry => {
          inference.Enter(entry.Caller);
          // A value and the same value or null are one kind: the copy for both takes the null, as two copies of one signature cannot (#2344).
          // A stated BigInt the calls pass Numbers and BigInts gets a copy per kind, a Number of any range being one (#2677).
          return (entry.Caller, entry.Call, Kinds: string.Join(",", entry.Call.Arguments.Select((argument, index) => model.Parameters.ElementAtOrDefault(index) is { } parameter && IsStatedBigInt(parameter)
            ? inference.Of(argument).Present.Kind.ToString() : Kind(inference.Of(argument), fine))), Views: Views(inference, model, entry.Call));
        })
        .ToList();
      // A function called from outside keeps the arrays it states: the calls that pass a view to one call a copy for the views they
      // pass, the others the function (#2839).
      if (model.IsPublic) {
        var viewed = calls.Where(call => call.Views.Contains('v')).ToList();
        var shapes = viewed.Select(call => call.Views).Distinct().ToList();
        foreach (var (caller, call, _, views) in viewed)
          wanted[new(call.Callee, caller.Candidate.Name)] = (model.Candidate.Function, shapes.IndexOf(views) + 1);

        continue;
      }

      var kinds = calls.Select(call => call.Kinds).Distinct().ToList();
      if (kinds.Count < 2)
        continue;

      foreach (var (_, call, kind, _) in calls)
        wanted[new(call.Callee)] = (model.Candidate.Function, kinds.IndexOf(kind) + 1);
    }

    return wanted;
  }

  /// <summary>
  /// Whether the calls pass a parameter values of two kinds: a conflict, or a list and a typed array, which a copy each keeps as they are
  /// rather than the typed array copied into a list where it enters (#2688).
  /// </summary>
  private static bool Split(JsType entry) => entry.Kind == JsKind.Conflict || entry.Present.Wrapped is not null;

  /// <summary>Whether JSDoc states a parameter as an array of its own of fixed length, a typed array or <c>T[]</c>, which a view may be passed for (#2839).</summary>
  private static bool StatedArray(Variable parameter) => parameter.Declared is { Kind: JsKind.Array, IsGrowable: false, IsView: false };

  /// <summary>
  /// Which arguments of a call are views passed for an array JSDoc states that the function writes: a <c>v</c> for each, a <c>-</c> for
  /// any other. One the function only reads takes a copy of the view instead, which nobody can tell from it (#2839). The inference has
  /// to have entered the caller.
  /// </summary>
  private static string Views(TypeInference inference, FunctionModel model, CallExpression call)
    => new([.. call.Arguments.Select((argument, index) => model.Parameters.ElementAtOrDefault(index) is { } parameter && StatedArray(parameter) && !inference.OnlyReads(parameter)
      && inference.Of(argument).Present.IsView ? 'v' : '-')]);

  /// <summary>Whether a call of the file passes a view for a parameter (#2839).</summary>
  private static bool PassesView(TypeInference inference, List<FunctionModel> models, FunctionModel model, Variable parameter) {
    var index = model.Parameters.IndexOf(parameter);
    return models.Exists(caller => caller.Flows.Exists(flow => flow.Kind == FlowKind.Argument && flow.Callee == model.Candidate && flow.Index == index && !flow.Missing
      && Viewed(inference, caller, flow.Node)));
  }

  private static bool Viewed(TypeInference inference, FunctionModel caller, Node argument) {
    inference.Enter(caller);
    return inference.Of(argument).IsView;
  }

  /// <summary>Whether the calls decide a parameter: one JSDoc states nothing of, or a BigInt it states, which Numbers may take (#2677).</summary>
  private static bool Undecided(Variable parameter) => parameter.Declared is null || IsStatedBigInt(parameter);

  /// <summary>Whether JSDoc states a parameter as a BigInt of any magnitude, which Numbers may take (#2677); a stated int64 keeps its one kind (#1401).</summary>
  internal static bool IsStatedBigInt(Variable parameter) => parameter.Declared is { Kind: JsKind.BigInt, IsStated: true, IsUnbounded: true };

  /// <summary>
  /// The calls of the copies of a function that writes its array parameter, grouped again by the kinds they pass once the copies
  /// are made (#2647): the first pass sees the arrays its one function joined, a list of bytes as one of words, and the copies tell
  /// them apart further. Empty where every copy's calls pass one kind and every kind goes to one copy.
  /// </summary>
  private static Dictionary<CallSite, (IFunction Function, int Copy)> Regrouped(TypeInference inference, List<FunctionModel> models, Dictionary<CallSite, (IFunction Function, int Copy)> copies) {
    var regrouped = new Dictionary<CallSite, (IFunction Function, int Copy)>(copies);
    var changed = false;
    foreach (var function in copies.Values.Select(entry => entry.Function).Distinct()) {
      var copied = models.Where(model => model.Candidate.Function == function).ToList();
      // A function called from outside has copies for the views its calls pass, which Cascaded groups (#2839).
      if (copied.Exists(model => model.IsPublic) || !copied.Exists(model => model.Parameters.Exists(parameter => inference.IsCopiedPerArray(model, parameter))))
        continue;

      var calls = models
        .SelectMany(caller => caller.Flows.Where(flow => flow.Kind == FlowKind.Argument && copied.Exists(model => model.Candidate == flow.Callee) && flow.Source is CallExpression).Select(flow => (Caller: caller, Call: (CallExpression)flow.Source!)))
        .DistinctBy(entry => entry.Call)
        .Select(entry => {
          inference.Enter(entry.Caller);
          return (entry.Call, Kinds: string.Join(",", entry.Call.Arguments.Select(argument => Kind(inference.Of(argument), true))));
        })
        .ToList();
      if (calls.GroupBy(call => copies[new(call.Call.Callee)].Copy).All(copy => copy.Select(call => call.Kinds).Distinct().Count() == 1)
          && calls.GroupBy(call => call.Kinds).All(kind => kind.Select(call => copies[new(call.Call.Callee)].Copy).Distinct().Count() == 1))
        continue;

      var kinds = calls.Select(call => call.Kinds).Distinct().ToList();
      foreach (var (call, kind) in calls)
        regrouped[new(call.Callee)] = (function, kinds.IndexOf(kind) + 1);

      changed = true;
    }

    return changed ? regrouped : [];
  }

  /// <summary>
  /// The calls of a function called from outside that pass views, its copies' calls among them, grouped again once the copies are
  /// made (#2839): a copy for views passes a view where its function passes an array of its own, and calls a copy for views itself.
  /// Empty where the calls that pass views already call the copies for them.
  /// </summary>
  private static Dictionary<CallSite, (IFunction Function, int Copy)> Cascaded(TypeInference inference, List<FunctionModel> models, Dictionary<CallSite, (IFunction Function, int Copy)> copies) {
    var cascaded = new Dictionary<CallSite, (IFunction Function, int Copy)>(copies);
    foreach (var model in models.Where(model => model is { IsPublic: true, Candidate: { Class: null, IsNested: false } } && model.Parameters.Exists(StatedArray))) {
      var function = model.Candidate.Function;
      var viewed = models
        .SelectMany(caller => caller.Flows.Where(flow => flow.Kind == FlowKind.Argument && flow.Source is CallExpression && flow.Callee is { } callee && callee.Function == function)
          .Select(flow => (Caller: caller, Call: (CallExpression)flow.Source!)))
        .DistinctBy(entry => (entry.Caller, entry.Call))
        .Select(entry => {
          inference.Enter(entry.Caller);
          return (entry.Caller, entry.Call, Views: Views(inference, model, entry.Call));
        })
        .Where(entry => entry.Views.Contains('v'))
        .ToList();
      var shapes = viewed.Select(entry => entry.Views).Distinct().ToList();
      foreach (var site in cascaded.Keys.Where(site => cascaded[site].Function == function).ToList())
        cascaded.Remove(site);
      foreach (var (caller, call, views) in viewed)
        cascaded[new(call.Callee, caller.Candidate.Name)] = (function, shapes.IndexOf(views) + 1);
    }

    return cascaded.Count == copies.Count && cascaded.All(entry => copies.TryGetValue(entry.Key, out var copy) && copy == entry.Value) ? [] : cascaded;
  }

  /// <summary>
  /// The kind of a value a call passes, as the copies tell them apart: what it is when it is present; with <paramref name="fine"/>,
  /// an array or a list by the IR type of its elements as well (#2611).
  /// </summary>
  private static string Kind(JsType type, bool fine) {
    var present = type.Kind != JsKind.Null && type.IsAbsent ? type.Present : type;
    return fine && present is { Kind: JsKind.Array, Element.Ir: { } element } ? $"{present.Describe()} of {element}" : present.Describe();
  }

  /// <summary>
  /// Replaces every function that calls need copies of by its copies, named after it with the number
  /// of the copy, <c>middle&lt;1&gt;</c>, and says which copy each of those calls calls.
  /// </summary>
  private static Dictionary<CallSite, Candidate> Copies(List<Candidate> candidates, Dictionary<CallSite, (IFunction Function, int Copy)> copies, System.Func<Candidate, bool> kept) {
    var redirects = new Dictionary<CallSite, Candidate>();
    foreach (var group in copies.GroupBy(entry => entry.Value.Function)) {
      var original = candidates.First(candidate => candidate.Function == group.Key);
      var made = group.Select(entry => entry.Value.Copy).Distinct().Order().ToDictionary(copy => copy, copy => new Candidate($"{original.Name}<{copy}>", original.Anchor, original.Function) {
        // A function of an object of functions stays one: its calls name it through the object (#1411).
        Documentation = original.Documentation, Problem = original.Problem, IsProperty = original.IsProperty, Owner = original.Owner
      });
      // A function called from outside stays as it is beside its copies, for the calls that pass what it states (#2839).
      candidates.InsertRange(candidates.IndexOf(original) + (kept(original) ? 1 : 0), made.Values);
      if (!kept(original))
        candidates.Remove(original);
      foreach (var (callee, (_, copy)) in group)
        redirects[callee] = made[copy];
    }

    return redirects;
  }

  /// <summary>The module with each copy named as an instantiation, after the types of its parameters: <c>middle&lt;i32[]&gt;</c>.</summary>
  private static IrModule Named(IrModule module, IEnumerable<Candidate> copies) {
    var names = new Dictionary<string, string>();
    var taken = module.Functions.Select(function => function.Name).ToHashSet();
    foreach (var copy in copies.Select(candidate => candidate.Name).Distinct()) {
      var function = module.Functions.First(candidate => candidate.Name == copy);
      var name = IrGenerics.Mangle(IrGenerics.SourceName(copy), function.Parameters.Select(parameter => parameter.Type));
      if (taken.Add(name))
        names[copy] = name;
    }

    return names.Count == 0 ? module : IrGenerics.Rename(module, names);
  }

}
