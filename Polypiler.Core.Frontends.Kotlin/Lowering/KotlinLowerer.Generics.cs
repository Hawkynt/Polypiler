using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Generic functions

  /// <summary>The generic functions of the file, by name: a call specializes one for its type arguments.</summary>
  private readonly Dictionary<string, List<KFunction>> _generics = new(StringComparer.Ordinal);

  /// <summary>The specializations made so far, by the declaration and the names of the type arguments.</summary>
  private readonly Dictionary<(KFunction Function, string Arguments), Signature> _specialized = [];

  /// <summary>The types the type parameters of the specialization being lowered stand for; empty outside one.</summary>
  private Dictionary<string, IrType> _typeArguments = new(StringComparer.Ordinal);

  /// <summary>
  /// A generic function of the file, <c>fun &lt;T&gt; f(x: T): T</c>: kept as it is written, as each
  /// call specializes it (<see cref="GenericCall"/>). One of a class or an object, a generic extension
  /// and one with a vararg parameter are refused.
  /// </summary>
  private void DeclareGeneric(KFunction function, Container container, bool instance) {
    if (instance || !ReferenceEquals(container, this._file))
      throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' of '{container.Name}' is outside the imported subset; a generic function of the file is in it");

    if (function.Receiver is not null)
      throw Refuse(KotlinFrontend.Type, function, $"the generic extension function '{function.Name}' is outside the imported subset");

    if (function.Parameters.Any(parameter => parameter.Vararg))
      throw Refuse(KotlinFrontend.Type, function, $"the vararg parameter of the generic function '{function.Name}' is outside the imported subset");

    if (function.TypeParameters.Distinct(StringComparer.Ordinal).Count() != function.TypeParameters.Count)
      throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' names a type parameter twice");

    if (!this._generics.TryGetValue(function.Name, out var templates))
      this._generics[function.Name] = templates = [];

    if (templates.Count > 0 || container.Functions.ContainsKey(function.Name))
      throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' has an overload, which is outside the imported subset");

    templates.Add(function);
  }

  /// <summary>
  /// A call of a generic function: its type arguments as written, <c>f&lt;Int&gt;(x)</c>, or inferred
  /// from the types of the arguments, then the specialization for them - made once, its type
  /// parameters standing for those types, and lowered there and then - called as any function.
  /// </summary>
  private IrExpr GenericCall(KFunction function, KCall call) {
    var arguments = this.TypeArguments(function, call);
    var key = string.Join(",", arguments.Select(type => type.ToString()));
    if (!this._specialized.TryGetValue((function, key), out var signature))
      signature = this.Specialize(function, arguments, key);

    return this.UserCall(function.Name, [signature], call, null);
  }

  /// <summary>The types the type parameters of a generic function stand for in a call, in their order.</summary>
  private List<IrType> TypeArguments(KFunction function, KCall call) {
    var names = function.TypeParameters;
    if (call.TypeArguments.Count > 0)
      return call.TypeArguments.Count != names.Count
        ? throw Refuse(KotlinFrontend.Function, call, $"'{function.Name}' takes {names.Count} type arguments, not {call.TypeArguments.Count}")
        : [.. call.TypeArguments.Select(this.TypeOf)];

    var bound = new Dictionary<string, IrType>(StringComparer.Ordinal);
    var parameters = function.Parameters;
    for (var position = 0; position < call.Arguments.Count; ++position) {
      var argument = call.Arguments[position];
      var index = argument is KNamedArgument named ? Enumerable.Range(0, parameters.Count).FirstOrDefault(candidate => parameters[candidate].Name == named.Name, -1) : position;
      var value = argument is KNamedArgument { Value: var inner } ? inner : argument;
      // A lambda is typed by its parameter, which is what is being inferred: it takes the types the others give.
      if (index < 0 || index >= parameters.Count || value is KLambda || this.TypeOfArgument(value) is not { } type)
        continue;

      this.Unify(parameters[index].Type!, type, names, bound, $"the call of '{function.Name}'", value);
    }

    var missing = names.FirstOrDefault(name => !bound.ContainsKey(name));
    return missing is not null
      ? throw Refuse(KotlinFrontend.Type, call, $"the type argument '{missing}' of the call of '{function.Name}' is not inferred from its arguments; give it as f<…>(…)")
      : [.. names.Select(name => bound[name])];
  }

  /// <summary>The type of an argument, lowered aside and forgotten; <see langword="null"/> where it cannot be lowered alone.</summary>
  private IrType? TypeOfArgument(KExpression argument) {
    try {
      return this.Probe(() => this.Expression(argument, null).Type);
    } catch (KotlinRefusal) {
      return null;
    }
  }

  /// <summary>
  /// Binds the type parameters a parameter's type mentions to what the argument's type has in their
  /// place: <c>T</c> the whole type, <c>T?</c> the value of an optional, <c>List&lt;T&gt;</c> the
  /// element, <c>G&lt;T&gt;</c> of a generic class of the file the type argument of the instantiation.
  /// Two arguments that bind one parameter to different types are refused, where Kotlin would take a
  /// common supertype.
  /// </summary>
  private void Unify(KTypeRef parameter, IrType argument, IReadOnlyList<string> names, Dictionary<string, IrType> bound, string call, KNode at) {
    if (parameter.Arguments.Count == 0 && !parameter.IsFunction && names.Contains(parameter.Name)) {
      var type = parameter.Nullable && argument.IsOptional ? argument.Underlying! : argument;
      if (bound.TryGetValue(parameter.Name, out var earlier) && earlier != type)
        throw Refuse(KotlinFrontend.Type, at, $"the type argument '{parameter.Name}' of {call} is both {earlier} and {type}, whose common supertype is outside the imported subset");

      bound[parameter.Name] = type;
      return;
    }

    if (parameter is { Name: "List" or "MutableList", Arguments: [var element] } && argument.IsList && argument.Element is { } inner) {
      this.Unify(element, inner, names, bound, call, at);
      return;
    }

    if (this.ContainerOf(argument) is { GenericName: { } generic, Reference: { } reference } && parameter.Name == generic && parameter.Arguments.Count == reference.Arguments.Count)
      for (var index = 0; index < parameter.Arguments.Count; ++index)
        this.Unify(parameter.Arguments[index], this.TypeOf(reference.Arguments[index]), names, bound, call, at);
  }

  /// <summary>
  /// The specialization of a generic function for its type arguments: a function of the file named
  /// after them, its signature and body lowered with each type parameter standing for its argument.
  /// It is registered before its body is lowered, so a call of itself in it calls it. Inside a probe,
  /// whose helpers go when it ends, only its signature is made, and the call after the probe makes it.
  /// </summary>
  private Signature Specialize(KFunction function, IReadOnlyList<IrType> arguments, string key) {
    var outer = this._typeArguments;
    this._typeArguments = new Dictionary<string, IrType>(StringComparer.Ordinal);
    for (var index = 0; index < arguments.Count; ++index)
      this._typeArguments[function.TypeParameters[index]] = arguments[index];

    var container = this._container;
    this._container = this._file;
    try {
      var parameters = function.Parameters.Select(this.ParameterType).ToList();
      var result = this.ResultOf(function);
      var stem = function.Name + "_" + string.Join("_", arguments.Select(type => type.ToString()));
      var irName = this._probing > 0 ? stem : this.TakeName(stem);
      var signature = new Signature(function.Name, irName, parameters, [.. function.Parameters.Select(parameter => parameter.Default)], result ?? IrType.Void, !function.Modifiers.Contains("private"), function) {
        Owner = this._file, Infer = result is null ? this.Inferred : null
      };
      if (function.Body is null && function.Expression is null)
        throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' has no body");

      if (this._probing > 0) {
        this.Aside(() => _ = signature.Result);
        return signature;
      }

      this._specialized[(function, key)] = signature;

      // The result is inferred and the body lowered while the type parameters stand for the arguments.
      this.Aside(() => {
        _ = signature.Result;
        this._lowered.Add(this.LowerFunction(signature));
      });
      return signature;
    } finally {
      this._typeArguments = outer;
      this._container = container;
    }
  }

  #endregion

}
