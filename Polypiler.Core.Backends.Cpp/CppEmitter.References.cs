using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// Parameters passed by reference (#3518, ADR 0013): <c>std::int32_t&amp;</c> for <c>ref</c> and <c>out</c>,
  /// <c>const std::int32_t&amp;</c> for <c>in</c>. The argument is the place itself, which C++ evaluates and the
  /// helpers check once, where it stands.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>The place a reference names, as an lvalue of C++.</summary>
    /// <param name="place">The place.</param>
    /// <param name="called">The function that takes the reference; <see langword="null"/> for a variable that holds it.</param>
    private string EmitPlace(IrExpr place, string? called) {
      switch (place) {
        case IrCollection:
          return this.ReportUnsupportedConstruct("reference to an element of a list");
        // std::vector<bool> packs its elements into bits, which no reference names.
        case IrArrayLoad { Type.Representation: var element } when element == IrType.Bool:
          return this.ReportUnsupportedConstruct("reference to an element of an array of bool");
        case IrArrayLoad load when this.KnownElement(load.Array, load.Index) is { } element:
          return element;
        case IrArrayLoad load:
          this.UseHelper(CppHelpers.ArrayAt);
          return $"{CppHelpers.ArrayAt}({CppText.Alone(this.EmitHolder(load.Array, called))}, {this.EmitAlone(load.Index)})";
        case IrFieldLoad { Target.Type.IsObject: true } load when this.LetsGo(load.Target, called):
          return $"{this.EmitPresent(load.Target, this.EmitCallee(load.Target, called))}->{this._fieldNames[load.Field]}";
        case IrFieldLoad { Target.Type.IsObject: false } load:
          return CppText.Member(this.EmitPlace(load.Target, called), this._fieldNames[load.Field]);
        default:
          return this.EmitAlone(place);
      }
    }

    /// <summary>Whether a call may let go the object or the array of a place it has a reference to.</summary>
    private bool LetsGo(IrExpr holder, string? called) => called is not null && this._forms.MayBeLetGo(this.FunctionName, holder, called);

    /// <summary>The array of a place; a copy of its pointer, which lives until the call has returned, where the call may let it go.</summary>
    private string EmitHolder(IrExpr array, string? called) {
      if (this.FormOf(array) is not { IsShared: true } form || !this.LetsGo(array, called))
        return this.EmitHeld(array);

      var held = $"{this.TypeOf(array)}({this.EmitAlone(array)})";
      if (!form.MayBeNull || this.IsPresent(array))
        return $"(*{held})";

      this.UseHelper(CppHelpers.Deref);
      return $"{CppHelpers.Deref}({held})";
    }

    /// <summary>The argument for a parameter passed by reference: the place, or a value passed <c>in</c>, a copy where it is read from a place.</summary>
    private string EmitReference(IrExpr argument, string called) => argument switch {
      IrRef reference => this.EmitPlace(reference.Place, called),
      _ when this.IsPlace(argument) => $"{this.TypeOf(argument)}({this.EmitAlone(argument)})",
      _ => this.EmitGiven(argument)
    };

    /// <summary>The type of a variable that is a reference to a row (#4075).</summary>
    private string RowReference(IrLocal local) => IsWritten(this._forms.Of(this.FunctionName, local)) ? "auto&" : "const auto&";

    /// <summary>Whether a container, or one in its own storage, is written; what a shared pointer points to is not part of it.</summary>
    private static bool IsWritten(CppForm? form) => form is { IsShared: false } && (form.IsWritten || (CppForm.IsContainer(form.Type) && IsWritten(form.Element)));

    /// <summary>The declaration of a variable that holds an operand: a value, or a reference bound where it stands.</summary>
    private string EmitHeldVariable(IrLocal local, IrExpr value) => value is IrRef reference
      ? $"{this.TypeOf(local)}& {this.LocalName(local)} = {this.EmitPlace(reference.Place, null)}"
      : $"{this.TypeOf(local)} {this.LocalName(local)} = {CppText.Alone(this.HeldValue(local, value))}";

  }

}
