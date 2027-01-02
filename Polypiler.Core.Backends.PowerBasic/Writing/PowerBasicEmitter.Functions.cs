using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A place of the module that makes a function value (#3744): a lambda, a function of the module or a
    /// bound method. Its tag is the number its closures carry; a lambda is lifted to a procedure of the
    /// module that takes what it captures in front of its own parameters.
    /// </summary>
    private sealed record FunctionSite(int Tag, IrExpr Value, string? Lifted, IReadOnlyList<IrField> Slots);

    /// <summary>The places that make function values, by the node.</summary>
    private readonly Dictionary<IrExpr, FunctionSite> _sites = new(ReferenceEqualityComparer.Instance);

    /// <summary>The class whose pool holds the closures: the tag of the place that made one and what it captured, 0 for <c>null</c>.</summary>
    private IrClassType? _closure;

    /// <summary>The procedures that call a function value, one per shape of signature.</summary>
    private readonly Dictionary<string, PbProcedure> _callers = new(StringComparer.Ordinal);

    /// <summary>
    /// Takes the function values of a module apart, as PowerBASIC has none: every place that makes one
    /// gets a tag, every lambda a procedure of its own, and the closures a pool whose record holds the
    /// tag and a slot per variable captured. A slot is shared by the places that capture a variable of
    /// the same type, so the record is as long as the most a place captures. A closure copies what it
    /// captures, so a lambda may capture only a variable nothing assigns once it is declared.
    /// </summary>
    private IrModule FunctionValues(IrModule module) {
      foreach (var function in module.Functions.Where(function => function.IsPublic))
        if (function.Parameters.Select(parameter => parameter.Type).Append(function.ReturnType).Any(type => type.IsFunction))
          this.Refuse(TypeUnsupportedDescriptor, $"the public function '{function.Name}' takes or returns a function value, which a caller in PowerBASIC profile '{profile.Name}' could neither make nor call");

      var found = new List<(IrExpr Value, string Enclosing, IrBlock Body)>();
      var inPlace = new HashSet<IrLambda>(ReferenceEqualityComparer.Instance);
      void Collect(IEnumerable<IrExpr> nodes, string enclosing, IrBlock body) {
        foreach (var node in nodes) {
          if (node is IrInvoke { Callee: IrLambda { Parameters.Count: 0 } called, Arguments.Count: 0 } && IsInPlace(called))
            inPlace.Add(called);
          else if (node is IrLambda or IrFunctionRef or IrBoundMethod)
            found.Add((node, enclosing, body));
        }
      }

      foreach (var function in module.Functions)
        Collect(IrTree.Nodes(function.Body), function.Name, function.Body);
      foreach (var global in module.Globals.Where(global => global.Initializer is not null))
        Collect(IrTree.Nodes(global.Initializer!), global.Name, new IrBlock([]));
      found.RemoveAll(entry => entry.Value is IrLambda lambda && inPlace.Contains(lambda));
      if (found.Count == 0)
        return module;

      var names = new HashSet<string>(module.Functions.Select(function => function.Name), StringComparer.Ordinal);
      var slots = new List<IrField>();
      var lifted = new List<IrFunction>();
      var written = new Dictionary<IrBlock, HashSet<IrLocal>>(ReferenceEqualityComparer.Instance);
      foreach (var (value, enclosing, body) in found) {
        var tag = this._sites.Count + 1;
        var captured = value switch {
          IrLambda lambda => lambda.Captures.Select(capture => capture.Type).ToList(),
          IrBoundMethod { Receiver: { } receiver } => [receiver.Type],
          _ => new List<IrType>()
        };
        if (value is IrLambda capturing) {
          if (!written.TryGetValue(body, out var assigned))
            written[body] = assigned = Written(body);
          foreach (var capture in capturing.Captures.Where(capture => assigned.Contains(capture) || capture.Type.IsArray))
            this.Refuse(InexpressibleDescriptor, $"a lambda of '{enclosing}' captures the variable '{capture.Name}', which {(capture.Type.IsArray ? "is an array" : "is assigned")}: a function value of PowerBASIC profile '{profile.Name}' holds a copy of what it captures");
        }

        // The n-th capture of a type takes the n-th slot of that type.
        var site = new List<IrField>();
        foreach (var type in captured) {
          var ordinal = captured.Take(site.Count).Count(other => other == type);
          var slot = slots.Where(field => field.Type == type).Skip(ordinal).FirstOrDefault();
          if (slot is null) {
            slot = new IrField($"captured{slots.Count + 1}", type, false);
            slots.Add(slot);
            this._touchedFields.Add(slot.Name);
          }

          site.Add(slot);
        }

        string? name = null;
        if (value is IrLambda lifting) {
          name = PowerBasicNaming.Free(string.Concat(enclosing.Split('.').Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..])) + "Fn" + tag, names.Contains);
          names.Add(name);
          lifted.Add(new IrFunction(name, false, lifting.ReturnType, [.. lifting.Captures, .. lifting.Parameters], lifting.Locals, lifting.Body));
        }

        this._sites[value] = new(tag, value, name, site);
      }

      var types = new HashSet<string>(module.Types.Select(type => type.Name), StringComparer.Ordinal);
      this._closure = new IrClassType(PowerBasicNaming.Free("Closure", types.Contains));
      this._closure.Define(slots);
      return module with { Functions = [.. module.Functions, .. lifted], Types = [.. module.Types, this._closure] };
    }

    /// <summary>The variables a body or a lambda in it assigns, steps or takes a reference to.</summary>
    private static HashSet<IrLocal> Written(IrBlock body) {
      var written = new HashSet<IrLocal>();
      void Assigned(IrBlock block) {
        foreach (var assign in Flattened(block).OfType<IrAssign>())
          written.Add(assign.Local);
      }

      Assigned(body);
      foreach (var node in IrTree.Nodes(body)) {
        switch (node) {
          case IrStep { Target: IrLocalRef { Local: var stepped } }:
            written.Add(stepped);
            break;
          case IrRef { Place: IrLocalRef { Local: var referenced } }:
            written.Add(referenced);
            break;
          case IrBind bind:
            written.Add(bind.Local);
            break;
          case IrLambda lambda:
            Assigned(lambda.Body);
            break;
          case IrBlockValue block:
            Assigned(block.Body);
            break;
        }
      }

      return written;
    }

    /// <summary>Whether a call goes through a closure: every one but that of a lambda written where it is called.</summary>
    private bool IsClosureCall(IrInvoke invoke) => invoke.Callee is not IrLambda lambda || this._sites.ContainsKey(lambda);

    /// <summary>The expressions of function values: a closure made, a call of one, <c>null</c>, a test for it and identity; <see langword="null"/> for any other.</summary>
    private PbExpression? FunctionExpression(IrExpr expression) {
      switch (expression) {
        case IrLambda or IrFunctionRef or IrBoundMethod when this._sites.TryGetValue(expression, out var site):
          return this.Closure(site);
        case IrInvoke invoke when this.IsClosureCall(invoke):
          if (this.Invoke(invoke) is not var (caller, operands))
            return new PbInteger(0);
          return new PbCall(new PbName(caller), operands);
        case IrNull empty when empty.Type.IsFunction:
          return new PbInteger(0);
        case IrIsNull test when test.Value.Type.IsFunction:
          return new PbBinary(this.Expression(test.Value), "=", new PbInteger(0));
        case IrReferenceEquals same when same.Left.Type.IsFunction || same.Right.Type.IsFunction:
          var pair = this.Sequence([same.Left, same.Right]);
          return new PbBinary(pair[0], "=", pair[1]);
        default:
          return null;
      }
    }

    /// <summary>The call of a function value whose result is dropped; <see langword="false"/> for any other statement.</summary>
    private bool FunctionStatement(IrStmt statement) {
      if (statement is not IrExprStmt { Expression: IrInvoke invoke } || !this.IsClosureCall(invoke))
        return false;

      if (this.Invoke(invoke) is not var (caller, operands))
        return true;
      if (invoke.Type.Representation == IrType.Void)
        this._out.Add(new PbCallStatement(caller, operands));
      else
        this._out.Add(new PbAssign(new PbName(this.Temporary(invoke.Type, "discard")), new PbCall(new PbName(caller), operands)));
      return true;
    }

    /// <summary>
    /// A closure: what it captures - a bound method's receiver checked first - then a record of the
    /// pool with the tag of its place, then the captures in its slots.
    /// </summary>
    private PbExpression Closure(FunctionSite site) {
      var pool = this._pools[this._closure!];
      if (this.Shape(site.Value.Type.Signature!) is null)
        return this.Inexpressible($"a function value of the type {site.Value.Type}");

      var captured = new List<PbExpression>();
      switch (site.Value) {
        case IrLambda lambda:
          captured.AddRange(lambda.Captures.Select(capture => this.Expression(new IrLocalRef(capture))));
          break;
        case IrBoundMethod { Receiver: { } receiver }:
          if (!this.IsObjectType(receiver.Type))
            return this.Inexpressible($"the method '{((IrBoundMethod)site.Value).Method.Name}' of a {receiver.Type} as a value");
          var held = this.Checked(receiver, this.Expression(receiver));
          captured.Add(this.IsHeld(held) ? held : this.Kept(receiver.Type, held));
          break;
      }

      var handle = this.Kept(site.Value.Type, new PbCall(new PbName(pool.Allocator), [new PbInteger(site.Tag)]));
      for (var index = 0; index < captured.Count; ++index)
        this._out.Add(new PbAssign(this.FieldPlace(pool, site.Slots[index], handle), captured[index]));
      return handle;
    }

    /// <summary>Whether a place makes a closure: every one but a method bound to an object of no pool, which <see cref="Closure"/> refuses.</summary>
    private bool IsMade(FunctionSite site) => site.Value is not IrBoundMethod { Receiver: { } receiver } || this.IsObjectType(receiver.Type);

    /// <summary>A call of a function value: the value, then the arguments, then the procedure that calls what the closure's tag names, which raises error 91 for <c>null</c>.</summary>
    private (string Caller, List<PbExpression> Operands)? Invoke(IrInvoke invoke) {
      var signature = invoke.Callee.Type.Signature!;
      if (this._closure is null || this.Shape(signature) is not { } shape) {
        this.Inexpressible($"a call of a function value of the type {invoke.Callee.Type}");
        return null;
      }

      var operands = this.Sequence([invoke.Callee, .. invoke.Arguments]);
      for (var index = 0; index < invoke.Arguments.Count; ++index)
        if (invoke.Arguments[index].Type.IsArray)
          operands[index + 1] = this.Shared(invoke.Arguments[index], operands[index + 1], this.CrossedPlace(invoke.Arguments[index].Type));
      return (this.Caller(shape, signature).Name, operands);
    }

    /// <summary>What a call through a signature passes and returns, as PowerBASIC types - an array as the <c>LONG</c> of its handle; <see langword="null"/> for a type it has none of.</summary>
    private string? Shape(IrFunctionType signature) {
      var types = signature.Parameters.Append(signature.Result).Select(type => type.IsArray ? "LONG" : type.Representation == IrType.Void ? "" : this.StorageOf(type)).ToList();
      return types.Any(type => type is null) ? null : string.Join(",", types[..^1]) + "->" + types[^1];
    }

    /// <summary>The function a function value calls: a lambda's procedure, a function's or a method's; <see langword="null"/> for none.</summary>
    private string? TargetOf(FunctionSite site) => site.Value switch {
      IrLambda => site.Lifted,
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };

    /// <summary>The PowerBASIC type a caller passes or returns a value of a type as: a handle for an array.</summary>
    private PbTypeName PassedAs(IrType type) => type.IsArray ? new("LONG") : this.TypeName(type);

    /// <summary>
    /// The procedure that calls a function value of a shape: a <c>SELECT CASE</c> on the tag of the
    /// closure, each place of that shape calling its lambda with the captures from the slots, its
    /// function, or its method on the receiver; any other tag, 0 among them, raises error 91.
    /// </summary>
    private PbProcedure Caller(string shape, IrFunctionType signature) {
      if (this._callers.TryGetValue(shape, out var known))
        return known;

      var pool = this._pools[this._closure!];
      var isFunction = signature.Result.Representation != IrType.Void;
      var name = this.Take("PlyCall" + (this._callers.Count + 1)) + (isFunction ? SuffixOf(signature.Result.IsArray ? "LONG" : this.StorageOf(signature.Result)) : "");
      this._growing.Add(name);
      var parameters = new List<PbParameter> { new(true, "fn", new("LONG")) };
      parameters.AddRange(signature.Parameters.Select((type, index) => new PbParameter(true, $"a{index + 1}", this.PassedAs(type))));
      var passed = parameters.Skip(1).Select(parameter => (PbExpression)new PbName(parameter.Name)).ToList();
      var closure = new PbName("fn");

      PbStatement Call(string target, List<PbExpression> arguments) => isFunction
        ? new PbAssign(new PbName(name), arguments.Count == 0 ? new PbName(target) : new PbCall(new PbName(target), arguments))
        : new PbCallStatement(target, arguments);

      var cases = new List<PbCase>();
      foreach (var site in this._sites.Values.Where(site => this.Shape(site.Value.Type.Signature!) == shape && this.IsMade(site))) {
        var captured = site.Slots.Select(slot => this.FieldPlace(pool, slot, closure)).ToList();
        var call = site.Value switch {
          IrLambda => Call(this._functions[site.Lifted!], [.. captured, .. passed]),
          IrFunctionRef reference => Call(this._functions[reference.Function], passed),
          IrBoundMethod { Receiver: null } bound => Call(this._functions[bound.Method.Function], passed),
          IrBoundMethod bound when bound.Kind is IrMethodCallKind.Direct or IrMethodCallKind.Base || !bound.Method.IsVirtual && bound.Kind != IrMethodCallKind.Interface
            => Call(this._functions[bound.Method.Function], [.. captured, .. passed]),
          IrBoundMethod bound => Call(this.Dispatcher(bound.Method, bound.Receiver!.Type.Declaration!, this.PoolOf(bound.Receiver.Type)!).Name, [.. captured, .. passed]),
          _ => throw IrTree.Unknown(site.Value)
        };
        cases.Add(new PbCase([new PbCaseClause(new PbInteger(site.Tag))], [call]));
      }

      var procedure = new PbProcedure(name, parameters, isFunction ? this.PassedAs(signature.Result) : null, [
        new PbSelect(new PbCall(new PbName(pool.TagOf), [closure]), cases, [new PbError(new PbInteger(NullReferenceError))])
      ]) { IsHelper = true };
      return this._callers[shape] = procedure;
    }

  }

}
