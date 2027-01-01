using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Data classes, pairs, triples and data objects as values for callers in other languages (#2599): each
/// class names the functions Kotlin's comparisons and texts of it call (<see cref="IrClassType.DefineValue"/>),
/// so that a target makes them the class's own equality and text, as C#'s <c>Equals</c>,
/// <c>GetHashCode</c> and <c>ToString</c>. A data class's equality compares the primary constructor's
/// properties as Kotlin's <c>equals</c> does; a data object's stays identity and its text is its name.
/// A class that declares <c>equals</c>, <c>hashCode</c> or <c>toString</c> itself calls them (#2834); a text the
/// JVM writes as no translation can (an array's) keeps the target's own.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Values

  /// <summary>
  /// Gives every data class, pair, triple and data object of the module its value, once its bodies are lowered; a group
  /// of a match is the library's, whose equality the module has only where it compares two (#3865).
  /// </summary>
  private void DefineValues() {
    foreach (var container in this._byType.Values.ToList()) {
      if (container.Failed || container.Type is not { HasMembers: true, HasValue: false } type || this.IsGroup(IrType.Object(type)))
        continue;

      var self = IrType.Object(type);
      var own = this.OwnValue(type);
      if (this.DataClassOf(self) is { } data) {
        var equality = this.AnyMember(self, "equals") is not null ? own!.Value.Equality : this.Attempted(() => this.DataEquals(data));
        IReadOnlyList<IrField> fields = equality is null ? [] : [.. data.Class!.Constructor!.Select(parameter => data.Members[parameter.Name].Field!).Where(field => this.Hashed(field.Type))];
        var text = this.AnyMember(self, "toString") is not null ? own!.Value.Text : this.Attempted(() => this.DataTextFunction(data, data.Class!));
        type.DefineValue(equality, fields, text, own?.Hash);
      } else if (own is { } value) {
        type.DefineValue(value.Equality, [], value.Text, value.Hash);
      } else if (this.DataObjectOf(self) is { } named) {
        type.DefineValue(null, [], this.DataObjectText(named));
      }
    }
  }

  /// <summary>
  /// Whether two equal values of a property's type hold the same number, characters, reference or equal
  /// object, from which a hash code may be computed: not a collection, a progression, a <c>Properties</c> or a buffer, which
  /// Kotlin compares by their contents, nor a file, a byte order, a charset or a <c>NodeList</c>, of which two may stand for one of the JDK's.
  /// </summary>
  private bool Hashed(IrType type) => (type.IsOptional ? type.Underlying! : type) is var value && !value.IsCollection && !this.IsProgression(value) && !this.IsJavaProperties(value) && !this.IsByteBuffer(value) && !this.IsBufferView(value) && !this.IsNamedValue(value) && !this.IsNodeList(value);

  /// <summary>The name a step gives, or <see langword="null"/> where it is refused; the helpers it made on the way are dropped with it.</summary>
  private string? Attempted(System.Func<string> step) {
    var before = this._helpers.Keys.ToHashSet(System.StringComparer.Ordinal);
    try {
      return step();
    } catch (KotlinRefusal) {
      foreach (var made in this._helpers.Keys.Where(name => !before.Contains(name)).ToList())
        this._helpers.Remove(made);

      return null;
    }
  }

  #endregion

}
