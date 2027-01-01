using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The forms of what is passed by reference (#3518): a C++ reference names the place itself, so the place and the
/// parameter have one form. The array or the object the place is in lives as long as the call.
/// </summary>
internal sealed partial class CppForms {

  /// <summary>The places passed by reference, and to which parameter of which function.</summary>
  private readonly List<(string Function, IrExpr Place, string Called, int Parameter)> _bound = [];

  /// <summary>Whether an expression is a place of C++ a reference may name, not a value that ends with the expression.</summary>
  /// <param name="expression">The expression.</param>
  public static bool IsLasting(IrExpr expression) => expression switch {
    IrLocalRef or IrGlobalRef or IrRefLoad => true,
    IrFieldLoad load => load.Target.Type.IsObject || IsLasting(load.Target),
    IrArrayLoad load => IsLasting(load.Array),
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } load => IsLasting(load.Arguments[0]),
    _ => false
  };

  /// <summary>An argument for a parameter passed by reference: a place, or a value passed <c>in</c>, of which the call reads a copy.</summary>
  private void PassReference(IrExpr argument, IrFunction called, int index) {
    var parameter = called.Parameters[index];
    var form = this.Of(called.Name, parameter);
    if (argument is not IrRef { Place: var place }) {
      this.Give(argument, form);
      return;
    }

    this.Bind(place, form, parameter.Mode != IrLocalMode.In);
    this._bound.Add((this._function, place, called.Name, index));
  }

  /// <summary>A reference is bound to a place.</summary>
  private void Bind(IrExpr place, CppForm? reference, bool isWritten) {
    Unite(reference, this.Visit(place));
    foreach (var part in CppReferences.Parts(place))
      this.Visit(part);
    // An array that ends with the expression is held by its pointer until the call returns.
    if (CppReferences.Holder(place) is { Type.IsArray: true } array && !IsLasting(array))
      this.Visit(array)!.Mark(CppUse.Identity);
    if (!isWritten)
      return;

    switch (place) {
      case IrLocalRef { Local: var local }:
        this.Replace(local);
        this._places.Replace(this._function, local);
        break;
      case IrGlobalRef { Global: var global }:
        this.Of(global)?.MarkContainers(CppUse.Replaced);
        this._places.Replace(global);
        break;
      case IrArrayLoad load:
        // A view has no form of its own (#4504): the array it is made of has one, which counts as written where the view is made.
        this.Visit(load.Array)?.Element?.MarkContainers(CppUse.Replaced);
        this.Write(load.Array);
        break;
      case IrFieldLoad load:
        this.WriteThrough(load.Target);
        this.Of(load.Field)?.MarkContainers(load.Target.Type.IsObject ? CppUse.Replaced : CppUse.Replaced | CppUse.Copied);
        this._places.Replace(load.Field);
        break;
    }
  }

  /// <summary>An array a call may let go while it has a reference to one of its elements is shared, so that the call can hold it.</summary>
  /// <returns>Whether that was not known.</returns>
  private bool ShareBound() {
    var changed = false;
    foreach (var (function, place, called, _) in this._bound)
      if (CppReferences.Holder(place) is { } holder && CppForm.IsContainer(holder.Type) && this.MayBeReplaced(function, holder, called))
        changed |= this.Of(function, holder)!.Mark(CppUse.Lent | CppUse.Replaced);
    return changed;
  }

  /// <summary>Whether a function passes a variable by a reference that writes.</summary>
  private bool IsPassedForWriting(IrFunction function, IrLocal local) => IrTree.Nodes(function.Body).OfType<IrCall>().Any(call
    => call.Arguments.Index().Any(argument => argument.Item is IrRef reference && IrReferences.Root(reference.Place) == local
      && this._functions[call.Function].Parameters[argument.Index].Mode != IrLocalMode.In));

}
