using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoBigWords {

  /// <summary>The copies of exported methods (#3979), and the public functions that are calls of their copies (#3980).</summary>
  private sealed partial class Calls {

    /// <summary>The methods a copy may be made of, by the names of their functions.</summary>
    private readonly Dictionary<string, IrMethod> _methods = new(StringComparer.Ordinal);

    /// <summary>The copies made, by the methods they are made of.</summary>
    private readonly Dictionary<IrMethod, IrMethod> _methodCopies = new(ReferenceEqualityComparer.Instance);

    /// <summary>Finds the methods nothing but their name selects, of classes that can be declared anew.</summary>
    private void Extend(IEnumerable<IrClassType> classes) {
      foreach (var type in classes.Where(type => !type.IsLibrary))
        foreach (var method in type.Methods.Where(method => method is { IsVirtual: false, Kind: IrMethodKind.Method, Implements.Count: 0, IsSpecialisation: false }))
          if (this.Functions[method.Function] is { Origin: null } function && function.Parameters.Select(parameter => parameter.Type).Append(function.ReturnType).Any(IsFollowed))
            this._methods.Add(method.Function, method);
      var candidates = this._methods.Values.ToHashSet(ReferenceEqualityComparer.Instance);
      if (candidates.Count > 0 && !GoRetypedClasses.CanChange(this._module, _ => false, candidates.Contains))
        this._methods.Clear();
    }

    /// <summary>Makes the copy of a method one of the same class under the name of its function.</summary>
    private void Name(string function, Body copy) {
      if (this._methods.TryGetValue(function, out var method))
        this._methodCopies.Add(method, copy.Method = method with { Name = method.Name + copy.Name[function.Length..], Function = copy.Name, Visibility = IrVisibility.Internal });
    }

    /// <summary>The module without the copies nothing calls: only the copy of a function that has none in the end does, or all calls are operators.</summary>
    private IrModule WithoutIdle(IrModule module, IEnumerable<IrFunction> initializers) {
      var idle = this._copies.Values.Where(copy => copy.IsChanged).Select(copy => copy.Name).ToHashSet(StringComparer.Ordinal);
      var functions = module.Functions.Where(function => idle.Contains(function.Name)).ToDictionary(function => function.Name, StringComparer.Ordinal);
      var pending = new Queue<IrFunction>(module.Functions.Where(function => !idle.Contains(function.Name)).Concat(initializers));
      while (pending.TryDequeue(out var function))
        foreach (var name in IrTree.Nodes(function.Body).Select(DirectName).OfType<string>().Where(idle.Remove))
          pending.Enqueue(functions[name]);

      foreach (var method in this._methodCopies.Where(pair => idle.Contains(pair.Value.Function)).Select(pair => pair.Key).ToList())
        this._methodCopies.Remove(method);
      return idle.Count == 0 ? module : module with { Functions = [.. module.Functions.Where(function => !idle.Contains(function.Name))] };
    }

    /// <summary>A function that hands what it is given to a function of its own name, which is its copy.</summary>
    private IrFunction Short(IrFunction function) {
      IReadOnlyList<IrExpr> arguments = [.. function.Parameters.Select(parameter => new IrLocalRef(parameter))];
      IrExpr call = !this._methods.TryGetValue(function.Name, out var method) ? new IrCall(function.Name, function.ReturnType, arguments)
        : method.IsStatic ? new IrMethodCall(function.ReturnType, method, null, arguments)
        : new IrMethodCall(function.ReturnType, method, arguments[0], [.. arguments.Skip(1)]);
      return function with { Locals = [], Body = new([function.ReturnType == IrType.Void ? new IrExprStmt(call) : new IrReturn(call)]) };
    }

  }

}
