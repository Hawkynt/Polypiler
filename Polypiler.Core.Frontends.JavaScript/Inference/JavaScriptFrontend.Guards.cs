using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The int32 copies of functions whose JSDoc int32 parameters the calls widen to doubles (#3410, part of #778). A JSDoc type is a hint:
/// where a call of the file passes a whole double outside the int32, or any double, the parameter is a double and the whole body
/// computes in doubles. Such a function gets one copy, <c>f&lt;int32&gt;</c>, whose stated int32 parameters stay int32 and whose others
/// take what the calls pass, and a guard, <c>fGuarded</c>, that calls the copy where every widened argument is an integer the int32
/// holds and not -0, and the function itself otherwise. Every call of the module calls the guard; the function keeps its body and its
/// signature for a caller from outside. The value decides which runs, so JSDoc only says which copy is worth making. A copy is kept
/// only where it lowers to less - fewer conversions of doubles to integers, fewer powers of a double exponent - and never copied
/// again; its calls go through the guards of the functions they call.
/// <para>
/// The copy also reads the int32 fields of an object parameter as integers of [0, 2^15 - 1] where nothing writes them but the constructors
/// of their class (#3405): <c>p.n - p.k</c> of cross.js's FpVecByMatrix is then an int32, and so are <c>i * nk</c> and <c>row + j</c> of the
/// loops it bounds. The guard tests that each such field holds such an integer; a caller passes an object no other code runs on
/// while the copy runs, so the fields keep their values.
/// </para>
/// </summary>
public static partial class JavaScriptFrontend {

  /// <summary>The largest value a bounded field holds in an int32 copy (#3405): the product of two and a sum with a third stay int32.</summary>
  internal const int Bound = (1 << 15) - 1;

  /// <summary>
  /// The functions that get an int32 copy: of the module, no member, not nested and holding no nested function, not called from the
  /// module's initializer, every parameter stated, some stated int32 and widened by the calls to a double that is present, and none of
  /// those written.
  /// </summary>
  private static Dictionary<IFunction, IReadOnlySet<(int Parameter, string Key)>> Guards(TypeInference inference, List<FunctionModel> models, IReadOnlySet<IFunction> copied) {
    var initialized = inference.Initializers.Flows.Where(flow => flow.Kind == FlowKind.Argument).Select(flow => flow.Callee).ToHashSet();
    var guards = new Dictionary<IFunction, IReadOnlySet<(int Parameter, string Key)>>();
    var written = new Lazy<(IReadOnlySet<(ClassModel Owner, string? Key)> Stored, IReadOnlySet<ClassModel> Handed)>(() => (Stored(inference, models), Handed(models)));
    foreach (var model in models.Where(model => model.Candidate is { Class: null, IsNested: false, IsProperty: false } && model.Nested.Count == 0
        && !initialized.Contains(model.Candidate) && !copied.Contains(model.Candidate.Function) && !model.Candidate.Function.Async && !model.Candidate.Function.Generator
        && model.Parameters.TrueForAll(parameter => parameter.Declared is not null && parameter.Default is null))) {
      var bounded = Bounded(inference, model, written);
      if (bounded.Count > 0 || model.Parameters.Exists(parameter => Widened(model, parameter)))
        guards[model.Candidate.Function] = bounded;
    }

    return guards;
  }

  /// <summary>
  /// The fields something in the file stores, steps or deletes but a constructor of their class in the object it makes, each with the class
  /// of the object written; a store at a key a key loop takes writes any field of it, the key <see langword="null"/>.
  /// </summary>
  private static HashSet<(ClassModel Owner, string? Key)> Stored(TypeInference inference, List<FunctionModel> models) {
    var stored = new HashSet<(ClassModel, string?)>();
    foreach (var writer in models) {
      inference.Enter(writer);
      foreach (var flow in writer.Flows.Where(flow => flow.Kind is FlowKind.FieldStore or FlowKind.FieldStep or FlowKind.Delete or FlowKind.KeyedStore)) {
        var target = flow.Node switch {
          AssignmentExpression { Left: MemberExpression assigned } => assigned,
          UpdateExpression { Argument: MemberExpression stepped } => stepped,
          UnaryExpression { Argument: MemberExpression removed } => removed,
          _ => null
        };
        if (target is not null && inference.Of(target.Object).Class is { } owner && !(writer.Candidate.Member == MemberKind.Constructor && target.Object is ThisExpression))
          stored.Add((owner, Binder.DeletedKey(target)));
      }
    }

    return stored;
  }

  /// <summary>
  /// The classes whose constructor hands its object on - passes <c>this</c>, or calls a method of it: it may have the object read before
  /// it stores the fields, where JavaScript reads undefined.
  /// </summary>
  private static HashSet<ClassModel> Handed(List<FunctionModel> models)
    => [.. models.Where(maker => maker.Candidate is { Member: MemberKind.Constructor, Class: not null } && Hands(maker.Candidate.Function.Body)).Select(maker => maker.Candidate.Class!)];

  /// <summary>
  /// The int32 fields of the object parameters of a function that its copy reads bounded (#3405): fields JSDoc states int32, of a class
  /// of the file, no virtual property, that the function reads and never writes, of a parameter it never assigns, and that nothing in
  /// the file writes but a constructor of their class in the object it makes. A function that calls a function value gets none: it might
  /// run code that does.
  /// </summary>
  private static HashSet<(int Parameter, string Key)> Bounded(TypeInference inference, FunctionModel model, Lazy<(IReadOnlySet<(ClassModel Owner, string? Key)> Stored, IReadOnlySet<ClassModel> Handed)> written) {
    var bounded = new HashSet<(int Parameter, string Key)>();
    if (!model.Parameters.Exists(parameter => parameter.Declared is { Kind: JsKind.Object, Class: not null }) || model.Flows.Exists(flow => flow.Kind == FlowKind.Invoke))
      return bounded;

    var (stored, handed) = written.Value;
    inference.Enter(model);
    foreach (var read in Descendants(model.Candidate.Function.Body).OfType<MemberExpression>()) {
      if (read is not { Computed: false, Object: Identifier held, Property: Identifier { Name: var key } } || model.Bindings.GetValueOrDefault(held) is not Variable { IsParameter: true } parameter
          || parameter.Declared is not { Kind: JsKind.Object, Class: { } owner } || owner.Field(key) is not { IsVirtual: false } field
          || field.Variable.Type is not { Kind: JsKind.Number, IsAbsent: false } type || type.Ir != IrType.I32
          || stored.Any(entry => (entry.Key is null || entry.Key == key) && (entry.Owner.Lineage.Contains(owner) || owner.Lineage.Contains(entry.Owner)))
          || handed.Any(made => made.Lineage.Contains(owner) || owner.Lineage.Contains(made))
          || model.Flows.Exists(flow => flow.Target == parameter && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step))
        continue;

      bounded.Add((model.Parameters.IndexOf(parameter), key));
    }

    return bounded;
  }

  /// <summary>Whether a constructor hands its object on: <c>this</c> anywhere but as the object of a member it reads or stores, or as the receiver of a call.</summary>
  private static bool Hands(Node body) {
    var nodes = Descendants(body).ToList();
    var members = nodes.OfType<MemberExpression>().Where(member => member.Object is ThisExpression).ToList();
    var called = nodes.OfType<CallExpression>().Select(call => call.Callee).OfType<MemberExpression>().Where(callee => callee.Object is ThisExpression).ToHashSet();
    var held = members.Where(member => !called.Contains(member)).Select(member => member.Object).ToHashSet();
    return nodes.OfType<ThisExpression>().Any(self => !held.Contains(self));
  }

  /// <summary>Every node below a node, the nested functions' included.</summary>
  private static IEnumerable<Node> Descendants(Node node) {
    foreach (var child in node.ChildNodes) {
      yield return child;
      foreach (var below in Descendants(child))
        yield return below;
    }
  }

  /// <summary>Whether JSDoc states a parameter int32 that the calls widen to a present double, and the function never writes it.</summary>
  private static bool Widened(FunctionModel model, Variable parameter)
    => TypeInference.IsStatedInt32(parameter)
      && parameter.Entry is { Kind: JsKind.Number, IsAbsent: false, MayBeNull: false, Enum: null } entry && entry.Ir == IrType.F64
      && !model.Flows.Exists(flow => flow.Target == parameter && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step);

  /// <summary>Adds the int32 copy of every guarded function after it: <c>f&lt;int32&gt;</c>, which no call of the file names.</summary>
  private static Dictionary<Candidate, Candidate> GuardedCopies(List<Candidate> candidates, IReadOnlyDictionary<IFunction, IReadOnlySet<(int Parameter, string Key)>> guarded) {
    var copies = new Dictionary<Candidate, Candidate>();
    foreach (var original in candidates.Where(candidate => guarded.ContainsKey(candidate.Function) && candidate is { Class: null, IsNested: false }).ToList()) {
      var copy = new Candidate($"{original.Name}<int32>", original.Anchor, original.Function) {
        Documentation = original.Documentation, Problem = original.Problem, BoundKey = original.BoundKey, Bounded = guarded[original.Function]
      };
      candidates.Insert(candidates.IndexOf(original) + 1, copy);
      copies[copy] = original;
    }

    return copies;
  }

  /// <summary>
  /// The name of a function's guard, <c>fGuarded</c>, or of a copy that only reads fields bounded, <c>fBounded</c>, numbered where the
  /// file has that text in any case. It is no name of an instance, <c>f&lt;…&gt;</c>, which a target with overloads writes as <c>f</c>:
  /// both have the signature of <c>f</c>. Those of a copy by kind, <c>f&lt;1&gt;</c>, are the instances <c>fGuarded&lt;1&gt;</c> and
  /// <c>fBounded&lt;1&gt;</c>, which every target has a name for.
  /// </summary>
  private static string GuardName(string function, string suffix, string source) {
    var own = IrGenerics.SourceName(function);
    var name = $"{own}{suffix}";
    for (var number = 2; source.Contains(name, StringComparison.OrdinalIgnoreCase); ++number)
      name = $"{own}{suffix}{number}";

    return name + function[own.Length..];
  }

  /// <summary>
  /// Whether the copy's parameters and result mean what the function's do but for the numbers: an <c>Array</c> and a typed array of one
  /// element type are one type of the IR, and a value that reaches the function as a function value reaches no copy. A parameter of the copy may be
  /// null or undefined where the function's is not: the copy takes all the function does (#3405).
  /// </summary>
  private static bool Alike(FunctionModel original, FunctionModel copy)
    => original.Parameters.Zip(copy.Parameters).All(pair => (pair.Second.Entry.MayBeNull || !pair.First.Entry.MayBeNull)
      && (pair.Second.Entry.MayBeUndefined || !pair.First.Entry.MayBeUndefined) && Alike(pair.First.Entry.Present, pair.Second.Entry.Present)) && Alike(original.Result, copy.Result);

  /// <summary>Whether two types hold the same values, of any number type.</summary>
  private static bool Alike(JsType original, JsType copy)
    => original.Kind == copy.Kind && original.MayBeNull == copy.MayBeNull && original.MayBeUndefined == copy.MayBeUndefined
      && original.IsPlain == copy.IsPlain && original.IsStated == copy.IsStated && original.IsGrowable == copy.IsGrowable && original.IsView == copy.IsView
      && (original.Element is null || copy.Element is null ? original.Element == copy.Element : Alike(original.Element, copy.Element));

  /// <summary>
  /// The copy and its guard where the copy lowers to less and takes the same parameters but for the widened ones, which it takes as
  /// int32; <see langword="null"/> where it does not, and then neither is made. A copy of no widened parameter has the function's
  /// signature and is named <paramref name="bounding"/>.
  /// </summary>
  private static (IrFunction Copy, IrFunction Guard)? Guarded(IrFunction original, IrFunction copy, string name, string bounding) {
    if (copy.Parameters.Count != original.Parameters.Count || !Returnable(copy.ReturnType, original.ReturnType) || Cost(copy) >= Cost(original))
      return null;

    var widened = new List<int>();
    for (var index = 0; index < original.Parameters.Count; ++index)
      if (copy.Parameters[index].Type == IrType.I32 && original.Parameters[index].Type == IrType.F64)
        widened.Add(index);
      else if (copy.Parameters[index].Type != original.Parameters[index].Type)
        return null;

    // The fields the copy reads bounded, as it loads them, by parameter: each is tested where the parameter holds an object.
    var bounded = IrTree.Nodes(copy.Body).OfType<IrConvert>()
      .Select(convert => convert is { Type: var narrow, Operand: IrFieldLoad { Target: IrLocalRef { Local: var held } } load } && narrow == IrType.U16 && copy.Parameters.Contains(held) ? load : null)
      .OfType<IrFieldLoad>().Distinct().ToList();
    if (widened.Count == 0 && bounded.Count == 0)
      return null;

    if (widened.Count == 0)
      copy = copy with { Name = bounding };

    var parameters = original.Parameters.Select(parameter => new IrLocal(parameter.Name, parameter.Type)).ToList();
    var arguments = parameters.Select((parameter, index) => widened.Contains(index)
      ? new IrConvert(IrType.I32, new IrLocalRef(parameter), IrConversion.Saturate) : (IrExpr)new IrLocalRef(parameter)).ToList();
    IrExpr called = new IrCall(copy.Name, copy.ReturnType, arguments);
    if (copy.ReturnType != original.ReturnType && original.ReturnType != IrType.Void)
      called = new IrConvert(original.ReturnType, called, IrConversion.Wrap);

    IrExpr itself = new IrCall(original.Name, original.ReturnType, [.. parameters.Select(parameter => new IrLocalRef(parameter))]);
    var condition = widened.Select(index => Int32(parameters[index]))
      .Concat(bounded.GroupBy(load => ((IrLocalRef)load.Target).Local).Select(group => Within(group.Key, group)))
      .Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right));
    IrBlock Returning(IrExpr call) => original.ReturnType == IrType.Void ? new([new IrExprStmt(call), new IrReturn(null)]) : new([new IrReturn(call)]);
    var guard = new IrFunction(name, false, original.ReturnType, parameters, [], new([new IrIf(condition, Returning(called), null), .. Returning(itself).Statements])) {
      SpecialisedFrom = original.Name
    };
    return (copy with { SpecialisedFrom = original.Name }, guard);
  }

  /// <summary>Every call of a function of the module that has a guard calls the guard instead, but the guard's own call (#3410).</summary>
  private static IReadOnlyList<IrFunction> ThroughGuards(IReadOnlyList<IrFunction> functions, Dictionary<string, string> guards)
    => guards.Count == 0 ? functions : [.. functions.Select(function => guards.ContainsValue(function.Name) ? function
      : IrGenerics.Redirect(function, guards))];

  /// <summary>Whether the copy's result is the original's, or an integer the original's double holds exactly.</summary>
  private static bool Returnable(IrType copy, IrType original)
    => copy == original || original == IrType.F64 && copy.IsInteger && copy.Bits <= 32;

  /// <summary>
  /// Whether a double is an integer the int32 holds and not -0: it is the int32 it saturates to made a double again, which a NaN and a
  /// fraction are not, and its sign is clear where it is 0. The test has no effect and cannot trap.
  /// </summary>
  private static IrExpr Int32(IrLocal parameter) {
    var value = new IrLocalRef(parameter);
    var integer = new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.F64, new IrConvert(IrType.I32, value, IrConversion.Saturate), IrConversion.Wrap), value);
    var zero = new IrBinary(IrBinaryOp.NotEqual, value, new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 0.0)));
    return new IrBinary(IrBinaryOp.LogicalAnd, integer, new IrBinary(IrBinaryOp.LogicalOr, zero, new IrUnary(IrUnaryOp.LogicalNot, new IrIntrinsic(IrIntrinsicOp.IsNegative, IrType.Bool, [value]))));
  }

  /// <summary>
  /// Whether an object parameter holds an object whose bounded fields hold integers of [0, <see cref="Bound"/>]: a field of an object
  /// of a class of the file is read without an effect, after the test that the parameter holds one (#3405).
  /// </summary>
  private static IrExpr Within(IrLocal parameter, IEnumerable<IrFieldLoad> loads)
    => loads.Select(load => (IrExpr)new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.GreaterOrEqual, load, new IrConst(IrType.I32, 0)), new IrBinary(IrBinaryOp.LessOrEqual, load, new IrConst(IrType.I32, Bound))))
      .Prepend(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(new IrLocalRef(parameter))))
      .Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right));

  /// <summary>
  /// What a function costs that an int32 copy may save: each conversion of a double to an integer, each ToInt32 or ToUint32 of a double,
  /// and each power whose exponent is a double, not an integer made one.
  /// </summary>
  private static int Cost(IrFunction function)
    => IrTree.Nodes(function.Body).Count(node => node switch {
      IrConvert { Type.IsInteger: true, Operand.Type.IsFloat: true } => true,
      IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 } => true,
      IrIntrinsic { Op: IrIntrinsicOp.PowEcma or IrIntrinsicOp.Pow, Arguments: [_, var exponent] } => exponent is not IrConvert { Operand.Type.IsInteger: true },
      _ => false
    });

}
