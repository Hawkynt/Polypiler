using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Generic functions

  /// <summary>The specializations made so far, by the declaration and the names of the type arguments.</summary>
  private readonly Dictionary<(KFunction Function, string Arguments), Signature> _specialized = [];

  /// <summary>The types the type parameters of the specialization being lowered stand for; empty outside one.</summary>
  private Dictionary<string, IrType> _typeArguments = new(StringComparer.Ordinal);

  /// <summary>
  /// A generic function, <c>fun &lt;T&gt; f(x: T): T</c>, of the file, an object, a companion or a class
  /// (#2565): kept as it is written, as each call specializes it (<see cref="GenericCall"/>). One of an
  /// interface or an enum class, an open, abstract or overriding one, a generic extension and one with a
  /// vararg parameter are refused.
  /// </summary>
  private void DeclareGeneric(KFunction function, Container container, bool instance) {
    if (container.Interface is not null || container.Enum is not null)
      throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' of the {(container.Interface is not null ? "interface" : "enum class")} '{container.Name}' is outside the imported subset");

    if (function.Modifiers.FirstOrDefault(modifier => modifier is "open" or "abstract" or "override") is { } modifier)
      throw Refuse(KotlinFrontend.Type, function, $"the {modifier} generic function '{function.Name}' is outside the imported subset; a generic function is specialized where it is called, never overridden");

    if (function.Receiver is not null)
      throw Refuse(KotlinFrontend.Type, function, $"the generic extension function '{function.Name}' is outside the imported subset");

    if (function.Parameters.Any(parameter => parameter.Vararg))
      throw Refuse(KotlinFrontend.Type, function, $"the vararg parameter of the generic function '{function.Name}' is outside the imported subset");

    if (function.TypeParameters.Distinct(StringComparer.Ordinal).Count() != function.TypeParameters.Count)
      throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' names a type parameter twice");

    if (container.Generics.ContainsKey(function.Name) || container.Functions.ContainsKey(function.Name) || container.Methods.ContainsKey(function.Name))
      throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' has an overload, which is outside the imported subset");

    container.Generics[function.Name] = (function, instance);
  }

  /// <summary>
  /// A call of a generic function: its type arguments as written, <c>f&lt;Int&gt;(x)</c>, or inferred
  /// from the types of the arguments, then the specialization for them - made once, its type
  /// parameters standing for those types, and lowered there and then - called as any function, or as
  /// a method of <paramref name="owner"/> on <paramref name="self"/> where it is one of its instances.
  /// </summary>
  private IrExpr GenericCall(KFunction function, KCall call, Container owner, IrExpr? self) {
    // A trailing lambda is the argument of the last parameter, of a member's call as of a function's.
    if (call.Trailing is { } trailing)
      call = call with { Arguments = [.. call.Arguments, trailing], Trailing = null };

    var arguments = this.TypeArguments(function, call);
    var key = string.Join(",", arguments.Select(type => type.ToString()));
    if (!this._specialized.TryGetValue((function, key), out var signature))
      signature = this.Specialize(function, arguments, key, owner);

    return this.UserCall(function.Name, [signature], call, self);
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
    var given = new List<(int Index, KExpression Value)>();
    for (var position = 0; position < call.Arguments.Count; ++position) {
      var argument = call.Arguments[position];
      var index = argument is KNamedArgument named ? Enumerable.Range(0, parameters.Count).FirstOrDefault(candidate => parameters[candidate].Name == named.Name, -1) : position;
      if (index >= 0 && index < parameters.Count)
        given.Add((index, argument is KNamedArgument { Value: var inner } ? inner : argument));
    }

    // A lambda is typed by its parameter, which is what is being inferred: it takes the types the others give.
    foreach (var (index, value) in given)
      if (value is not KLambda && this.TypeOfArgument(value) is { } type)
        this.Unify(parameters[index].Type!, type, names, bound, $"the call of '{function.Name}'", value);

    // Then a lambda whose parameters the others fix gives the type of its result, run { 3 } (#2565).
    foreach (var (index, value) in given)
      if (value is KLambda lambda && this.LambdaResult(parameters[index].Type!, lambda, names, bound) is { } result)
        this.Unify(parameters[index].Type!.Arguments[^1], result, names, bound, $"the call of '{function.Name}'", lambda);

    var missing = names.FirstOrDefault(name => !bound.ContainsKey(name));
    return missing is not null
      ? throw Refuse(KotlinFrontend.Type, call, $"the type argument '{missing}' of the call of '{function.Name}' is not inferred from its arguments; give it as f<…>(…)")
      : [.. names.Select(name => bound[name])];
  }

  /// <summary>
  /// The type of the result of a lambda given for a parameter of a function type whose result is a type parameter
  /// not bound yet, <c>(FTPClient) -&gt; T</c>: the lambda lowered aside with the types of its parameters, which must
  /// be known already; <see langword="null"/> where the parameter is of no such type, a type of its parameters is
  /// not known, or the lambda gives no value (#2565).
  /// </summary>
  private IrType? LambdaResult(KTypeRef parameter, KLambda lambda, IReadOnlyList<string> names, Dictionary<string, IrType> bound) {
    if (!parameter.IsFunction || parameter.Arguments[^1] is not { Arguments.Count: 0, IsFunction: false } result || !names.Contains(result.Name) || bound.ContainsKey(result.Name))
      return null;

    var outer = this._typeArguments;
    this._typeArguments = new Dictionary<string, IrType>(outer, StringComparer.Ordinal);
    foreach (var (name, type) in bound)
      this._typeArguments[name] = type;

    try {
      var types = this.ParameterTypes(lambda, new IrFunctionType([.. parameter.Arguments.SkipLast(1).Select(this.TypeOf)], IrType.Void));
      return this.InferResult(lambda, types) is { } inferred && inferred != IrType.Void ? inferred : null;
    } catch (KotlinRefusal) {
      return null;
    } finally {
      this._typeArguments = outer;
    }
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
  /// The specialization of a generic function for its type arguments: a function of the file, or a
  /// method of the object or class that declares it (static, or of its instances), named after them,
  /// <c>O.id_i32</c>; its signature and body lowered with each type parameter standing for its argument.
  /// It is registered before its body is lowered, so a call of itself in it calls it; a method joins its
  /// class there and then, the class's other members being defined already (#2565). Inside a probe,
  /// whose helpers go when it ends, only its signature is made, and the call after the probe makes it.
  /// </summary>
  private Signature Specialize(KFunction function, IReadOnlyList<IrType> arguments, string key, Container owner) {
    var outer = this._typeArguments;
    this._typeArguments = new Dictionary<string, IrType>(StringComparer.Ordinal);
    for (var index = 0; index < arguments.Count; ++index)
      this._typeArguments[function.TypeParameters[index]] = arguments[index];

    var container = this._container;
    this._container = owner;
    try {
      var parameters = function.Parameters.Select(this.ParameterType).ToList();
      var result = this.ResultOf(function);
      var own = function.Name + "_" + string.Join("_", arguments.Select(type => type.ToString()));
      var stem = owner.Type is { } type ? $"{type.Name}.{own}" : own;
      var irName = this._probing > 0 ? stem : this.TakeName(stem);
      var isPublic = !function.Modifiers.Contains("private");
      if (function.Body is null && function.Expression is null)
        throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' has no body");

      var method = owner.Type is null ? null : this.MethodOf(function, owner, owner.Generics[function.Name].Instance, irName, parameters, isPublic);
      var signature = new Signature(function.Name, irName, parameters, [.. function.Parameters.Select(parameter => parameter.Default)], result ?? IrType.Void, isPublic, function) {
        Owner = owner, Kind = method is null ? Callable.Function : Callable.Method, Method = method, Infer = result is null ? this.Inferred : null
      };
      if (this._probing > 0) {
        this.Aside(() => _ = signature.Result);
        return signature;
      }

      this._specialized[(function, key)] = signature;
      if (method is not null) {
        owner.IrMethods.Add(method);
        if (owner.Type!.HasMembers)
          owner.Type.AddMethod(method);
      }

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
