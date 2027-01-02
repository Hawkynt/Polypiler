using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// What stands for the lambda of a function of the library (#4868): a function value, <c>xs.any(test)</c>, is the lambda that
/// calls it, and <c>xs.filterIsInstance&lt;T&gt;()</c> is <c>xs.mapNotNull { it as? T }</c>. Both are inlined as a lambda
/// written there is.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The number of function values so far that stand for a lambda, which names the variables of each apart.</summary>
  private int _functionValues;

  /// <summary>
  /// A call whose last argument is a function value, with the lambda that calls it in its place. A value that could change or has an effect is evaluated once, after the receiver and before the first
  /// element, as an argument is.
  /// </summary>
  private KCall WithFunctionValue(KMember member, KCall call, IrFunctionType signature) {
    var argument = call.Arguments[^1];
    var key = argument;
    var receiver = member.Receiver;
    if (!this.IsSettled(argument)) {
      if (call.Arguments.Count > 1 && call.Arguments.SkipLast(1).Any(other => !this.IsSettled(other)))
        throw Refuse(KotlinFrontend.Function, argument, $"{member.Name} with a function value that is no val or parameter, after another argument that is none either, is outside the imported subset");

      receiver = this.HeldReceiver(receiver);
      key = this.HeldAs(this.Value(this.Expression(argument, null)), "function", argument);
    }

    return call with { Callee = member with { Receiver = receiver }, Arguments = [.. call.Arguments.SkipLast(1), this.Calling(key, signature, member.Name is "run" or "apply")] };
  }

  /// <summary>Whether the program declares a function of the name for the receiver, in its class or object or as an extension, which comes before the library's.</summary>
  private bool IsDeclared(KMember member) {
    if (this.StaticContainer(member.Receiver) is not null)
      return true;

    if (this.ProbedType(member.Receiver) is not { } type)
      return false;

    var held = type.IsOptional ? type.Underlying! : type;
    return this.ContainerOf(held) is { } container && this.MethodsOf(container, member.Name) is not null
      || this.ExtensionsOf(this._extensions, held, member.Name) is not null || this.ExtensionsOf(this._extensions, type, member.Name) is not null;
  }

  /// <summary>The signature of an argument that is a function value, neither a lambda nor a callable reference; <see langword="null"/> for any other.</summary>
  private IrFunctionType? FunctionTypeOf(KExpression argument)
    => argument is KLambda or KReference or KNamedArgument or KSpread or KInteger or KString ? null : this.ProbedType(argument)?.Signature;

  /// <summary>The lambda that stands for a step of a sequence: the one written, or the one that calls a <c>val</c> or a parameter of a function type.</summary>
  private KLambda? StepLambda(KCall call)
    => LambdaOf(call) ?? (call is { Trailing: null, Arguments: [var argument] } && this.IsSettled(argument) && this.FunctionTypeOf(argument) is { } signature ? this.Calling(argument, signature, false) : null);

  /// <summary>The lambda that calls a function value with its parameters, or with its receiver as the one argument.</summary>
  private KLambda Calling(KExpression function, IrFunctionType signature, bool ofReceiver) {
    var at = function.At;
    var number = ++this._functionValues;
    List<string> names = ofReceiver ? [] : [.. signature.Parameters.Select((_, index) => $"argument@{number}.{index}")];
    List<KExpression> arguments = ofReceiver ? [new KName("this") { At = at }] : [.. names.Select(name => new KName(name) { At = at })];
    return new KLambda([.. names.Select(name => new KParameter(name, null, null) { At = at })],
      [new KExpressionStatement(new KCall(function, arguments, null) { At = at }) { At = at }]) { At = at };
  }

  /// <summary>A receiver that stays what it is while the argument after it is evaluated: itself where nothing changes it, else a variable that holds it.</summary>
  private KExpression HeldReceiver(KExpression receiver) {
    if (this.IsSettled(receiver))
      return receiver;

    if (this.RangeOf(receiver) is not { } range)
      return this.HeldAs(this.Value(this.Expression(receiver, null)), "receiver", receiver);

    return this.IsSettled(range.First) && this.IsSettled(range.End) && (range.Step is null || this.IsSettled(range.Step))
      ? receiver
      : throw Refuse(KotlinFrontend.Function, receiver, "a range of variables before a function value that is no val or parameter is outside the imported subset");
  }

  /// <summary>A name no source can spell for a value evaluated here.</summary>
  private KName HeldAs(IrExpr value, string name, KNode at) {
    var key = $"{name}@{++this._functionValues}";
    this.Scope.Add(key, new Variable(this.Frozen(value, name), false));
    return new KName(key) { At = at.At };
  }

  /// <summary>The cast a <c>filterIsInstance&lt;T&gt;()</c> keeps the elements by, <c>{ it as? T }</c>; <see langword="null"/> where the call is none.</summary>
  private static KLambda? InstanceFilter(KMember member, KCall call) {
    if (member.Name != "filterIsInstance" || call is not { TypeArguments: [var type], Arguments: [], Trailing: null })
      return null;

    if (type.Nullable)
      throw Refuse(KotlinFrontend.Type, call, "filterIsInstance of a nullable type, which keeps the nulls, is outside the imported subset");

    return new KLambda([], [new KExpressionStatement(new KAs(new KName("it") { At = call.At }, type, true) { At = call.At }) { At = call.At }]) { At = call.At };
  }

}
