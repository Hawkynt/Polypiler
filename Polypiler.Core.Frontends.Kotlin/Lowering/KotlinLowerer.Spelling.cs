using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  /// <summary>
  /// A type as Kotlin writes it, for a diagnostic. A type Kotlin has no name for keeps the IR's. A
  /// <c>Char</c> is the <c>u16</c> of its code unit: where the files name a <c>UShort</c>, only its value tells the
  /// two apart (<see cref="Spelled(IrExpr)"/>), so that a type alone names both, and an element of a collection is a
  /// <c>UShort</c>. An array of them is a <c>CharArray</c>, as the subset has no other.
  /// </summary>
  private string Spelled(IrType type) => type.Kind switch {
    IrTypeKind.U16 => this.NamesUShort ? "Char or UShort" : "Char",
    _ when type.IsOptional => type.Underlying == IrType.U16 && this.NamesUShort ? "Char? or UShort?" : this.Spelled(type.Underlying!) + "?",
    IrTypeKind.List => $"List<{this.SpelledPart(type.Element!)}>",
    IrTypeKind.Set => $"Set<{this.SpelledPart(type.Element!)}>",
    IrTypeKind.Map => $"Map<{this.SpelledPart(type.Key!)}, {this.SpelledPart(type.Element!)}>",
    _ when type.IsArray => type.Element == IrType.U16 ? "CharArray"
      : type.Element is { IsNumeric: true } or { Kind: IrTypeKind.Bool } ? this.Spelled(type.Element) + "Array"
      : $"Array<{this.Spelled(type.Element!)}>",
    _ when type.Signature is { } signature => $"({string.Join(", ", signature.Parameters.Select(this.Spelled))}) -> {this.Spelled(signature.Result)}",
    _ when type == IrExceptionClass.Reference => "Throwable",
    _ when this.ResultValue(type) is { } value => $"Result<{this.Spelled(value)}>",
    _ when this.ContainerOf(type) is { } container => this.IsTuple(container)
      ? $"{(this._entries.Contains(container) ? "Map.Entry" : container.Name)}<{string.Join(", ", container.Fields.Select(field => this.SpelledPart(field.Type)))}>"
      : container.Name,
    _ => ScalarName(type) ?? type.ToString()
  };

  /// <summary>The type of a value as Kotlin writes it, for a diagnostic: <c>Char</c> where the value is known to be a character.</summary>
  private string Spelled(IrExpr value)
    => !this.IsChar(value) ? this.SpelledPart(value.Type) : value.Type.IsOptional ? "Char?" : "Char";

  /// <summary>The type of an element of a collection or of a value that is no character, whose <c>u16</c> is a <c>UShort</c> where the files name one.</summary>
  private string SpelledPart(IrType type)
    => !this.NamesUShort ? this.Spelled(type) : type == IrType.U16 ? "UShort" : type.IsOptional && type.Underlying == IrType.U16 ? "UShort?" : this.Spelled(type);

  /// <summary>A type as Kotlin writes it, after the article its name takes.</summary>
  private string An(IrType type) => WithArticle(this.Spelled(type));

  /// <summary>The type of a value as Kotlin writes it, after the article its name takes.</summary>
  private string An(IrExpr value) => WithArticle(this.Spelled(value));

  /// <summary>A name after <c>an</c> where it starts with the sound of a vowel, else after <c>a</c>: <c>an Int</c>, <c>a UInt</c>.</summary>
  private static string WithArticle(string name) => (name[0] is 'A' or 'E' or 'I' or 'O' ? "an " : "a ") + name;

  /// <summary>The name of a scalar type of Kotlin, or <see langword="null"/> for any other type.</summary>
  private static string? ScalarName(IrType type) => type.Kind switch {
    IrTypeKind.I8 => "Byte",
    IrTypeKind.I16 => "Short",
    IrTypeKind.I32 => "Int",
    IrTypeKind.I64 => "Long",
    IrTypeKind.U8 => "UByte",
    IrTypeKind.U32 => "UInt",
    IrTypeKind.U64 => "ULong",
    IrTypeKind.F32 => "Float",
    IrTypeKind.F64 => "Double",
    IrTypeKind.Bool => "Boolean",
    IrTypeKind.Void => "Unit",
    _ => type.IsString ? "String" : null
  };

}
