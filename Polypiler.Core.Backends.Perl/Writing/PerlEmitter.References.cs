using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  // Parameters passed by reference (#3042, ADR 0013): references to scalars, `my ($data, $pos) = @_; … $$pos …`, called
  // `_next($data, \$pos)`. The array, the index and the object of a place are evaluated and checked where the reference is made.
  private sealed partial class Writer {

    private Dictionary<string, IrFunction>? _calledFunctions;

    /// <summary>The arguments of a call: a value for a parameter passed <c>in</c> is a reference to a copy of it.</summary>
    private IEnumerable<string> EmitArguments(IrCall call) {
      this._calledFunctions ??= this._module.Functions.GroupBy(function => function.Name).ToDictionary(group => group.Key, group => group.First());
      var parameters = this._calledFunctions.GetValueOrDefault(call.Function)?.Parameters;
      return call.Arguments.Select((argument, index) => argument is not IrRef && parameters?.ElementAtOrDefault(index) is { IsReference: true } ? this.EmitCopy(argument) : this.EmitExpr(argument));
    }

    private string EmitCopy(IrExpr value)
      => value is IrConst or IrStrConst ? "\\" + this.EmitExpr(value) : $"\\do {{ my $_r = {this.CopyIfStruct(value.Type, this.EmitExpr(value))} }}";

    /// <summary>The reference to a place: <c>\$x</c>, <c>\$a->[$i]</c>, <c>\$o->{f}</c>; one passed on is the reference it is.</summary>
    private string EmitReference(IrExpr place) => place switch {
      IrRefLoad forwarded => this.LocalName(forwarded.Reference),
      IrLocalRef or IrGlobalRef => "\\" + this.EmitExpr(place),
      IrArrayLoad load => this.EmitElementReference(load),
      IrFieldLoad { Target.Type.IsObject: true } load => this.EmitObjectFieldReference(load),
      IrFieldLoad load when this.IsNamedStruct(load.Target) => $"\\{this.EmitExpr(load.Target)}->{{{this.FieldKey(load.Field)}}}",
      IrFieldLoad load => $"do {{ my $_p = {this.EmitReference(load.Target)}; \\$$_p->{{{this.FieldKey(load.Field)}}} }}",
      _ => this.UnsupportedOp("reference to an element of a list")
    };

    private string EmitElementReference(IrArrayLoad load) {
      var arr = this.EmitExpr(load.Array);
      var idx = this.EmitExpr(load.Index);
      if (load.Array.Type.IsView)
        return $"do {{ my ($_v, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= $_v->[2]; \\$_v->[0]->[$_v->[1] + $_i] }}";
      // The length is read first: perl traps the one of an array that is undef, and $# would make that array.
      if (this.IsStringBytes(load.Array.Type))
        return $"do {{ my ($_b, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i >= length($$_b) || $_i < 0; \\vec($$_b, $_i, 8) }}";
      if (IsPlain(arr) && IsPlain(idx))
        return $"({idx} < @{{{arr}}} && {idx} >= 0 ? \\{arr}->[{idx}] : die \"IndexOutOfRange: index {idx}\\n\")";
      return $"do {{ my ($_a, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i >= @$_a || $_i < 0; \\$_a->[$_i] }}";
    }

    private string EmitObjectFieldReference(IrFieldLoad load) {
      var owner = load.Target.Type.ClassType!.OwnerOf(load.Field)!;
      if (this._profile.ObjectModel == PerlObjectModel.InsideOut && !ReferenceEquals(this._currentClass, owner))
        return this.UnsupportedOp("reference to a field of another class in the inside-out object model");

      string slot(string target) => this._profile.ObjectModel switch {
        PerlObjectModel.InsideOut => InsideOutHashElement(load.Field, this.InsideOutKey(target)),
        PerlObjectModel.Moose => $"{target}->{{'{this.MooseAttrName(load.Field)}'}}",
        _ => $"{target}->{{{this.FieldKey(load.Field)}}}"
      };
      var target = this.EmitExpr(load.Target);
      return this.IsReceiver(load.Target) ? "\\" + slot(target) : $"do {{ my $_o = {target}; die \"NullReference: null object\\n\" unless defined $_o; \\{slot("$_o")} }}";
    }

    /// <summary>Whether a struct is the value of a variable or of a parameter passed by reference, whose hash its text names.</summary>
    private bool IsNamedStruct(IrExpr target) => target is IrLocalRef or IrGlobalRef or IrRefLoad && !this._held.Contains(target);

    /// <summary>
    /// The hash a field of a struct is read or written in: of an element or of a field the one that is there, as a load of the
    /// struct itself is a copy.
    /// </summary>
    private string EmitStruct(IrExpr target)
      => target is IrArrayLoad or IrFieldLoad && !this._held.Contains(target) && IsInPlace(target) ? $"${{{Deref(this.EmitReference(target))}}}" : this.EmitExpr(target);

    /// <summary>Whether a struct lies in an array, an object or a variable, and not in a list or in a value a call returns.</summary>
    private static bool IsInPlace(IrExpr place) => place switch {
      IrFieldLoad { Target.Type.IsObject: false } load => IsInPlace(load.Target),
      IrCollection => false,
      _ => IrReferences.IsPlace(place)
    };

    /// <summary>Whether a block passes a variable, or a field of the struct in it, by reference: a call may write it.</summary>
    private static bool IsPassed(IrBlock block, IrLocal local)
      => block.Statements.SelectMany(IrTree.Nodes).Any(node => node is IrRef reference && IrReferences.Root(reference.Place) == local);

    /// <summary>Whether a block passes an element of an array by reference.</summary>
    private static bool PassesElement(IrBlock block, IrLocal array) {
      static IrExpr element(IrExpr place) => place is IrFieldLoad { Target.Type.IsObject: false } load ? element(load.Target) : place;
      return block.Statements.SelectMany(IrTree.Nodes).Any(node => node is IrRef reference && element(reference.Place) is IrArrayLoad { Array: IrLocalRef read } && read.Local == array);
    }

    /// <summary>
    /// The ranges of the variables of a function; none where it passes one of them by reference, which a call may write
    /// while the analysis sees no assignment of it.
    /// </summary>
    private static RangeAnalysis? RangesOf(IrFunction function)
      => function.Body.Statements.SelectMany(IrTree.Nodes).Any(node => node is IrRef reference && IrReferences.Root(reference.Place) is { IsReference: false }) ? null : new RangeAnalysis(function);

  }

}
