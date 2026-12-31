using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The frozen Arrays a module hands to code outside it, and the writes that are safe only while that code cannot write them back (#3753):
/// a JavaScript Array <c>Object.freeze</c> froze that a field, a global or the result of a function lets out. Outside code - the target
/// language's caller - can then pass one back into a parameter the module writes through, where JavaScript throws. Every write listed is
/// made as written. A backend that gives every marked place a read-only type at the boundary closes that route; any other backend warns of
/// each write, whose frozen case it does not enforce.
/// </summary>
/// <param name="Fields">The fields of the module's types that may let a frozen Array out, at any level of their elements.</param>
/// <param name="Globals">The globals and static fields that may.</param>
/// <param name="Constants">The constants that may, as an exported table frozen where it is declared.</param>
/// <param name="Results">The names of the functions whose result may.</param>
/// <param name="Writes">
/// The warnings of the writes that only an Array outside code passed back could make throw, each naming the Array written; a backend that
/// does not type the boundary reports them.
/// </param>
public sealed record IrFrozenBoundary(IReadOnlyList<IrField> Fields, IReadOnlyList<IrGlobal> Globals, IReadOnlyList<IrModuleConst> Constants, IReadOnlyList<string> Results, IReadOnlyList<Diagnostic> Writes) {

  /// <summary>A module that lets no frozen Array out.</summary>
  public static IrFrozenBoundary None { get; } = new([], [], [], [], []);

  /// <summary>Whether the module marks nothing and lists no write.</summary>
  public bool IsEmpty => this.Fields.Count == 0 && this.Globals.Count == 0 && this.Constants.Count == 0 && this.Results.Count == 0 && this.Writes.Count == 0;

  /// <summary>Whether a field is marked.</summary>
  /// <param name="field">The field.</param>
  public bool Marks(IrField field) => this.Fields.Contains(field, ReferenceEqualityComparer.Instance);

  /// <summary>Whether a global or a static field is marked.</summary>
  /// <param name="global">The global.</param>
  public bool Marks(IrGlobal global) => this.Globals.Contains(global, ReferenceEqualityComparer.Instance);

  /// <summary>Whether a constant is marked.</summary>
  /// <param name="constant">The constant.</param>
  public bool Marks(IrModuleConst constant) => this.Constants.Contains(constant, ReferenceEqualityComparer.Instance);

  /// <summary>Whether the result of a function is marked.</summary>
  /// <param name="function">The function.</param>
  public bool Marks(IrFunction function) => this.Results.Contains(function.Name);

  /// <summary>
  /// What a backend reports of a module: nothing where it types every marked place read-only, the warnings of the writes listed where it
  /// does not.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="honoured">Whether the backend gives every marked place a read-only type.</param>
  /// <returns>The warnings; empty where there is none to report.</returns>
  public static IReadOnlyList<Diagnostic> Warnings(IrModule module, bool honoured) => honoured ? [] : module.FrozenBoundary.Writes;

  /// <summary>Whether a type holds an Array, or none: the only values a mark may name.</summary>
  /// <param name="type">The type.</param>
  public static bool Holds(IrType type) => type.IsArray || type.IsList || type is { IsOptional: true, Underlying: { } underlying } && (underlying.IsArray || underlying.IsList);

  /// <summary>The text of the marks and the writes, for the note a frontend gives of them: empty where the module has none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>One line naming each marked place and each write.</returns>
  public static string Describe(IrModule module) {
    var boundary = module.FrozenBoundary;
    if (boundary.IsEmpty)
      return "";

    var owners = module.Types.Where(type => type.IsDefined).SelectMany(type => type.Fields.Select(field => (Field: field, Owner: type.Name))).ToList();
    var marked = boundary.Fields.Select(field => $"field {owners.FirstOrDefault(owned => ReferenceEquals(owned.Field, field)).Owner ?? "?"}.{field.Name}")
      .Concat(boundary.Globals.Select(global => $"global {global.Name}"))
      .Concat(boundary.Constants.Select(constant => $"constant {constant.Name}"))
      .Concat(boundary.Results.Select(result => $"result of {result}"));
    var writes = boundary.Writes.Select(write => $"{write.Message} at {write.File}({write.Line},{write.Column})").ToList();
    return $"read-only at the boundary: {string.Join(", ", marked)}{(writes.Count == 0 ? "" : $"; writes safe only so: {string.Join(", ", writes)}")}";
  }

}
