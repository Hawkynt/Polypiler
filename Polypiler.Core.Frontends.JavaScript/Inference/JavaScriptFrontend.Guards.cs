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
/// computes in doubles. Such a function gets one copy, <c>fInt32</c>, whose stated int32 parameters stay int32 and whose others
/// take what the calls pass, and a guard, <c>fGuarded</c>, that calls the copy where every widened argument is an integer the int32
/// holds and not -0, and the function itself otherwise. Every call of the module calls the guard; the function keeps its body and its
/// signature for a caller from outside. The value decides which runs, so JSDoc only says which copy is worth making. A copy is kept
/// only where it lowers to less - fewer conversions of doubles to integers, fewer powers of a double exponent - and never copied
/// again; its calls go through the guards of the functions they call.
/// </summary>
public static partial class JavaScriptFrontend {

  /// <summary>
  /// The functions that get an int32 copy: of the module, no member, not nested and holding no nested function, not called from the
  /// module's initializer, every parameter stated, some stated int32 and widened by the calls to a double that is present, and none of
  /// those written.
  /// </summary>
  private static HashSet<IFunction> Guards(TypeInference inference, List<FunctionModel> models, IReadOnlySet<IFunction> copied) {
    var initialized = inference.Initializers.Flows.Where(flow => flow.Kind == FlowKind.Argument).Select(flow => flow.Callee).ToHashSet();
    return [.. models
      .Where(model => model.Candidate is { Class: null, IsNested: false, IsProperty: false } && model.Nested.Count == 0
        && !initialized.Contains(model.Candidate) && !copied.Contains(model.Candidate.Function) && !model.Candidate.Function.Async && !model.Candidate.Function.Generator
        && model.Parameters.TrueForAll(parameter => parameter.Declared is not null && parameter.Default is null)
        && model.Parameters.Exists(parameter => Widened(model, parameter)))
      .Select(model => model.Candidate.Function)];
  }

  /// <summary>Whether JSDoc states a parameter int32 that the calls widen to a present double, and the function never writes it.</summary>
  private static bool Widened(FunctionModel model, Variable parameter)
    => TypeInference.IsStatedInt32(parameter)
      && parameter.Entry is { Kind: JsKind.Number, IsAbsent: false, MayBeNull: false, Enum: null } entry && entry.Ir == IrType.F64
      && !model.Flows.Exists(flow => flow.Target == parameter && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step);

  /// <summary>Adds the int32 copy of every guarded function after it: <c>f&lt;int32&gt;</c> until it is kept (<see cref="Guarded"/>), which no call of the file names.</summary>
  private static Dictionary<Candidate, Candidate> GuardedCopies(List<Candidate> candidates, IReadOnlySet<IFunction> guarded) {
    var copies = new Dictionary<Candidate, Candidate>();
    foreach (var original in candidates.Where(candidate => guarded.Contains(candidate.Function) && candidate is { Class: null, IsNested: false }).ToList()) {
      var copy = new Candidate($"{original.Name}<int32>", original.Anchor, original.Function) {
        Documentation = original.Documentation, Problem = original.Problem, BoundKey = original.BoundKey
      };
      candidates.Insert(candidates.IndexOf(original) + 1, copy);
      copies[copy] = original;
    }

    return copies;
  }

  /// <summary>
  /// The name of a function's guard, <c>fGuarded</c>, or of its copy, <c>fInt32</c>, numbered where the file has that text in any case.
  /// It is no name of an instance, <c>f&lt;…&gt;</c>, which a target may write as <c>f</c>: the guard has the signature of <c>f</c>, and
  /// JavaScript has no overloads to tell the copy from the function.
  /// </summary>
  private static string GuardName(string function, string suffix, string source) {
    var name = $"{function}{suffix}";
    for (var number = 2; source.Contains(name, StringComparison.OrdinalIgnoreCase); ++number)
      name = $"{function}{suffix}{number}";

    return name;
  }

  /// <summary>
  /// Whether the copy's parameters and result mean what the function's do but for the numbers: an <c>Array</c> and a typed array of one
  /// element type are one type of the IR, and a value that reaches the function as a function value reaches no copy.
  /// </summary>
  private static bool Alike(FunctionModel original, FunctionModel copy)
    => original.Parameters.Zip(copy.Parameters).All(pair => Alike(pair.First.Entry, pair.Second.Entry)) && Alike(original.Result, copy.Result);

  /// <summary>Whether two types hold the same values, of any number type.</summary>
  private static bool Alike(JsType original, JsType copy)
    => original.Kind == copy.Kind && original.MayBeNull == copy.MayBeNull && original.MayBeUndefined == copy.MayBeUndefined
      && original.IsPlain == copy.IsPlain && original.IsStated == copy.IsStated && original.IsGrowable == copy.IsGrowable && original.IsView == copy.IsView
      && (original.Element is null || copy.Element is null ? original.Element == copy.Element : Alike(original.Element, copy.Element));

  /// <summary>
  /// The copy and its guard where the copy lowers to less and takes the same parameters but for the widened ones, which it takes as
  /// int32; <see langword="null"/> where it does not, and then neither is made. The copy is named <paramref name="copied"/>.
  /// </summary>
  private static (IrFunction Copy, IrFunction Guard)? Guarded(IrFunction original, IrFunction copy, string name, string copied) {
    if (copy.Parameters.Count != original.Parameters.Count || !Returnable(copy.ReturnType, original.ReturnType) || Cost(copy) >= Cost(original))
      return null;

    var widened = new List<int>();
    for (var index = 0; index < original.Parameters.Count; ++index)
      if (copy.Parameters[index].Type == IrType.I32 && original.Parameters[index].Type == IrType.F64)
        widened.Add(index);
      else if (copy.Parameters[index].Type != original.Parameters[index].Type)
        return null;

    if (widened.Count == 0)
      return null;

    var parameters = original.Parameters.Select(parameter => new IrLocal(parameter.Name, parameter.Type)).ToList();
    var arguments = parameters.Select((parameter, index) => widened.Contains(index)
      ? new IrConvert(IrType.I32, new IrLocalRef(parameter), IrConversion.Saturate) : (IrExpr)new IrLocalRef(parameter)).ToList();
    IrExpr called = new IrCall(copied, copy.ReturnType, arguments);
    if (copy.ReturnType != original.ReturnType && original.ReturnType != IrType.Void)
      called = new IrConvert(original.ReturnType, called, IrConversion.Wrap);

    IrExpr itself = new IrCall(original.Name, original.ReturnType, [.. parameters.Select(parameter => new IrLocalRef(parameter))]);
    var condition = widened.Select(index => Int32(parameters[index])).Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right));
    IrBlock Returning(IrExpr call) => original.ReturnType == IrType.Void ? new([new IrExprStmt(call), new IrReturn(null)]) : new([new IrReturn(call)]);
    var guard = new IrFunction(name, false, original.ReturnType, parameters, [], new([new IrIf(condition, Returning(called), null), .. Returning(itself).Statements])) {
      SpecialisedFrom = original.Name
    };
    return (copy with { Name = copied, SpecialisedFrom = original.Name }, guard);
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
