using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The kinds of <see cref="TypeScriptType"/>.</summary>
public enum TypeScriptTypeKind {

  /// <summary>A keyword type: <c>number</c>, <c>bigint</c>, <c>boolean</c>, <c>string</c>, <c>void</c>, <c>undefined</c>, <c>null</c>, <c>any</c>, <c>unknown</c>, …</summary>
  Keyword,

  /// <summary>One of the typed arrays, such as <c>Uint8Array</c>, by <see cref="TypeScriptType.Name"/>.</summary>
  TypedArray,

  /// <summary><c>T[]</c>, <c>readonly T[]</c>, <c>Array&lt;T&gt;</c> or <c>ReadonlyArray&lt;T&gt;</c>; the element is the only element.</summary>
  Array,

  /// <summary>A tuple type <c>[A, B]</c>.</summary>
  Tuple,

  /// <summary>An object type or an interface, with its members in declaration order.</summary>
  Object,

  /// <summary>A union <c>A | B</c>.</summary>
  Union,

  /// <summary>A function type; its parameters and result are <see cref="TypeScriptType.Function"/>.</summary>
  Function,

  /// <summary>A literal type such as <c>"a"</c>, <c>1</c> or <c>true</c>.</summary>
  Literal,

  /// <summary>A name the declarations do not resolve, or any other type, by its text.</summary>
  Other

}

/// <summary>A TypeScript type as a declaration file states it.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Name">The keyword, the typed array, the literal or the text of an other type; empty for the structural kinds.</param>
/// <param name="Elements">The element of an array, the elements of a tuple, the alternatives of a union.</param>
/// <param name="Members">The members of an object type.</param>
/// <param name="Function">The signature of a function type.</param>
public sealed record TypeScriptType(TypeScriptTypeKind Kind, string Name, IReadOnlyList<TypeScriptType> Elements, IReadOnlyList<TypeScriptMember> Members, TypeScriptDeclaration? Function = null) {

  /// <summary>A type of a kind that carries a name only.</summary>
  public static TypeScriptType Named(TypeScriptTypeKind kind, string name) => new(kind, name, [], []);

  /// <summary>Whether the type is <c>null</c> or <c>undefined</c>.</summary>
  public bool IsNullish => this.Kind == TypeScriptTypeKind.Keyword && this.Name is "null" or "undefined";

  /// <inheritdoc />
  public override string ToString() => this.Kind switch {
    TypeScriptTypeKind.Array => Grouped(this.Elements[0]) + "[]",
    TypeScriptTypeKind.Tuple => "[" + string.Join(", ", this.Elements) + "]",
    TypeScriptTypeKind.Object => "{ " + string.Concat(this.Members.Select(member => $"{member.Name}{(member.Optional ? "?" : "")}: {member.Type}; ")) + "}",
    TypeScriptTypeKind.Union => string.Join(" | ", this.Elements),
    TypeScriptTypeKind.Function => "(" + string.Join(", ", this.Function!.Parameters) + ") => " + this.Function.Result.ToString(),
    _ => this.Name
  };

  private static string Grouped(TypeScriptType type) => type.Kind is TypeScriptTypeKind.Union or TypeScriptTypeKind.Function ? $"({type})" : type.ToString();

}

/// <summary>A member of an object type.</summary>
/// <param name="Name">The property name.</param>
/// <param name="Type">The type; a method is a function type, an index or call signature an other type.</param>
/// <param name="Optional">Whether it is declared with <c>?</c>.</param>
public sealed record TypeScriptMember(string Name, TypeScriptType Type, bool Optional);

/// <summary>A parameter of a declared function.</summary>
/// <param name="Name">The name; <c>p&lt;index&gt;</c> for a destructured one.</param>
/// <param name="Type">The type.</param>
/// <param name="Optional">Whether it is optional (<c>?</c>, or a default value).</param>
/// <param name="Rest">Whether it is a rest parameter.</param>
public sealed record TypeScriptParameter(string Name, TypeScriptType Type, bool Optional, bool Rest) {

  /// <inheritdoc />
  public override string ToString() => $"{(this.Rest ? "..." : "")}{this.Name}{(this.Optional ? "?" : "")}: {this.Type}";

}

/// <summary>A function a declaration file declares: an exported function, one overload of it, or an exported constant of a function type.</summary>
/// <param name="Name">The exported name.</param>
/// <param name="Parameters">The parameters.</param>
/// <param name="Result">The result type.</param>
/// <param name="Generic">Whether it declares type parameters.</param>
public sealed record TypeScriptDeclaration(string Name, IReadOnlyList<TypeScriptParameter> Parameters, TypeScriptType Result, bool Generic = false) {

  /// <inheritdoc />
  public override string ToString() => $"{this.Name}{(this.Generic ? "<…>" : "")}({string.Join(", ", this.Parameters)}): {this.Result}";

}

/// <summary>A declaration that has no call signature, or a signature that does not fit one: <c>PLY1995</c> of the TypeScript runner.</summary>
public sealed class TypeScriptSignatureException(string message) : ArgumentException(message);

/// <summary>
/// The call signature of a TypeScript export, read from the declaration file <c>tsc</c> emits for its
/// module (<c>declaration: true</c>): the checker's own view of the export, with inferred types
/// spelled out. The derivation table of #747 maps <c>number</c> to <c>f64</c>, <c>bigint</c> to
/// <c>bigint</c>, <c>boolean</c> and <c>string</c> to <c>bool</c> and <c>utf16</c>,
/// <c>Uint8Array</c> to <c>bytes</c>, the other typed arrays and <c>T[]</c> to <c>seq</c>, an optional
/// or nullable type to <c>opt</c>, a tuple of two or more elements to <c>tuple</c> and an object type to <c>record</c>; every
/// parameter is <c>in</c>. A supplied signature always wins and is only checked against the
/// declaration (<see cref="Incompatibility"/>): a <c>number</c> may carry any integer type up to 32
/// bits and a <c>bigint</c> <c>i64</c> or <c>u64</c>, and an array may be <c>inout</c>.
/// </summary>
public static class TypeScriptSignatures {

  private static readonly Dictionary<string, ImageType?> _typedArrays = new(StringComparer.Ordinal) {
    ["Int8Array"] = ImageType.I8,
    ["Uint8Array"] = ImageType.U8,
    ["Uint8ClampedArray"] = ImageType.U8,
    ["Int16Array"] = ImageType.I16,
    ["Uint16Array"] = ImageType.U16,
    ["Int32Array"] = ImageType.I32,
    ["Uint32Array"] = ImageType.U32,
    ["Float32Array"] = ImageType.F32,
    ["Float64Array"] = ImageType.F64,
    ["BigInt64Array"] = ImageType.I64,
    ["BigUint64Array"] = ImageType.U64,
    ["Float16Array"] = null
  };

  /// <summary>Whether a name is one of the typed arrays.</summary>
  /// <param name="name">The name.</param>
  public static bool IsTypedArray(string name) => _typedArrays.ContainsKey(name);

  /// <summary>Every declaration of an exported function in a declaration file: one per overload.</summary>
  /// <param name="declarations">The text of the <c>.d.ts</c> file.</param>
  /// <param name="export">The exported name.</param>
  /// <returns>The declarations, empty when the file exports no function of that name.</returns>
  public static IReadOnlyList<TypeScriptDeclaration> Read(string declarations, string export) {
    ArgumentNullException.ThrowIfNull(declarations);
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    var file = new DeclarationParser(declarations).File();
    var local = file.Exports.TryGetValue(export, out var name) ? name : null;
    return local is not null && file.Functions.TryGetValue(local, out var found) ? [.. found.Select(declaration => file.Resolve(declaration) with { Name = export })] : [];
  }

  /// <summary>The call signature the table derives from a declaration.</summary>
  /// <param name="declarations">The declarations of the export, as <see cref="Read"/> gives them.</param>
  /// <param name="export">The export, for the messages.</param>
  /// <returns>The signature.</returns>
  /// <exception cref="TypeScriptSignatureException">The export does not exist, is overloaded or generic, or a type has no row in the table.</exception>
  public static CallSignature Derive(IReadOnlyList<TypeScriptDeclaration> declarations, string export) {
    ArgumentNullException.ThrowIfNull(declarations);
    ArgumentNullException.ThrowIfNull(export);
    if (declarations.Count == 0)
      throw new TypeScriptSignatureException($"the export '{export}' does not exist or is not a function");
    if (declarations.Count > 1)
      throw new TypeScriptSignatureException($"the export '{export}' is overloaded ({declarations.Count} signatures); a signature must be supplied");

    var declaration = declarations[0];
    if (declaration.Generic)
      throw new TypeScriptSignatureException($"the export '{export}' is generic; a signature must be supplied");

    var parameters = new List<CallParameter>();
    foreach (var parameter in declaration.Parameters) {
      if (parameter.Rest)
        throw new TypeScriptSignatureException($"the rest parameter '{parameter.Name}' of '{export}' has no image");

      var image = ImageOf(parameter.Type) ?? throw NoImage(parameter.Type, $"parameter '{parameter.Name}' of '{export}'");
      parameters.Add(new(parameter.Name, parameter.Optional && image.Kind != ImageKind.Optional ? ImageType.Opt(image) : image, ParameterMode.In));
    }

    var result = IsVoid(declaration.Result) ? null : ImageOf(declaration.Result) ?? throw NoImage(declaration.Result, $"result of '{export}'");
    return new(parameters, result);
  }

  /// <summary>The image type the table gives a TypeScript type, or <see langword="null"/> when it has none.</summary>
  /// <param name="type">The type.</param>
  /// <returns>The image type.</returns>
  public static ImageType? ImageOf(TypeScriptType type) {
    ArgumentNullException.ThrowIfNull(type);
    switch (type.Kind) {
      case TypeScriptTypeKind.Keyword:
        return type.Name switch {
          "number" => ImageType.F64,
          "bigint" => ImageType.BigInt,
          "boolean" => ImageType.Bool,
          "string" => ImageType.Utf16,
          _ => null
        };
      case TypeScriptTypeKind.TypedArray:
        return type.Name == "Uint8Array" ? ImageType.Bytes : _typedArrays[type.Name] is { } element ? ImageType.Seq(element) : null;
      case TypeScriptTypeKind.Array:
        return ImageOf(type.Elements[0]) is { } item ? ImageType.Seq(item) : null;
      case TypeScriptTypeKind.Tuple: {
        var elements = type.Elements.Select(ImageOf).ToList();
        return elements.Count >= 2 && elements.All(element => element is not null) ? ImageType.Tuple([.. elements.Select(element => element!)]) : null;
      }
      case TypeScriptTypeKind.Object: {
        var fields = new List<ImageField>();
        foreach (var member in type.Members) {
          if (ImageOf(member.Type) is not { } field)
            return null;

          fields.Add(new(member.Name, member.Optional && field.Kind != ImageKind.Optional ? ImageType.Opt(field) : field));
        }

        return fields.Count > 0 ? ImageType.Record(fields) : null;
      }
      case TypeScriptTypeKind.Union: {
        var present = type.Elements.Where(element => !element.IsNullish).ToList();
        return present.Count == 1 && present.Count < type.Elements.Count && ImageOf(present[0]) is { } inner ? ImageType.Opt(inner) : null;
      }
      default:
        return null;
    }
  }

  /// <summary>
  /// Why a supplied signature does not fit any declaration of the export, or <see langword="null"/>
  /// when it fits one: the parameter counts, the modes (an array, a tuple or a record may be
  /// <c>inout</c>; TypeScript passes nothing by reference), and every type against its declaration.
  /// </summary>
  /// <param name="signature">The supplied signature.</param>
  /// <param name="declarations">The declarations of the export.</param>
  /// <param name="export">The export, for the messages.</param>
  /// <returns>The reason, or <see langword="null"/>.</returns>
  public static string? Incompatibility(CallSignature signature, IReadOnlyList<TypeScriptDeclaration> declarations, string export) {
    ArgumentNullException.ThrowIfNull(signature);
    ArgumentNullException.ThrowIfNull(declarations);
    ArgumentNullException.ThrowIfNull(export);
    if (declarations.Count == 0)
      return $"the export '{export}' does not exist or is not a function";

    string? first = null;
    foreach (var declaration in declarations) {
      var reason = Incompatibility(signature, declaration);
      if (reason is null)
        return null;

      first ??= reason;
    }

    return $"the signature {signature} does not fit the declaration of '{export}': {first}";
  }

  private static string? Incompatibility(CallSignature signature, TypeScriptDeclaration declaration) {
    var parameters = declaration.Parameters;
    var required = parameters.Count(parameter => !parameter.Optional && !parameter.Rest);
    var rest = parameters.Count > 0 && parameters[^1].Rest;
    var fixedCount = rest ? parameters.Count - 1 : parameters.Count;
    if (signature.Parameters.Count < required || !rest && signature.Parameters.Count > fixedCount)
      return $"{declaration} takes {(rest ? $"at least {required}" : required == fixedCount ? $"{required}" : $"{required} to {fixedCount}")} argument(s), the signature {signature.Parameters.Count}";

    for (var index = 0; index < signature.Parameters.Count; ++index) {
      var supplied = signature.Parameters[index];
      var declared = index < fixedCount ? parameters[index] : parameters[^1] with { Type = parameters[^1].Type.Kind == TypeScriptTypeKind.Array ? parameters[^1].Type.Elements[0] : parameters[^1].Type };
      if (supplied.Mode == ParameterMode.Out || supplied.Mode == ParameterMode.InOut && supplied.Type.Kind is not (ImageKind.Sequence or ImageKind.Bytes or ImageKind.Record or ImageKind.Tuple))
        return $"parameter '{supplied.Name}' is {(supplied.Mode == ParameterMode.Out ? "out" : "inout")} {supplied.Type}, and TypeScript passes no {supplied.Type} by reference";

      var type = declared.Optional ? Optional(declared.Type) : declared.Type;
      if (!Fits(supplied.Type, type))
        return $"parameter '{supplied.Name}' is {supplied.Type}, declared {declared.Type}";
    }

    if (signature.Result is null)
      return IsVoid(declaration.Result) || declaration.Result.Kind == TypeScriptTypeKind.Keyword && declaration.Result.Name is "any" or "unknown" ? null : $"the signature has no result, declared {declaration.Result}";

    return Fits(signature.Result, declaration.Result) ? null : $"the result is {signature.Result}, declared {declaration.Result}";
  }

  /// <summary>Whether an image type can carry the values of a TypeScript type, in either direction of the driver.</summary>
  /// <param name="image">The image type.</param>
  /// <param name="type">The TypeScript type.</param>
  public static bool Fits(ImageType image, TypeScriptType type) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentNullException.ThrowIfNull(type);
    if (image.Kind == ImageKind.Enum)
      return Fits(image.Element!, type);

    switch (type.Kind) {
      case TypeScriptTypeKind.Keyword:
        return type.Name switch {
          "any" or "unknown" => true,
          "number" => image.Kind is ImageKind.Float or ImageKind.Char16 || image.Kind == ImageKind.Integer && image.Width <= 4,
          "bigint" => image.Kind == ImageKind.BigInt || image.Kind == ImageKind.Integer && image.Width == 8,
          "boolean" => image.Kind == ImageKind.Boolean,
          "string" => image.Kind is ImageKind.Utf16 or ImageKind.Utf8,
          "null" or "undefined" or "void" => image.Kind == ImageKind.Null,
          _ => false
        };
      case TypeScriptTypeKind.TypedArray:
        return type.Name == "Uint8Array" && image.Kind == ImageKind.Bytes
          || image.Kind == ImageKind.Sequence && _typedArrays[type.Name] is { } element && image.Element == element;
      case TypeScriptTypeKind.Array:
        return image.Kind == ImageKind.Sequence && Fits(image.Element!, type.Elements[0]);
      case TypeScriptTypeKind.Tuple:
        return image.Kind == ImageKind.Tuple && image.Fields.Count == type.Elements.Count && image.Fields.Zip(type.Elements).All(pair => Fits(pair.First.Type, pair.Second));
      case TypeScriptTypeKind.Object:
        return image.Kind == ImageKind.Record && image.Fields.Count == type.Members.Count
          && image.Fields.All(field => type.Members.FirstOrDefault(member => member.Name == field.Name) is { } member && Fits(field.Type, member.Optional ? Optional(member.Type) : member.Type));
      case TypeScriptTypeKind.Union: {
        var present = type.Elements.Where(element => !element.IsNullish).ToList();
        if (image.Kind == ImageKind.Optional && present.Count < type.Elements.Count)
          return present.Count == 0 || Fits(image.Element!, present.Count == 1 ? present[0] : type with { Elements = present });

        return image.Kind == ImageKind.Union
          ? image.Fields.All(field => type.Elements.Any(element => Fits(field.Type, element)))
          : type.Elements.Any(element => Fits(image, element));
      }
      default:
        return false;
    }
  }

  /// <summary>The declared type of a value: the element of an optional or nullable type, the type itself otherwise.</summary>
  /// <param name="type">The type.</param>
  public static TypeScriptType Present(TypeScriptType type) {
    ArgumentNullException.ThrowIfNull(type);
    if (type.Kind != TypeScriptTypeKind.Union)
      return type;

    var present = type.Elements.Where(element => !element.IsNullish).ToList();
    return present.Count == 1 ? present[0] : type with { Elements = present };
  }

  /// <summary>The type a parameter takes: its declared type, with <c>undefined</c> added when it is optional.</summary>
  /// <param name="parameter">The parameter.</param>
  public static TypeScriptType TypeOf(TypeScriptParameter parameter) {
    ArgumentNullException.ThrowIfNull(parameter);
    return parameter.Optional ? Optional(parameter.Type) : parameter.Type;
  }

  /// <summary>The type a member holds: its declared type, with <c>undefined</c> added when it is optional.</summary>
  /// <param name="member">The member.</param>
  public static TypeScriptType TypeOf(TypeScriptMember member) {
    ArgumentNullException.ThrowIfNull(member);
    return member.Optional ? Optional(member.Type) : member.Type;
  }

  private static TypeScriptType Optional(TypeScriptType type)
    => type.Kind == TypeScriptTypeKind.Union ? type with { Elements = [.. type.Elements, Keyword("undefined")] } : new(TypeScriptTypeKind.Union, "", [type, Keyword("undefined")], []);

  private static bool IsVoid(TypeScriptType type) => type.Kind == TypeScriptTypeKind.Keyword && type.Name is "void" or "undefined";

  private static TypeScriptSignatureException NoImage(TypeScriptType type, string what)
    => new($"the type {type} of the {what} has no image; a signature must be supplied");

  internal static TypeScriptType Keyword(string name) => TypeScriptType.Named(TypeScriptTypeKind.Keyword, name);

  /// <summary>What a declaration file declares: the functions by local name, the type aliases and interfaces, and the exported names.</summary>
  private sealed class DeclarationFile {

    public Dictionary<string, List<TypeScriptDeclaration>> Functions { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, TypeScriptType> Types { get; } = new(StringComparer.Ordinal);

    /// <summary>The exported name to the local one.</summary>
    public Dictionary<string, string> Exports { get; } = new(StringComparer.Ordinal);

    public TypeScriptDeclaration Resolve(TypeScriptDeclaration declaration)
      => declaration with { Parameters = [.. declaration.Parameters.Select(parameter => parameter with { Type = this.Resolve(parameter.Type, []) })], Result = this.Resolve(declaration.Result, []) };

    private TypeScriptType Resolve(TypeScriptType type, HashSet<string> open) {
      switch (type.Kind) {
        case TypeScriptTypeKind.Other when type.Elements.Count == 0 && this.Types.TryGetValue(type.Name, out var alias):
          if (!open.Add(type.Name))
            return type;

          var resolved = this.Resolve(alias, open);
          open.Remove(type.Name);
          return resolved;
        case TypeScriptTypeKind.Other:
        case TypeScriptTypeKind.Keyword:
        case TypeScriptTypeKind.TypedArray:
        case TypeScriptTypeKind.Literal:
          return type;
        case TypeScriptTypeKind.Function:
          return type with { Function = this.Resolve(type.Function!) };
        default:
          return type with {
            Elements = [.. type.Elements.Select(element => this.Resolve(element, open))],
            Members = [.. type.Members.Select(member => member with { Type = this.Resolve(member.Type, open) })]
          };
      }
    }

  }

  /// <summary>
  /// A parser of the subset of declaration files <c>tsc</c> emits that a signature needs: interfaces,
  /// type aliases, function declarations and their overloads, constants of a function type, and the
  /// export lists. Everything else is skipped statement by statement.
  /// </summary>
  private sealed class DeclarationParser(string text) {

    private readonly List<string> _tokens = Tokenize(text);
    private int _at;

    private string Peek(int ahead = 0) => this._at + ahead < this._tokens.Count ? this._tokens[this._at + ahead] : "";

    private bool AtEnd => this._at >= this._tokens.Count;

    private string Next() => this._at < this._tokens.Count ? this._tokens[this._at++] : "";

    private bool Accept(string token) {
      if (this.Peek() != token)
        return false;

      ++this._at;
      return true;
    }

    public DeclarationFile File() {
      var file = new DeclarationFile();
      while (!this.AtEnd) {
        var exported = false;
        while (this.Peek() is "export" or "declare") {
          exported |= this.Next() == "export";
          if (this.Peek() == "default") {
            this.SkipStatement();
            exported = false;
            break;
          }
        }

        switch (this.Peek()) {
          case "interface": {
            this.Next();
            var name = this.Next();
            this.SkipTypeParameters();
            while (!this.AtEnd && this.Peek() != "{")
              this.Next();
            file.Types[name] = this.Primary();
            break;
          }
          case "type": {
            this.Next();
            var name = this.Next();
            var generic = this.SkipTypeParameters();
            this.Accept("=");
            var type = this.Type();
            if (!generic)
              file.Types[name] = type;
            this.Accept(";");
            break;
          }
          case "function": {
            this.Next();
            var name = this.Next();
            var generic = this.SkipTypeParameters();
            var (parameters, result) = this.Signature();
            this.Accept(";");
            if (!file.Functions.TryGetValue(name, out var list))
              file.Functions[name] = list = [];
            list.Add(new(name, parameters, result, generic));
            if (exported)
              file.Exports[name] = name;
            break;
          }
          case "const" or "let" or "var": {
            this.Next();
            var name = this.Next();
            if (this.Accept(":")) {
              var type = this.Type();
              if (type.Kind == TypeScriptTypeKind.Function) {
                file.Functions[name] = [type.Function! with { Name = name }];
                if (exported)
                  file.Exports[name] = name;
              }
            }

            this.SkipStatement();
            break;
          }
          case "{" when exported:
            this.Next();
            while (!this.AtEnd && !this.Accept("}")) {
              var local = this.Next();
              var name = this.Accept("as") ? this.Next() : local;
              if (local != ",")
                file.Exports[name] = local;
              this.Accept(",");
            }

            this.SkipStatement();
            break;
          default:
            this.SkipStatement();
            break;
        }
      }

      return file;
    }

    /// <summary>Skips to the end of the statement: past a <c>;</c> at depth zero, or past a block that closes at depth zero.</summary>
    private void SkipStatement() {
      var depth = 0;
      while (!this.AtEnd) {
        var token = this.Next();
        if (token is "{" or "(" or "[")
          ++depth;
        else if (token is "}" or ")" or "]") {
          if (--depth == 0 && token == "}" && this.Peek() != ";")
            return;
        } else if (token == ";" && depth <= 0)
          return;
      }
    }

    /// <summary>Skips a list of type parameters <c>&lt;…&gt;</c>, and says whether there was one.</summary>
    private bool SkipTypeParameters() {
      if (this.Peek() != "<")
        return false;

      var depth = 0;
      do {
        var token = this.Next();
        if (token == "<")
          ++depth;
        else if (token == ">")
          --depth;
      } while (depth > 0 && !this.AtEnd);
      return true;
    }

    /// <summary>A parameter list in parentheses and the result after <c>:</c> or <c>=&gt;</c>.</summary>
    private (List<TypeScriptParameter> Parameters, TypeScriptType Result) Signature() {
      var parameters = new List<TypeScriptParameter>();
      this.Accept("(");
      while (!this.AtEnd && !this.Accept(")")) {
        var rest = this.Accept("...");
        string name;
        if (this.Peek() is "{" or "[") {
          this.SkipBalanced();
          name = "p" + parameters.Count;
        } else {
          name = this.Next();
        }

        var optional = this.Accept("?");
        var type = this.Accept(":") ? this.Type() : Keyword("any");
        if (name != "this")
          parameters.Add(new(name, type, optional, rest));
        this.Accept(",");
      }

      var result = this.Accept(":") || this.Accept("=>") ? this.Type() : Keyword("any");
      return (parameters, result);
    }

    private void SkipBalanced() {
      var depth = 0;
      do {
        var token = this.Next();
        if (token is "{" or "[" or "(" or "<")
          ++depth;
        else if (token is "}" or "]" or ")" or ">")
          --depth;
      } while (depth > 0 && !this.AtEnd);
    }

    private TypeScriptType Type() {
      if (this.Peek() == "(" && this.IsFunctionType() || this.Peek() == "<" || this.Peek() == "new") {
        this.Accept("new");
        var generic = this.SkipTypeParameters();
        var (parameters, result) = this.Signature();
        return new(TypeScriptTypeKind.Function, "", [], [], new("", parameters, result, generic));
      }

      this.Accept("|");
      var alternatives = new List<TypeScriptType> { this.Intersection() };
      while (this.Accept("|"))
        alternatives.Add(this.Intersection());
      return alternatives.Count == 1 ? alternatives[0] : new(TypeScriptTypeKind.Union, "", alternatives, []);
    }

    /// <summary>Whether the parenthesis ahead opens the parameters of a function type: its partner is followed by <c>=&gt;</c>.</summary>
    private bool IsFunctionType() {
      var depth = 0;
      for (var index = this._at; index < this._tokens.Count; ++index) {
        if (this._tokens[index] is "(" or "[" or "{")
          ++depth;
        else if (this._tokens[index] is ")" or "]" or "}" && --depth == 0)
          return index + 1 < this._tokens.Count && this._tokens[index + 1] == "=>";
      }

      return false;
    }

    private TypeScriptType Intersection() {
      this.Accept("&");
      var first = this.Postfix();
      if (this.Peek() != "&")
        return first;

      var text = new StringBuilder(first.ToString());
      while (this.Accept("&"))
        text.Append(" & ").Append(this.Postfix());
      return TypeScriptType.Named(TypeScriptTypeKind.Other, text.ToString());
    }

    private TypeScriptType Postfix() {
      var type = this.Primary();
      while (this.Peek() == "[") {
        if (this.Peek(1) == "]") {
          this._at += 2;
          type = new(TypeScriptTypeKind.Array, "", [type], []);
        } else {
          this.SkipBalanced();
          type = TypeScriptType.Named(TypeScriptTypeKind.Other, type.ToString() + "[…]");
        }
      }

      return type;
    }

    private TypeScriptType Primary() {
      var token = this.Next();
      switch (token) {
        case "(": {
          var inner = this.Type();
          this.Accept(")");
          return inner;
        }
        case "readonly":
          return this.Postfix();
        case "[": {
          var elements = new List<TypeScriptType>();
          while (!this.AtEnd && !this.Accept("]")) {
            var named = this.Peek(1) == ":" || this.Peek(1) == "?" && this.Peek(2) == ":";
            var optional = named && this.Peek(1) == "?";
            if (named)
              this._at += optional ? 3 : 2;
            var element = this.Type();
            elements.Add(this.Accept("?") || optional ? Optional(element) : element);
            this.Accept(",");
          }

          return new(TypeScriptTypeKind.Tuple, "", elements, []);
        }
        case "{": {
          var members = new List<TypeScriptMember>();
          while (!this.AtEnd && !this.Accept("}")) {
            this.Accept("readonly");
            if (this.Peek() is "[" or "(" or "<" or "new") {
              var start = this._at;
              this.SkipMember();
              members.Add(new("[" + string.Join(" ", this._tokens[start..this._at]) + "]", TypeScriptType.Named(TypeScriptTypeKind.Other, "signature"), false));
              continue;
            }

            var key = this.Next();
            if (key.Length > 1 && key[0] is '"' or '\'')
              key = key[1..^1];
            var optional = this.Accept("?");
            TypeScriptType type;
            if (this.Peek() is "(" or "<") {
              var generic = this.SkipTypeParameters();
              var (parameters, result) = this.Signature();
              type = new(TypeScriptTypeKind.Function, "", [], [], new(key, parameters, result, generic));
            } else {
              type = this.Accept(":") ? this.Type() : Keyword("any");
            }

            members.Add(new(key, type, optional));
            if (!this.Accept(";"))
              this.Accept(",");
          }

          return new(TypeScriptTypeKind.Object, "", [], members);
        }
        case "number" or "bigint" or "boolean" or "string" or "void" or "undefined" or "null" or "any" or "unknown" or "never" or "object" or "symbol":
          return Keyword(token);
        case "true" or "false":
          return TypeScriptType.Named(TypeScriptTypeKind.Literal, token);
        case "typeof" or "keyof" or "unique" or "infer": {
          var operand = this.Postfix();
          return TypeScriptType.Named(TypeScriptTypeKind.Other, token + " " + operand.ToString());
        }
        case "-":
          return TypeScriptType.Named(TypeScriptTypeKind.Literal, "-" + this.Next());
      }

      if (token.Length > 0 && (token[0] is '"' or '\'' or '`' || char.IsAsciiDigit(token[0])))
        return TypeScriptType.Named(TypeScriptTypeKind.Literal, token);

      var name = token;
      while (this.Peek() == "." && this.Peek(1).Length > 0) {
        this.Next();
        name += "." + this.Next();
      }

      var arguments = new List<TypeScriptType>();
      if (this.Accept("<")) {
        while (!this.AtEnd && !this.Accept(">")) {
          arguments.Add(this.Type());
          this.Accept(",");
        }
      }

      if (_typedArrays.ContainsKey(name))
        return TypeScriptType.Named(TypeScriptTypeKind.TypedArray, name);
      if (name is "Array" or "ReadonlyArray" && arguments.Count == 1)
        return new(TypeScriptTypeKind.Array, "", [arguments[0]], []);

      return arguments.Count == 0
        ? TypeScriptType.Named(TypeScriptTypeKind.Other, name)
        : new(TypeScriptTypeKind.Other, $"{name}<{string.Join(", ", arguments)}>", arguments, []);
    }

    /// <summary>Skips an index, call or construct signature of an object type up to its <c>;</c> or <c>,</c>.</summary>
    private void SkipMember() {
      var depth = 0;
      while (!this.AtEnd) {
        var token = this.Peek();
        if (depth == 0 && token is ";" or "," or "}") {
          if (token != "}")
            this.Next();
          return;
        }

        this.Next();
        if (token is "{" or "[" or "(" or "<")
          ++depth;
        else if (token is "}" or "]" or ")" or ">")
          --depth;
      }
    }

    private static bool IsWordCharacter(char character) => char.IsLetterOrDigit(character) || character is '_' or '$';

    private static List<string> Tokenize(string text) {
      var tokens = new List<string>();
      for (var index = 0; index < text.Length;) {
        var character = text[index];
        if (char.IsWhiteSpace(character)) {
          ++index;
        } else if (character == '/' && index + 1 < text.Length && text[index + 1] == '/') {
          while (index < text.Length && text[index] != '\n')
            ++index;
        } else if (character == '/' && index + 1 < text.Length && text[index + 1] == '*') {
          var end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
          index = end < 0 ? text.Length : end + 2;
        } else if (character is '"' or '\'' or '`') {
          var start = index++;
          while (index < text.Length && text[index] != character)
            index += text[index] == '\\' ? 2 : 1;
          index = Math.Min(index + 1, text.Length);
          tokens.Add(text[start..index]);
        } else if (IsWordCharacter(character)) {
          var start = index;
          var number = char.IsAsciiDigit(character);
          while (index < text.Length && (IsWordCharacter(text[index]) || number && text[index] == '.'))
            ++index;
          tokens.Add(text[start..index]);
        } else if (text.AsSpan(index).StartsWith("=>")) {
          tokens.Add("=>");
          index += 2;
        } else if (text.AsSpan(index).StartsWith("...")) {
          tokens.Add("...");
          index += 3;
        } else {
          tokens.Add(character.ToString());
          ++index;
        }
      }

      return tokens;
    }

  }

}
