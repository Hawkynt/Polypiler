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
        // A function a caller outside the file may call keeps its signature, and only its calls in the file take copies: per shape (#2849),
        // or for the views they pass (#2839).
        && model.Parameters.Exists(parameter => (!model.IsPublic && ((Undecided(parameter) && Split(parameter.Entry)) || inference.IsCopiedPerArray(model, parameter)
              || StatedArray(parameter) && parameter.Entry.Kind == JsKind.Conflict && PassesView(inference, models, model, parameter)))
          || model.IsPublic && StatedArray(parameter)
          || Shaped(inference, models, model, parameter)))) {
      // An array the function writes an element of is the caller's: a list of bytes and one of words are two copies, not one of words (#2611).
      var fine = !model.Parameters.Exists(parameter => Undecided(parameter) && Split(parameter.Entry));
      // A call of the function itself passed to a stated BigInt is of the kind its own argument there is: the copy of that kind gives it,
      // where the one function of the first pass gives the variant of both kinds (#4184).
      var own = models.SelectMany(caller => caller.Flows.Where(flow => flow.Kind == FlowKind.Argument && flow.Callee == model.Candidate).Select(flow => flow.Source))
        .OfType<CallExpression>().ToHashSet();
      string StatedKind(Node argument, int index)
        => argument is CallExpression inner && own.Contains(inner) && index < inner.Arguments.Count ? StatedKind(inner.Arguments[index], index) : inference.Of(argument).Present.Kind.ToString();
      var calls = models
        .SelectMany(caller => caller.Flows.Where(flow => flow.Kind == FlowKind.Argument && flow.Callee == model.Candidate && flow.Source is CallExpression).Select(flow => (Caller: caller, Call: (CallExpression)flow.Source!)))
        .DistinctBy(entry => entry.Call)
        .Select(entry => {
          inference.Enter(entry.Caller);
          // A value and the same value or null are one kind: the copy for both takes the null, as two copies of one signature cannot (#2344).
          // A stated BigInt the calls pass Numbers and BigInts gets a copy per kind, a Number of any range being one (#2677).
          return (entry.Caller, entry.Call, Kinds: string.Join(",", entry.Call.Arguments.Select((argument, index) => model.Parameters.ElementAtOrDefault(index) is { } parameter && IsStatedBigInt(parameter)
            ? StatedKind(argument, index) : Kind(Passed(inference.Of(argument), model.Parameters.ElementAtOrDefault(index)), fine))), Views: Views(inference, model, entry.Caller, entry.Call));
        })
        .ToList();
      if (model.IsPublic) {
        // The calls that pass a view to an array the function states call a copy for the views they pass (#2839).
        var viewed = calls.Where(call => call.Views.Contains('v')).ToList();
        // The others of the signature the function has call the function; those of another shape take copies, and none is made when no
        // call keeps the function (#2849).
        var others = calls.Except(viewed).ToList();
        var reshaped = model.Parameters.Exists(parameter => Shaped(inference, models, model, parameter))
          ? others.Where(call => call.Kinds != Signature(model, call.Call.Arguments.Count, fine)).ToList() : [];
        var signatures = reshaped.Count < others.Count ? reshaped.Select(call => call.Kinds).Distinct().ToList() : [];
        if (signatures.Count > 0)
          foreach (var (_, call, kind, _) in reshaped)
            wanted[new(call.Callee)] = (model.Candidate.Function, signatures.IndexOf(kind) + 1);

        var shapes = viewed.Select(call => call.Views).Distinct().ToList();
        foreach (var (caller, call, _, views) in viewed)
          wanted[new(call.Callee, caller.Candidate.Name)] = (model.Candidate.Function, signatures.Count + shapes.IndexOf(views) + 1);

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
  /// Whether the calls pass a parameter nothing states arrays of two element types of the IR, one of them a typed array or an array
  /// JSDoc states, which the function only reads (#2849): ed25519.js hashes its stated <c>uint8[]</c> key and the Arrays <c>concat</c>
  /// makes with one <c>sha512Hash(data)</c>. The parameter is not widened to the Array of doubles a typed array cannot enter; each shape
  /// gets a copy of its own, named after it as an instantiation is.
  /// </summary>
  private static bool Shaped(TypeInference inference, List<FunctionModel> models, FunctionModel model, Variable parameter) {
    if (parameter is not { Declared: null or { Kind: JsKind.Array }, Entry: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false, IsView: false } })
      return false;

    var index = model.Parameters.IndexOf(parameter);
    // An Array literal takes the elements JSDoc states of the parameter, the typed array's IR type: a copy of its own would be the
    // typed array's signature twice, which a target that overloads by types cannot tell apart, and the literal asks for none.
    var passed = models.SelectMany(caller => caller.Flows.Where(flow => flow.Kind == FlowKind.Argument && flow.Callee == model.Candidate && flow.Index == index && !flow.Missing
        && (parameter.Declared?.Element?.Ir is null || flow.Node is not ArrayExpression))
      .Select(flow => {
        inference.Enter(caller);
        return inference.Of(flow.Node).Present;
      })).ToList();
    return passed.Count > 0 && passed.TrueForAll(type => type is { Kind: JsKind.Array, IsView: false, IsGrowable: false, Element.Ir: not null })
      && passed.Exists(type => !type.IsPlain || type.IsStated)
      && passed.Select(type => type.Element!.Ir).Distinct().Count() > 1;
  }

  /// <summary>The kinds of the first <paramref name="count"/> parameters of a function as its calls are grouped, which a call that keeps the function passes.</summary>
  private static string Signature(FunctionModel model, int count, bool fine)
    => string.Join(",", model.Parameters.Take(count).Select(parameter => IsStatedBigInt(parameter) ? parameter.Entry.Present.Kind.ToString() : Kind(parameter.Entry, fine)));

  /// <summary>
  /// Whether the calls pass a parameter values of two kinds: a conflict, or a list and a typed array, which a copy each keeps as they are
  /// rather than the typed array copied into a list where it enters (#2688).
  /// </summary>
  private static bool Split(JsType entry) => entry.Kind == JsKind.Conflict || entry.Present.Wrapped is not null;

  /// <summary>Whether JSDoc states a parameter as an array of its own of fixed length, a typed array or <c>T[]</c>, which a view may be passed for (#2839).</summary>
  private static bool StatedArray(Variable parameter) => parameter.Declared is { Kind: JsKind.Array, IsGrowable: false, IsView: false };

  /// <summary>
  /// Which arguments of a call are views passed for an array JSDoc states that the function writes, or a copy of which could be told
  /// from the view (#2675): a <c>v</c> for each, a <c>-</c> for any other, which takes a copy of the view instead (#2839). A
  /// function that keeps the parameter past the call takes no view, which lives on the stack of the caller, and the call is refused
  /// where it is lowered. The inference has to have entered the caller.
  /// </summary>
  private static string Views(TypeInference inference, FunctionModel model, FunctionModel caller, CallExpression call)
    => new([.. call.Arguments.Select((argument, index) => model.Parameters.ElementAtOrDefault(index) is { } parameter && StatedArray(parameter) && inference.Of(argument).Present.IsView
      && (!inference.OnlyReads(parameter) || inference.KeepsNoReference(parameter) && inference.TellsCopy(caller, call, argument, parameter)) ? 'v' : '-')]);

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
          return (entry.Call, Kinds: string.Join(",", entry.Call.Arguments.Select((argument, index) => Kind(Passed(inference.Of(argument), copied[0].Parameters.ElementAtOrDefault(index)), true))));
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
          return (entry.Caller, entry.Call, Views: Views(inference, model, entry.Caller, entry.Call));
        })
        .Where(entry => entry.Views.Contains('v'))
        .ToList();
      var shapes = viewed.Select(entry => entry.Views).Distinct().ToList();
      foreach (var site in cascaded.Keys.Where(site => site.Caller is not null && cascaded[site].Function == function).ToList())
        cascaded.Remove(site);
      // The copies per shape, which every caller calls, keep their numbers; those for views follow them (#2849).
      var numbered = cascaded.Values.Where(entry => entry.Function == function).Select(entry => entry.Copy).DefaultIfEmpty().Max();
      foreach (var (caller, call, views) in viewed)
        cascaded[new(call.Callee, caller.Candidate.Name)] = (function, numbered + shapes.IndexOf(views) + 1);
    }

    return cascaded.Count == copies.Count && cascaded.All(entry => copies.TryGetValue(entry.Key, out var copy) && copy == entry.Value) ? [] : cascaded;
  }

  /// <summary>
  /// What a call passes for a parameter as the copies group it: a null passed where JSDoc states an array is that array, absent, as a
  /// copy of its own would have the signature of the array's (#4004).
  /// </summary>
  private static JsType Passed(JsType argument, Variable? parameter)
    => argument.Kind == JsKind.Null && parameter is not null && StatedArray(parameter) ? parameter.Declared!.Decided : argument;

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
      candidates.InsertRange(candidates.IndexOf(original), made.Values);
      // A function a caller outside the file may call stays as it is beside the copies of its calls in the file (#2839, #2849).
      if (!kept(original))
        candidates.Remove(original);
      foreach (var (callee, (_, copy)) in group)
        redirects[callee] = made[copy];
    }

    return redirects;
  }

  /// <summary>
  /// A function as the IR writes it in its module, with the module's types and constants, under one name and one visibility
  /// whatever its own: two copies of one signature whose bodies differ - an Array's <c>Array.isArray</c> and a typed array's - are
  /// two functions, two whose bodies agree are one.
  /// </summary>
  internal static byte[] Lowered(IrModule module, IrFunction function)
    => IrModuleFormat.Write(IrGenerics.Rename(module with { Functions = [function with { IsPublic = false }] }, new Dictionary<string, string> { [function.Name] = "twin" }));

  /// <summary>The module with each copy named as an instantiation, after the types of its parameters: <c>middle&lt;i32[]&gt;</c>.</summary>
  /// <param name="module">The module.</param>
  /// <param name="copies">The names of the copies.</param>
  /// <param name="guards">The int32 copy and the guard of each function that has them, by its name (#3410).</param>
  /// <returns>The module renamed.</returns>
  internal static IrModule Named(IrModule module, IEnumerable<string> copies, IReadOnlyDictionary<string, (string Copy, string Guard)> guards) {
    var names = new Dictionary<string, string>();
    var copied = copies.Distinct().ToList();
    // A copy that came out as the function it copies, or as another copy, of one signature and one body, is that function: its
    // calls call the other and it goes (#2849). The function a caller outside the file calls stays.
    var twins = new HashSet<string>();
    foreach (var copy in copied) {
      var function = module.Functions.First(candidate => candidate.Name == copy);
      if (module.Functions.Where(other => other != function && !twins.Contains(other.Name) && IrGenerics.SourceName(other.Name) == IrGenerics.SourceName(copy))
          .OrderBy(other => copied.Contains(other.Name)).FirstOrDefault(other => other.ReturnType == function.ReturnType
            && other.Parameters.Select(parameter => parameter.Type).SequenceEqual(function.Parameters.Select(parameter => parameter.Type)) && Lowered(module, other).SequenceEqual(Lowered(module, function))) is { } twin) {
        twins.Add(copy);
        names[copy] = twin.Name;
      }
    }

    // The int32 copy and the guard of a copy that goes are those of the function it is: each would be a second one of its signature (#3410).
    foreach (var twin in twins.ToList())
      if (guards.TryGetValue(twin, out var own) && guards.TryGetValue(names[twin], out var kept)) {
        twins.UnionWith([own.Copy, own.Guard]);
        (names[own.Copy], names[own.Guard]) = kept;
      }

    foreach (var twin in twins)
      while (twins.Contains(names[twin]))
        names[twin] = names[names[twin]];

    if (twins.Count > 0)
      module = IrGenerics.Rename(module with { Functions = [.. module.Functions.Where(function => !twins.Contains(function.Name))] }, names);

    var taken = module.Functions.Select(function => function.Name).ToHashSet();
    foreach (var copy in copied.Where(copy => !twins.Contains(copy))) {
      var function = module.Functions.First(candidate => candidate.Name == copy);
      var name = IrGenerics.Mangle(IrGenerics.SourceName(copy), function.Parameters.Select(parameter => parameter.Type));
      if (taken.Add(name))
        names[copy] = name;
    }

    return names.Count == twins.Count ? module : IrGenerics.Rename(module, names.Where(entry => !twins.Contains(entry.Key)).ToDictionary());
  }

}
