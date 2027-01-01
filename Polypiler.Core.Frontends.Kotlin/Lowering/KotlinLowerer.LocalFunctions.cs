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

  /// <summary>The names of the parameters of a local function of a member of a class, by the local holding it: a call may name its arguments (#4305).</summary>
  private readonly Dictionary<IrLocal, IReadOnlyList<string>> _parameterNames = new(ReferenceEqualityComparer.Instance);

  /// <summary>The local functions of members of classes, by the local holding each: a callable reference names one (#3759).</summary>
  private readonly Dictionary<IrLocal, KFunction> _memberFunctions = new(ReferenceEqualityComparer.Instance);

  /// <summary>The locals that hold a local function whose result is a <c>Char</c>, which the function type has as its code unit (#4869).</summary>
  private readonly HashSet<IrLocal> _charFunctions = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The defaults of the parameters of a local function of a member (#4333), by its function value: each parameter's default
  /// or <see langword="null"/>, and the variables the defaults read as the declaration sees them, which a call must still see.
  /// </summary>
  private readonly Dictionary<IrLocal, (IReadOnlyList<KExpression?> Defaults, IReadOnlyList<(string Name, Variable? Seen)> Reads)> _parameterDefaults = new(ReferenceEqualityComparer.Instance);

  /// <summary>The parameters a local function takes by reference, by its signature: the names of the values of its function it assigns.</summary>
  private readonly Dictionary<Signature, IReadOnlySet<string>> _referenceParameters = new(ReferenceEqualityComparer.Instance);

  /// <summary>The local functions that share a variable with a closure, which a copy of it would part (#4869).</summary>
  private IReadOnlySet<KFunction> _sharing = new HashSet<KFunction>();

  /// <summary>
  /// <c>fun inner(…) { … }</c> in a function: a function of the module named after both, taking the
  /// values of the enclosing function it reads as parameters after its own. A call passes them as
  /// they are when it is made, which is what the local function reads. A value it assigns - itself
  /// or through a local function it calls - it takes by reference (#2695): the call passes the
  /// variable, the function works on a copy of it and writes the copy back on every way out, a
  /// return or a throw, so the function around it sees each assignment once the call is over. One that
  /// shares a variable with a closure (<see cref="KotlinSharing"/>) is a function value, as in a member of a class.
  /// </summary>
  private void DeclareLocalFunction(KFunction function, List<IrStmt> into) {
    if (function.Receiver is not null)
      throw Refuse(KotlinFrontend.Function, function, $"the local extension function '{function.Name}' is outside the imported subset");

    if (function.TypeParameters.Count > 0)
      throw Refuse(KotlinFrontend.Type, function, $"the generic local function '{function.Name}' is outside the imported subset");

    if (this._this is not null || this._sharing.Contains(function)) {
      this.MemberLocalFunction(function, into);
      return;
    }

    var own = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
    var captured = new List<(string Name, Variable Variable)>();
    var written = new HashSet<string>(StringComparer.Ordinal);
    foreach (var (node, parent) in KotlinAstWalker.Descendants(function)) {
      if (node is not KName { Name: var name } || own.Contains(name) || captured.Any(capture => capture.Name == name) || this.Scope.Find(name) is not { } variable)
        continue;

      if (Assigned(function, name))
        written.Add(name);

      captured.Add((name, variable));
    }

    // A local function of a builder's lambda that adds to it takes the builders around it (#2835); while
    // the element types are found out, it is not declared.
    if (this.UsesBuilder(function) && this._builders.Any(builder => builder.Collection is null))
      throw Refuse(KotlinFrontend.Type, function, $"the local function '{function.Name}' of a builder whose elements are not known");

    if (this.UsesBuilder(function))
      foreach (var builder in this._builders)
        if (this.Scope.Find(builder.Hidden) is { } held && !captured.Any(capture => capture.Name == builder.Hidden))
          captured.Add((builder.Hidden, held));

    // A local function declared before, called here: what it reads is read here too, and passed on.
    var calls = KotlinAstWalker.Descendants(function).Select(pair => pair.Node).OfType<KCall>()
      .Select(call => call.Callee is KName { Name: var name } && name != function.Name && !own.Contains(name) ? this.Scope.FindFunction(name) : null)
      .OfType<LocalFunction>().Distinct().ToList();
    foreach (var called in calls)
      foreach (var (parameter, argument) in called.Captures) {
        if (!captured.Any(capture => capture.Name == parameter))
          captured.Add((parameter, this.Scope.Find(argument)!));

        if (called.ByReference.Contains(parameter))
          written.Add(parameter);
      }

    if (!this._localFunctions.TryGetValue(function, out var local)) {
      var declaration = function with { Parameters = [.. function.Parameters, .. captured.Select(capture => new KParameter(capture.Name, null, null) { At = function.At })] };
      var parameters = function.Parameters.Select(this.ParameterType).Concat(captured.Select(capture => capture.Variable.Local.Type)).ToList();
      var result = this.ResultOf(function);
      var outer = this._function?.Name ?? "local";
      var signature = new Signature(function.Name, this.TakeName($"{outer}_{function.Name}"), parameters,
        [.. function.Parameters.Select(parameter => parameter.Default), .. captured.Select(_ => (KExpression?)null)], result ?? IrType.Void, false, declaration) {
        Owner = this._container, Kind = Callable.Function, Infer = result is null ? this.Inferred : null
      };
      local = new LocalFunction(signature, [.. captured.Select(capture => (capture.Name, capture.Name))]) { Calls = calls, ByReference = written };
      if (written.Count > 0)
        this._referenceParameters[signature] = written;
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

  /// <summary>
  /// A local function of a member of a class (#2709), or one that shares a variable with a closure (#4869): a function value of the function around, an <c>IrLambda</c>
  /// declared where the function stands, which captures the instance and the variables around by
  /// reference - an assignment it makes is the member's - and whose plain <c>return</c> returns from it.
  /// Its result is declared, inferred from an expression body, or <c>Unit</c>. A default is evaluated at each call that
  /// leaves its parameter out (#4333). One that calls itself, or has a <c>vararg</c>, which a function value cannot take, is refused.
  /// </summary>
  private void MemberLocalFunction(KFunction function, List<IrStmt> into) {
    var where = this._this is not null ? "of a member of a class" : "that shares a variable with a closure";
    if (function.Parameters.FirstOrDefault(parameter => parameter.Vararg || parameter.Type is null) is { } parameter)
      throw Refuse(KotlinFrontend.Function, parameter, $"the parameter '{parameter.Name}' of the local function '{function.Name}' {where}, {(parameter.Vararg ? "with a vararg" : "without a type")}, is outside the imported subset");

    // A default is evaluated at the call (#4333): one that reads a parameter has nothing to read there.
    var own = function.Parameters.Select(each => each.Name).ToHashSet();
    var reads = new List<(string Name, Variable? Seen)>();
    foreach (var each in function.Parameters)
      if (each.Default is { } fallback)
        foreach (var name in KotlinAstWalker.Descendants(fallback).Select(pair => pair.Node).Prepend(fallback).OfType<KName>().Select(read => read.Name).Distinct()) {
          if (own.Contains(name))
            throw Refuse(KotlinFrontend.Function, fallback, $"the default of '{each.Name}' of the local function '{function.Name}' reads the parameter '{name}', which is outside the imported subset");

          reads.Add((name, this.Scope.Find(name)));
        }

    if (KotlinAstWalker.Descendants(function).Any(pair => pair.Node is KCall { Callee: KName { Name: var called } } && called == function.Name))
      throw Refuse(KotlinFrontend.Function, function, $"the recursive local function '{function.Name}' {where} is outside the imported subset");

    var types = function.Parameters.Select(own => this.TypeOf(own.Type!)).ToList();
    IReadOnlyList<KStatement> body = function.Body is { } block ? block.Statements : [new KExpressionStatement(function.Expression!) { At = function.Expression!.At }];
    var lambda = new KLambda(function.Parameters, body) { At = function.At };
    var result = function.Result is { } declared ? this.TypeOf(declared)
      : function.Body is not null ? IrType.Void
      : this.InferResult(lambda, types, function.Name);
    var type = IrType.Function(new IrFunctionType(types, result));
    var value = this.LambdaValue(lambda, type, localFunction: true);
    var local = this.NewLocal(function.Name, type);
    this._memberFunctions[local] = function;
    if (function.Result is { } written ? Unqualified(written.Name) == "Char" : value is IrLambda { Body: var lowered } && Returned(lowered).Any(this.IsChar))
      this._charFunctions.Add(local);
    this._parameterNames[local] = [.. function.Parameters.Select(parameter => parameter.Name)];
    if (function.Parameters.Any(each => each.Default is not null))
      this._parameterDefaults[local] = ([.. function.Parameters.Select(each => each.Default)], reads);
    this.Flush(into);
    into.Add(new IrDeclare(local, value));
    this.Scope.Add(function.Name, new Variable(local, false));
  }

  /// <summary>The values the returns of a body give, those of the lambdas in it left out.</summary>
  private static IEnumerable<IrExpr> Returned(IrStmt statement) => statement switch {
    IrReturn { Value: { } value } => [value],
    IrBlock block => block.Statements.SelectMany(Returned),
    _ => IrTree.Blocks(statement).SelectMany(Returned)
  };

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
    // The captures are the last parameters: a trailing lambda is the argument of the one before them (#4353).
    var own = local.Signature.Declaration.Parameters.Take(local.Signature.Declaration.Parameters.Count - local.Captures.Count).ToList();
    var folded = call.Trailing is { } trailing ? call with { Arguments = Trailed(own, call.Arguments, trailing), Trailing = null } : call;
    var lowered = this.UserCall(local.Signature.Name, [local.Signature], folded with { Arguments = [.. folded.Arguments, .. captures] }, null);
    if (local.ByReference.Count == 0)
      return lowered;

    // The values it assigns go by reference: the variables of the caller, which are the last arguments.
    var named = local.Signature.Declaration.Parameters;
    var invoked = (IrCall)lowered;
    return invoked with {
      Arguments = [.. invoked.Arguments.Select((argument, index) => !local.ByReference.Contains(named[index].Name) ? argument
        : argument is IrLocalRef { Local.IsReference: false } ? new IrRef(argument)
        : throw Refuse(KotlinFrontend.Function, call, $"the local function '{local.Signature.Name}' assigns '{named[index].Name}', which this call does not pass as a variable"))]
    };
  }

  #endregion

}
