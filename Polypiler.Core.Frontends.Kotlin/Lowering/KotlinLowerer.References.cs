using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Callable references, <c>::f</c>, <c>C::f</c>, <c>c::f</c> and <c>::C</c>: each is the lambda that
/// calls its target with the lambda's parameters, so that a reference is a value wherever a lambda is
/// one and is inlined wherever a lambda is. The receiver of a bound reference is evaluated once, where
/// the reference stands. A class literal is read for its <c>simpleName</c> alone.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>
  /// What a reference names: the signatures it may call, or the type of the property it reads; the
  /// type of the receiver an unbound reference takes first; and how the body reaches the target from
  /// the receiver and the arguments.
  /// </summary>
  private sealed record Referent(IReadOnlyList<Signature> Overloads, IrType? Property, IrType? Unbound, Func<KExpression?, List<KExpression>, KExpression> Body);

  /// <summary>The number of bound receivers so far, which names each one's variable apart.</summary>
  private int _boundReceivers;

  /// <summary>A callable reference as a value: the lambda it stands for, of the function type expected or else the target's own.</summary>
  private IrExpr ReferenceValue(KReference reference, IrType? expected) {
    if (reference.Name == "class")
      throw Refuse(KotlinFrontend.Type, reference, "a class literal is outside the imported subset beyond its simpleName");

    // The reference holds the object, so making it is a use that initializes it (#3879).
    if (reference.Receiver is not null && this.StaticContainer(reference.Receiver) is { } owner && (owner.Functions.ContainsKey(reference.Name) || owner.Properties.ContainsKey(reference.Name)))
      this._pending.AddRange(this.RunInits(owner));

    var signature = SignatureOf(expected);
    var (lambda, type) = this.ReferenceLambda(reference, signature);
    return this.LambdaValue(lambda, signature is null ? IrType.Function(type) : expected);
  }

  /// <summary>
  /// The lambda a callable reference stands for, and the function type of its target: a parameter per
  /// parameter of the target, named as the target names it, an unbound reference's receiver first. An
  /// overloaded target is chosen by the function type expected.
  /// </summary>
  private (KLambda Lambda, IrFunctionType Type) ReferenceLambda(KReference reference, IrFunctionType? expected) {
    if (this.CharPredicateReference(reference) is { } predicate)
      return predicate;

    if (this.JavaFileReference(reference) is { } file)
      return file;

    var at = reference.At;
    var referent = this.Resolve(reference);
    var unbound = referent.Unbound is null ? 0 : 1;
    IrFunctionType type;
    List<string> names;
    if (referent.Property is { } property) {
      type = new IrFunctionType(referent.Unbound is { } owner ? [owner] : [], property);
      names = [];
    } else {
      var fitting = referent.Overloads.Where(candidate => expected is null || candidate.Parameters.Count + unbound == expected.Parameters.Count).ToList();
      if (fitting.Count > 1 && expected is not null)
        fitting = [.. fitting.Where(candidate => candidate.Parameters.SequenceEqual(expected.Parameters.Skip(unbound)))];

      if (fitting is not [var chosen])
        throw Refuse(KotlinFrontend.Function, reference, fitting.Count == 0
          ? $"no '{reference.Name}' takes the {expected!.Parameters.Count - unbound} parameters of the function type expected"
          : $"the reference to the overloaded '{reference.Name}' is chosen by the function type it is expected as");

      var result = chosen.Kind == Callable.Constructor ? IrType.Object(chosen.Owner.Type!) : chosen.Result;
      type = new IrFunctionType([.. referent.Unbound is { } owner ? [owner] : Array.Empty<IrType>(), .. chosen.Parameters], result);
      names = [.. chosen.Declaration.Parameters.Select(parameter => parameter.Name)];
    }

    var receiverName = "receiver";
    while (names.Contains(receiverName))
      receiverName += "_";

    KExpression? receiver = unbound == 1 ? new KName(receiverName) { At = at } : null;
    List<string> all = unbound == 1 ? [receiverName, .. names] : names;
    var parameters = all.Select(name => new KParameter(name, null, null) { At = at }).ToList();
    var body = referent.Body(receiver, [.. names.Select(name => (KExpression)new KName(name) { At = at })]);
    return (new KLambda(parameters, [new KExpressionStatement(body) { At = at }]) { At = at }, type);
  }

  /// <summary>What a reference names, looked up as a call of its name would be: in the containers the body sees, in an object or class, or on a value.</summary>
  private Referent Resolve(KReference reference) {
    var name = reference.Name;
    var at = reference.At;
    KExpression Call(KExpression callee, List<KExpression> arguments) => new KCall(callee, arguments, null) { At = at };
    KExpression Member(KExpression owner) => new KMember(owner, name, false) { At = at };

    if (reference.Receiver is null) {
      var callee = new KName(name) { At = at };
      // A local function (#3759): the lambda calls it as a call of its name does, passing the values it reads as they are then.
      // Its signature ends with the values it reads, which the call passes and the reference does not take.
      if (this.Scope.FindFunction(name) is { } local) {
        var own = local.Signature.Parameters.Count - local.Captures.Count;
        var declared = local.Signature with {
          Parameters = [.. local.Signature.Parameters.Take(own)],
          Declaration = local.Signature.Declaration with { Parameters = [.. local.Signature.Declaration.Parameters.Take(own)] }
        };
        return new Referent([declared], null, null, (_, arguments) => Call(callee, arguments));
      }

      // One of a member of a class is a function value in a variable (#2709), which the lambda calls.
      if (this.Scope.Find(name) is { Local: var held } && this._memberFunctions.TryGetValue(held, out var declaration)) {
        var signature = held.Type.Signature!;
        return new Referent([new Signature(name, held.Name, signature.Parameters, [.. signature.Parameters.Select(_ => (KExpression?)null)], signature.Result, false, declaration)],
          null, null, (_, arguments) => Call(callee, arguments));
      }

      foreach (var container in this.Containers) {
        if (this.MethodsOf(container, name) is { } methods && this.ThisOf(container) is not null)
          return new Referent(methods, null, null, (_, arguments) => Call(callee, arguments));

        if (container.Functions.TryGetValue(name, out var functions))
          return new Referent(functions, null, null, (_, arguments) => Call(callee, arguments));

        if (NestedOf(container, name) is { Constructor: { } constructor })
          return new Referent([constructor], null, null, (_, arguments) => Call(callee, arguments));

        if (container.Properties.TryGetValue(name, out var property))
          return new Referent([], property.Type, null, (_, _) => callee);

        if (MemberOf(container, name) is { } member && this.ThisOf(container) is not null)
          return new Referent([], member.Type, null, (_, _) => callee);
      }

      throw Refuse(KotlinFrontend.Function, reference, $"'::{name}' names nothing the file declares");
    }

    if (this.StaticContainer(reference.Receiver) is { } owner) {
      if (owner.Functions.TryGetValue(name, out var functions))
        return new Referent(functions, null, null, (_, arguments) => Call(Member(reference.Receiver), arguments));

      if (owner.Nested.TryGetValue(name, out var nested) && nested.Constructor is { } constructor)
        return new Referent([constructor], null, null, (_, arguments) => Call(Member(reference.Receiver), arguments));

      if (owner.Properties.TryGetValue(name, out var property))
        return new Referent([], property.Type, null, (_, _) => Member(reference.Receiver));

      var self = owner.Type is not null || owner.Interface is not null ? ReferenceOf(owner) : null;
      if (self is not null && this.MethodsOf(owner, name) is { } methods)
        return new Referent(methods, null, self, (receiver, arguments) => Call(Member(receiver!), arguments));

      if (self is not null && MemberOf(owner, name) is { } member)
        return new Referent([], member.Type, self, (receiver, _) => Member(receiver!));

      throw Refuse(KotlinFrontend.Function, reference, $"'{owner.Name}' has no member '{name}' to reference");
    }

    if (reference.Receiver is KName { Name: var typeName } && Scalar(typeName) is not null && this.Scope.Find(typeName) is null || reference.Receiver is KName { Name: "String" or "Any" })
      throw Refuse(KotlinFrontend.Function, reference, $"a reference to the member '{name}' of a type of the library is outside the imported subset");

    // A bound reference: its receiver evaluated now, into a variable of its own the lambda reads.
    var value = this.Value(this.Expression(reference.Receiver, null));
    if (this.ContainerOf(value.Type) is not { } type || this.MethodsOf(type, name) is null && MemberOf(type, name) is null)
      throw Refuse(KotlinFrontend.Function, reference, $"a reference to the member '{name}' of {this.An(value)} is outside the imported subset");

    var bound = this.NewLocal("receiver", value.Type);
    this._pending.Add(new IrDeclare(bound, value));
    var key = $"receiver@{++this._boundReceivers}";
    this.Scope.Add(key, new Variable(bound, false));
    var target = new KName(key) { At = at };
    return this.MethodsOf(type, name) is { } overloads
      ? new Referent(overloads, null, null, (_, arguments) => Call(Member(target), arguments))
      : new Referent([], MemberOf(type, name)!.Type, null, (_, _) => Member(target));
  }

  /// <summary><c>C::class.simpleName</c> and <c>x::class.simpleName</c>: the name of the class, which a class of the subset - final - fixes where the code is compiled.</summary>
  private IrExpr ClassName(KReference literal, KMember member) {
    if (member.Name != "simpleName")
      throw Refuse(KotlinFrontend.Type, member, $"the member '{member.Name}' of a class literal is outside the imported subset");

    if (literal.Receiver is null)
      throw Refuse(KotlinFrontend.Type, literal, "a class literal without a class or a value before it");

    if (this.StaticContainer(literal.Receiver) is { } owner)
      return new IrStrConst(owner.SimpleName);

    var value = this.Value(this.Expression(literal.Receiver, null));
    if (value.Type.ClassType is { } thrown && IrExceptionClass.IsException(thrown))
      return this.ThrownName(value, thrown);

    if (this.ContainerOf(value.Type) is not { } container)
      throw Refuse(KotlinFrontend.Type, literal, $"the class literal of {this.An(value)} is outside the imported subset");

    this.Once(value, "receiver");
    return new IrStrConst(container.SimpleName);
  }

}
