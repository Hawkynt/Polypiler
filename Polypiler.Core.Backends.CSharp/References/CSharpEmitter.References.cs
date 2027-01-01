using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// References to storage (ADR 0013, #1997 step 2) as C# writes them: a parameter passed by reference with
/// <c>ref</c>, <c>out</c> or <c>in</c>, its argument as <c>ref a[i]</c>, <c>out x</c> or <c>in o.f</c>, and
/// every read and write through it as the parameter's name. A reference local is written as its place
/// (<see cref="Polypiler.Core.Legalize.ReferenceLegalization.PlaceForm"/>). A reference to an element of a
/// list has no C# form (CS0206), and <c>in</c> needs C# 7.2; both are refused by name.
/// </summary>
public static partial class CSharpEmitter {

  /// <summary>The language version that introduced <c>in</c> parameters.</summary>
  private static readonly Version _inParameters = new(7, 2);

  /// <summary>The keyword of a parameter passed by reference, or none for one passed by value.</summary>
  private static string? Keyword(IrLocalMode mode) => mode switch {
    IrLocalMode.Ref => "ref",
    IrLocalMode.Out => "out",
    IrLocalMode.In => "in",
    _ => null
  };

  /// <summary>Why the references of a module cannot be written in a profile: by function, a reference to an element of a list and an <c>in</c> parameter before C# 7.2.</summary>
  private static IReadOnlyList<Diagnostic> ReferenceRefusals(IrModule module, CSharpProfile profile) {
    var refusals = new List<Diagnostic>();
    foreach (var function in module.Functions.Where(IrReferences.Uses)) {
      if (IrTree.Nodes(function.Body).OfType<IrRef>().Any(reference => ListElement(reference.Place)))
        refusals.Add(InexpressibleDescriptor.At($"'reference to an element of a list' cannot be expressed in C# profile '{profile.Name}'") with { Cause = $"function {function.Name}" });

      if (profile.LanguageVersion < _inParameters && function.Parameters.Any(parameter => parameter.Mode == IrLocalMode.In))
        refusals.Add(InexpressibleDescriptor.At($"'in parameter' cannot be expressed in C# profile '{profile.Name}'") with { Cause = $"function {function.Name}" });
    }

    return refusals;
  }

  /// <summary>Whether a place is, or lies in, an element of a list.</summary>
  private static bool ListElement(IrExpr place) => place switch {
    IrCollection { Op: IrCollectionOp.ListGet } => true,
    IrFieldLoad { Target.Type.IsObject: false } load => ListElement(load.Target),
    _ => false
  };

  private sealed partial class Writer {

    /// <summary>An argument of a call of a function of the class: a place passed by reference with the keyword of the callee's parameter.</summary>
    private CsExpression Passed(IrCall call, IrExpr argument, int index) {
      if (argument is IrNull { Type.IsArray: true } && this.IsOverloaded(call.Function))
        return new CsCast(new CsType(this.TypeName(argument.Type)), new CsNullLiteral()) { Type = argument.Type };
      if (argument is not IrRef reference)
        return this.Stored(argument);

      var mode = this._module.Functions.First(function => function.Name == call.Function).Parameters[index].Mode;
      return new CsOutArgument(this.Text(reference.Place)) { Keyword = Keyword(mode)! };
    }

    /// <summary>Whether another function shares the C# name of one, a copy for another kind of array, between which a bare null does not choose.</summary>
    private bool IsOverloaded(string function) {
      var spelled = this.Spelled(function);
      return this._module.Functions.Any(other => other.Name != function && this.Spelled(other.Name) == spelled);
    }

  }

}
