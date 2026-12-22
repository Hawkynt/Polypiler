using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Local functions

  /// <summary>The local functions lowered so far, by their declaration: a body lowered twice, in a probe and for real, declares one function.</summary>
  private readonly Dictionary<KFunction, LocalFunction> _localFunctions = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// <c>fun inner(…) { … }</c> in a function: a function of the module named after both, taking the
  /// values of the enclosing function it reads as parameters after its own. A call passes them as
  /// they are when it is made, which is what the local function reads; a local function that assigns
  /// one is refused, as the assignment would not reach the enclosing function.
  /// </summary>
  private void DeclareLocalFunction(KFunction function) {
    if (function.Receiver is not null)
      throw Refuse(KotlinFrontend.Function, function, $"the local extension function '{function.Name}' is outside the imported subset");

    if (this._this is not null)
      throw Refuse(KotlinFrontend.Function, function, $"the local function '{function.Name}' of a member of a class is outside the imported subset");

    if (function.TypeParameters.Count > 0)
      throw Refuse(KotlinFrontend.Type, function, $"the generic local function '{function.Name}' is outside the imported subset");

    var own = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
    var captured = new List<(string Name, Variable Variable)>();
    foreach (var (node, parent) in KotlinAstWalker.Descendants(function)) {
      if (node is not KName { Name: var name } || own.Contains(name) || captured.Any(capture => capture.Name == name) || this.Scope.Find(name) is not { } variable)
        continue;

      if (Assigned(function, name))
        throw Refuse(KotlinFrontend.Function, node, $"the local function '{function.Name}' assigns '{name}' of the function around it, which is outside the imported subset");

      captured.Add((name, variable));
    }

    // A local function declared before, called here: what it reads is read here too, and passed on.
    var calls = KotlinAstWalker.Descendants(function).Select(pair => pair.Node).OfType<KCall>()
      .Select(call => call.Callee is KName { Name: var name } && name != function.Name && !own.Contains(name) ? this.Scope.FindFunction(name) : null)
      .OfType<LocalFunction>().Distinct().ToList();
    foreach (var (parameter, argument) in calls.SelectMany(called => called.Captures))
      if (!captured.Any(capture => capture.Name == parameter))
        captured.Add((parameter, this.Scope.Find(argument)!));

    if (!this._localFunctions.TryGetValue(function, out var local)) {
      var declaration = function with { Parameters = [.. function.Parameters, .. captured.Select(capture => new KParameter(capture.Name, null, null) { At = function.At })] };
      var parameters = function.Parameters.Select(this.ParameterType).Concat(captured.Select(capture => capture.Variable.Local.Type)).ToList();
      var result = this.ResultOf(function);
      var outer = this._function?.Name ?? "local";
      var signature = new Signature(function.Name, this.TakeName($"{outer}_{function.Name}"), parameters,
        [.. function.Parameters.Select(parameter => parameter.Default), .. captured.Select(_ => (KExpression?)null)], result ?? IrType.Void, false, declaration) {
        Owner = this._container, Kind = Callable.Function, Infer = result is null ? this.Inferred : null
      };
      local = new LocalFunction(signature, [.. captured.Select(capture => (capture.Name, capture.Name))]) { Calls = calls };
      this._localFunctions[declaration] = local;
      if (this._localScopes.TryGetValue(function, out var scope))
        this._localScopes[declaration] = scope;

      this._localFunctions[function] = local;
      this.Aside(() => this._lowered.Add(this.LowerFunction(signature)));
    }

    // The caller passes each value by a name of its own scope, which nothing written later shadows.
    var captures = new List<(string Parameter, string Argument)>();
    foreach (var (name, variable) in captured) {
      var alias = $"{HiddenMark}capture{++this._hiddenNames}";
      this.Scope.Add(alias, variable);
      captures.Add((name, alias));
    }

    this.Scope.AddFunction(function.Name, local with { Captures = captures });
  }

  /// <summary>Whether a function assigns a name, or steps it with <c>++</c> or <c>--</c>.</summary>
  private static bool Assigned(KFunction function, string name) => KotlinAstWalker.Descendants(function).Any(pair => pair.Node switch {
    KAssignment { Target: KName target } => target.Name == name,
    KPrefix { Operator: "++" or "--", Operand: KName operand } => operand.Name == name,
    KPostfix { Operator: "++" or "--", Operand: KName operand } => operand.Name == name,
    _ => false
  });

  /// <summary>A call of a local function: its own arguments, then the values it reads, by name.</summary>
  private IrExpr LocalCall(LocalFunction local, KCall call) {
    var captures = local.Captures.Select(capture => (KExpression)new KNamedArgument(capture.Parameter, new KName(capture.Argument) { At = call.At }) { At = call.At });
    var folded = call.Trailing is { } trailing ? call with { Arguments = [.. call.Arguments, trailing], Trailing = null } : call;
    return this.UserCall(local.Signature.Name, [local.Signature], folded with { Arguments = [.. folded.Arguments, .. captures] }, null);
  }

  #endregion

}
