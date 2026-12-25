using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>The helpers the module names, by key.</summary>
  private readonly HashSet<string> _helperKeys = new(StringComparer.Ordinal);

  /// <summary>Names a helper, which the module then declares.</summary>
  private VnName Helper(string key) => new(this.HelperName(key));

  private string HelperName(string key) {
    this._helperKeys.Add(key);
    return VbNetHelpers.NameOf(key);
  }

  /// <summary>The declarations of every helper named, with the helpers they call, in the order of <see cref="VbNetHelpers.Order"/>.</summary>
  private IEnumerable<VnMethod> HelperMethods() {
    var pending = new Stack<string>(this._helperKeys);
    while (pending.TryPop(out var key))
      foreach (var needed in VbNetHelpers.Needs(key))
        if (this._helperKeys.Add(needed))
          pending.Push(needed);

    // The equality of a structure compares the structures it holds with their own.
    for (var changed = true; changed;) {
      changed = false;
      foreach (var key in this._helperKeys.Where(key => key.StartsWith("PlyEquals:", StringComparison.Ordinal)).ToList())
        foreach (var field in this.StructOf(key).Fields)
          if (field.Type.Declaration is { } inner && ComparesByValue(field.Type) && this._helperKeys.Add(VbNetHelpers.EqualsOf(this._typeNames[inner])))
            changed = true;
    }

    int Rank(string key) => VbNetHelpers.Order.ToList().IndexOf(VbNetHelpers.NameOf(key));
    foreach (var key in this._helperKeys.OrderBy(Rank).ThenBy(key => key, StringComparer.Ordinal))
      foreach (var method in key.StartsWith("PlyEquals:", StringComparison.Ordinal) ? [this.EqualsHelper(key)] : VbNetHelpers.Declarations(key))
        yield return method;
  }

  /// <summary>The structure or the class of a record whose equality a key names.</summary>
  private IrTypeDeclaration StructOf(string key) {
    var name = key[(key.IndexOf(':') + 1)..];
    return this._typeNames.First(pair => pair.Value == name).Key;
  }

  private static bool ComparesByValue(IrType type) => type.IsStruct || type is { IsObject: true, ClassType.IsRecord: true };

  /// <summary>
  /// <c>PlyEquals(a, b)</c> of a structure: its fields in order, numbers and Booleans with <c>=</c>,
  /// floating-point numbers with <c>Equals</c> (a NaN equals a NaN, +0 equals -0), strings ordinally,
  /// structures and records with their own equality and arrays by identity. Two objects of a record
  /// class are equal as well when both are <c>Nothing</c>, and not when one is.
  /// </summary>
  private VnMethod EqualsHelper(string key) {
    var type = this.StructOf(key);
    var name = this._typeNames[type];
    var fields = type is IrClassType ? this.MembersOf(type).Names : null;
    string NameOf(IrField field) => fields is null ? this._fieldNames[field] : ((IrClassType)type).PropertyOf(field) is { } property ? (string)fields[property] : fields[field];
    VnExpression? test = null;
    foreach (var field in type.Fields) {
      VnExpression left = new VnMember(new VnName("a"), NameOf(field));
      VnExpression right = new VnMember(new VnName("b"), NameOf(field));
      VnExpression same = field.Type switch {
        _ when ComparesByValue(field.Type) => new VnInvoke(new VnName("PlyEquals"), [left, right]),
        { IsFloat: true } => new VnInvoke(new VnMember(left, "Equals"), [right]),
        // An optional field is one of a number or a truth value, equal where both are none or hold equal values.
        { IsOptional: true } => new VnInvoke(new VnName("System.Nullable.Equals"), [left, right]),
        { IsString: true } => new VnInvoke(new VnName("System.String.Equals"), [left, right]),
        var reference when reference.IsArray || reference.IsObject => new VnBinary(left, "Is", right),
        _ => new VnBinary(left, "=", right)
      };
      test = test is null ? same : new VnBinary(test, "AndAlso", same);
    }

    if (type is IrClassType) {
      static VnBinary Holds(string side) => new(new VnName(side), "IsNot", new VnLiteral("Nothing"));
      var both = new VnBinary(Holds("a"), "AndAlso", Holds("b"));
      test = new VnBinary(new VnBinary(new VnName("a"), "Is", new VnName("b")), "OrElse", test is null ? both : new VnBinary(both, "AndAlso", test));
    }

    return new VnMethod("Private", "PlyEquals", [new("a", name), new("b", name)], "Boolean", [new VnReturn(test ?? new VnLiteral("True"))]);
  }

}
