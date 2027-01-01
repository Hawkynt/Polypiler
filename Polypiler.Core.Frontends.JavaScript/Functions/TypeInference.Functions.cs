using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// The types of function values (#1326). A nested function - an arrow, a function expression, a
/// function declaration inside a function - is a function of its own whose parameters take what the
/// calls through its values pass, as the parameters of a function of the file take what its calls
/// pass; the functions a value may be share one signature (<see cref="FunctionShape"/>): a
/// parameter of a nested function is a double unless the program proves an integer (#1137). The
/// JSDoc of a nested function declaration decides the elements of an array only where nothing else does (#2916).
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>Makes the candidate of a nested function, with the variables of the functions around it, and binds its body.</summary>
  private Candidate Nest(FunctionModel parent, IFunction function, string name, IReadOnlyDictionary<string, Variable> scope) {
    var candidate = new Candidate(name, (Node)function, function) {
      Parent = parent, Scope = scope, ArrayHints = function is FunctionDeclaration declaration ? Binder.DocumentationOf(source, declaration) : null
    };
    this.ModelOf(candidate);
    return candidate;
  }

  /// <summary>The value a <c>return</c> yields - the concise body of an arrow is one - or <see langword="null"/> for none.</summary>
  private static Node? Returned(Flow flow) => flow.Node is ReturnStatement result ? result.Argument : flow.Node;

  /// <summary>
  /// Lets the arguments of a call of a function value reach the parameters of every function the value may be; says whether a type changed.
  /// An argument is the array the parameter is: one a parameter holds as a list is that list where it is made (#2453).
  /// </summary>
  private bool Invoke(FunctionModel model, CallExpression call) {
    if (this.Of(call.Callee) is not { Kind: JsKind.Function } callee)
      return false;

    var changed = false;
    for (var index = 0; index < call.Arguments.Count; ++index)
      changed |= callee.Callable!.Pass(index, this.Of(call.Arguments[index]));

    foreach (var member in callee.Callable!.Members.ToList()) {
      var parameters = this.ModelOf(member).Parameters;
      for (var index = 0; index < call.Arguments.Count && index < parameters.Count; ++index)
        if (parameters[index] is { Declared: null } parameter)
          changed |= this.Pass(parameter, this.Of(call.Arguments[index]), call.Arguments[index]) | this.Alias(model, call.Arguments[index], parameter.Type);
        else
          changed |= this.Stated(model, this.ModelOf(member), this.ModelOf(member), parameters[index], call.Arguments[index], direct: false);
    }

    return changed;
  }

  /// <summary>
  /// Gives the elements of an array that reaches a parameter of a nested function, and that no call and no store decides - the
  /// <c>[]</c> of <c>evalEvenStrategy(Echall, [], …)</c> - the type the JSDoc of the function states (#2916): every call of a nested
  /// function is known, so what one passes comes before what the comment says. The functions of one shape share a signature, so each
  /// takes them. Says whether a type changed.
  /// </summary>
  private bool FillFromHints() {
    var changed = false;
    foreach (var candidate in this.Valued().Where(candidate => candidate.ArrayHints is not null).ToList()) {
      var parameters = this.ModelOf(candidate).Parameters;
      for (var index = 0; index < parameters.Count; ++index)
        if (JsDoc.ParameterType(candidate.ArrayHints, parameters[index].Name, this.Named).Type is { Kind: JsKind.Array } hint)
          foreach (var parameter in candidate.Shape.Members.Select(member => this.ModelOf(member).Parameters.ElementAtOrDefault(index)).OfType<Variable>().Where(parameter => parameter.Declared is null)) {
            // What the function stores into the array is what it holds, before what the comment says.
            var entry = Filled(Filled(parameter.Entry, parameter.Type), hint);
            var type = Filled(parameter.Type, hint);
            if (entry == parameter.Entry && type == parameter.Type)
              continue;

            parameter.Entry = entry;
            parameter.Type = type;
            changed = true;
          }
    }

    if (changed)
      this._known.Clear();

    return changed;
  }

  /// <summary>An Array or a list whose elements nothing decided, at any depth of arrays of arrays, with those of another array type; any other type as it is.</summary>
  private static JsType Filled(JsType type, JsType from) {
    if (type is not { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { } element } || from is not { Kind: JsKind.Array, Element: { } given })
      return type;

    // A stated 64-bit integer is a Number or a BigInt, which the comment leaves open (#1401).
    var filled = element.Kind == JsKind.Unknown ? IsStatedLong(given) ? element : Decided(given) : Filled(element, given);
    if (filled == element)
      return type;

    var array = type.IsGrowable ? JsType.ListOf(filled) : JsType.ArrayOf(filled, true);
    if (type.MayBeNull)
      array = array.OrNull();
    return type.MayBeUndefined ? array.OrUndefined() : array;
  }

  /// <summary>A stated type as the values it says: a stated array an Array of them, whose stated 64-bit integers stay open.</summary>
  private static JsType Decided(JsType stated)
    => stated is not { Kind: JsKind.Array, IsStated: true, Element: { } element } ? stated : JsType.ArrayOf(IsStatedLong(element) ? JsType.Unknown : Decided(element), true);

  /// <summary>The functions whose values have been made, each once.</summary>
  private IEnumerable<Candidate> Valued() => this._models.Keys.Where(candidate => candidate.HasShape);

  /// <summary>Infers the functions of one shape jointly: one result, and each parameter what any of them is called with.</summary>
  private bool UnifyShapes() {
    var changed = false;
    foreach (var shape in this.Valued().Select(candidate => candidate.Shape.Root).Distinct().ToList()) {
      var models = shape.Members.Select(this.ModelOf).ToList();
      if (models.Count < 2)
        continue;

      // A member that returns nothing, where another returns a value, returns undefined: the place a call through the shape
      // reaches holds that value or undefined, as a function that can end without its value does (#2999).
      var results = models.Select(model => model.Result).ToList();
      var valued = results.Exists(result => result.Kind is not (JsKind.Undefined or JsKind.Unknown));
      var result = results.Select(result => valued && result.Kind == JsKind.Undefined ? JsType.UndefinedValue : result).Aggregate(JsType.Join);
      // A member whose own result nothing has decided yet takes no undefined from the others: the type it gets later would conflict with it.
      foreach (var model in models.Where(model => model.Result != result && (result.Kind != JsKind.Undefined || model.Result.Kind != JsKind.Unknown))) {
        model.ResultEvidence ??= models.Select(other => other.ResultEvidence).FirstOrDefault(evidence => evidence is not null);
        model.Result = result;
        this._known.Clear();
        changed = true;
      }

      for (var index = 0; index < models.Min(model => model.Parameters.Count); ++index) {
        var parameters = models.Select(model => model.Parameters[index]).ToList();
        var entry = parameters.Select(parameter => parameter.Entry).Aggregate(JsType.Join);
        foreach (var parameter in parameters.Where(parameter => parameter.Declared is null && parameter.Entry != entry))
          changed |= this.Pass(parameter, entry, parameter.Declaration);
      }
    }

    return changed;
  }

  /// <summary>
  /// Once every type is decided, a function whose result nothing decided - it never ends but by throwing - returns nothing where another
  /// of its shape returns nothing (#2999).
  /// </summary>
  private void SettleShapes() {
    foreach (var shape in this.Valued().Select(candidate => candidate.Shape.Root).Distinct().ToList()) {
      var models = shape.Members.Select(this.ModelOf).ToList();
      if (models.Exists(model => model.Result.Kind == JsKind.Undefined))
        foreach (var model in models.Where(model => model.Result.Kind == JsKind.Unknown))
          model.Result = JsType.Undefined;
    }

    this._known.Clear();
  }

  /// <summary>
  /// Gives every shape the function type of its functions, once their types are final: the
  /// parameters as they are called, the result as it is returned - a shape a signature names first.
  /// </summary>
  /// <remarks>
  /// A signature is an IR type, which a record among its parameters or its result makes a struct: it is
  /// made once the shapes are named, after <see cref="Solve"/> (#1377).
  /// </remarks>
  public void Sign(List<FunctionModel> models) {
    var visiting = new HashSet<FunctionShape>(ReferenceEqualityComparer.Instance);
    foreach (var candidate in this.Valued().ToList())
      this.Sign(candidate.Shape.Root, visiting);

    this._known.Clear();
  }

  private void Sign(FunctionShape shape, HashSet<FunctionShape> visiting) {
    if (shape.Signature is not null || !visiting.Add(shape))
      return;

    var model = this.ModelOf(shape.Members[0]);
    foreach (var type in model.Parameters.Select(parameter => parameter.Entry).Append(model.Result))
      for (var part = type; part is not null; part = part.Element)
        if (part.Callable is { } named)
          this.Sign(named.Root, visiting);

    // A position the calls pass an argument at that the function has no parameter for is one it ignores (#1408).
    var parameters = model.Parameters.Select(parameter => parameter.Entry).Concat(shape.Arguments.Skip(model.Parameters.Count))
      .Select(entry => entry.Ir is { IsStorable: true } type ? type : IrType.F64).ToList();
    var result = model.ReturnType;
    shape.Signature = IrType.Function(new IrFunctionType(parameters, result.IsStorable || result == IrType.Void ? result : IrType.F64));
  }

}
