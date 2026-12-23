using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>Why <see cref="JavaSignatures.Derive"/> found no method to call.</summary>
public enum JavaExportProblem {

  /// <summary>The unit declares no static method of that name with that many parameters, or no such class: <c>PLY2095</c>.</summary>
  Missing,

  /// <summary>Two overloads have as many parameters as the signature: <c>PLY2096</c>.</summary>
  Ambiguous,

  /// <summary>A parameter or the result has a type without an image type: <c>PLY2095</c>.</summary>
  NoImage

}

/// <summary>The export of a call cannot be derived from the unit.</summary>
/// <param name="problem">What is wrong.</param>
/// <param name="message">The reason, as the diagnostic says it.</param>
public sealed class JavaExportException(JavaExportProblem problem, string message) : ArgumentException(message) {

  /// <summary>What is wrong.</summary>
  public JavaExportProblem Problem { get; } = problem;

}

/// <summary>
/// A Java type the driver passes or receives: how the driver's source names it, its image type, and
/// for a record its components in declaration order.
/// </summary>
/// <param name="Name">The type as the driver writes it: <c>int</c>, <c>byte[]</c>, <c>String</c>, <c>shapes.Point</c>.</param>
/// <param name="Image">The image type the declaration gives.</param>
/// <param name="Components">The components of a record; empty otherwise.</param>
public sealed record JavaType(string Name, ImageType Image, IReadOnlyList<JavaType> Components) {

  /// <summary>Whether a value of the type is a reference that may be <see langword="null"/>: an array, a string, a record or an enum.</summary>
  public bool IsReference => this.Image.Kind is not (ImageKind.Integer or ImageKind.Boolean or ImageKind.Char16 or ImageKind.Float);

}

/// <summary>A static method of a Java unit that the driver calls.</summary>
/// <param name="Package">The package of the class, or <see langword="null"/> for the default package.</param>
/// <param name="Class">The class as the driver names it inside that package: <c>M</c>, or <c>Outer.Inner</c>.</param>
/// <param name="Name">The method's name.</param>
/// <param name="Parameters">The parameters' names and types.</param>
/// <param name="Result">The result type, or <see langword="null"/> for <c>void</c>.</param>
public sealed record JavaMethod(string? Package, string Class, string Name, IReadOnlyList<(string Name, JavaType Type)> Parameters, JavaType? Result) {

  /// <summary>The signature the declaration gives: every parameter <c>in</c>.</summary>
  public CallSignature Signature => new([.. this.Parameters.Select(parameter => new CallParameter(parameter.Name, parameter.Type.Image, ParameterMode.In))], this.Result?.Image);

}

/// <summary>
/// The call signature of a static Java method, derived from its declaration as #713 states it:
/// <c>byte short int long</c> are <c>i8 i16 i32 i64</c>, <c>boolean char float double</c>
/// <c>bool char16 f32 f64</c>, <c>byte[]</c> <c>bytes</c>, an array of another primitive a
/// <c>seq</c> of its element, <c>String</c> <c>utf16</c>, a record of the unit whose components
/// have image types a <c>record{…}</c> in component order, an enum of the unit <c>enum&lt;i32&gt;</c>
/// (the ordinal), <c>void</c> no result. Every parameter is <c>in</c>. A supplied signature may
/// differ in what Java cannot say (<see cref="Agree"/>): an unsigned integer of a primitive's width,
/// an <c>opt</c> around a reference, an <c>inout</c> array. The declarations are read from the
/// source with comments, strings and character literals blanked out; the export is
/// <c>Class.method</c> (<c>Outer.Inner.method</c> for a nested class), or the bare method when one
/// class of the unit declares it.
/// </summary>
public static partial class JavaSignatures {

  private sealed record Declaration(string Kind, string? Package, string Name, int BodyStart, int BodyEnd, string Header);

  /// <summary>The image type of a primitive, an array of one or <c>String</c>; <see langword="null"/> for any other type.</summary>
  /// <param name="type">The type as declared, such as <c>int</c>, <c>long[]</c> or <c>java.lang.String</c>.</param>
  /// <returns>The image type.</returns>
  public static ImageType? ImageOf(string type) {
    ArgumentNullException.ThrowIfNull(type);
    return Normalize(type) switch {
      "byte" => ImageType.I8,
      "short" => ImageType.I16,
      "int" => ImageType.I32,
      "long" => ImageType.I64,
      "boolean" => ImageType.Bool,
      "char" => ImageType.Char16,
      "float" => ImageType.F32,
      "double" => ImageType.F64,
      "String" or "java.lang.String" => ImageType.Utf16,
      "byte[]" => ImageType.Bytes,
      var array when array.EndsWith("[]", StringComparison.Ordinal) && !array[..^2].EndsWith(']') && ImageOf(array[..^2]) is { Kind: not (ImageKind.Utf16 or ImageKind.Sequence or ImageKind.Bytes) } element => ImageType.Seq(element),
      _ => null
    };
  }

  /// <summary>A type without spaces, its varargs as an array: <c>int [ ]</c> and <c>int...</c> are <c>int[]</c>.</summary>
  private static string Normalize(string type) {
    var text = new string([.. type.Where(character => !char.IsWhiteSpace(character))]);
    return text.EndsWith("...", StringComparison.Ordinal) ? text[..^3] + "[]" : text;
  }

  /// <summary>The package a source declares, or <see langword="null"/> for the default package.</summary>
  /// <param name="source">The Java source.</param>
  /// <returns>The package.</returns>
  public static string? PackageOf(string source) {
    ArgumentNullException.ThrowIfNull(source);
    return PackageDeclaration().Match(Blank(source)) is { Success: true } match ? match.Groups["package"].Value : null;
  }

  /// <summary>
  /// The static method an export names, for a call with a number of parameters: the one method of
  /// that name and parameter count in the class the export names, or in the one class that declares
  /// the method when the export is a bare name.
  /// </summary>
  /// <param name="sources">The unit's Java sources.</param>
  /// <param name="export">The export: <c>Class.method</c>, <c>Outer.Inner.method</c> or <c>method</c>.</param>
  /// <param name="parameterCount">The parameter count of the call's signature.</param>
  /// <returns>The method.</returns>
  /// <exception cref="JavaExportException">There is no such method, more than one, or a type without an image type.</exception>
  public static JavaMethod Derive(IEnumerable<string> sources, string export, int parameterCount) {
    ArgumentNullException.ThrowIfNull(sources);
    ArgumentNullException.ThrowIfNull(export);
    var declarations = new List<Declaration>();
    var methods = new List<(Declaration Owner, Match Match)>();
    foreach (var source in sources) {
      var text = Blank(source);
      var package = PackageDeclaration().Match(text) is { Success: true } declared ? declared.Groups["package"].Value : null;
      var types = Types(text, package);
      declarations.AddRange(types);
      foreach (Match match in Method().Matches(text)) {
        if (!Modifiers().Matches(match.Groups["modifiers"].Value).Any(modifier => modifier.Value == "static"))
          continue;

        var enclosing = types.Where(type => type.BodyStart < match.Index && match.Index < type.BodyEnd).MaxBy(type => type.BodyStart);
        if (enclosing is not null && Depth(text, enclosing.BodyStart, match.Index) == 0)
          methods.Add((enclosing, match));
      }
    }

    var dot = export.LastIndexOf('.');
    var (className, name) = dot < 0 ? (null, export) : (export[..dot], export[(dot + 1)..]);
    var named = methods.Where(method => method.Match.Groups["name"].Value == name && (className is null || method.Owner.Name == className || Qualified(method.Owner) == className)).ToList();
    if (className is null && named.Select(method => method.Owner).Distinct().Count() > 1)
      throw new JavaExportException(JavaExportProblem.Ambiguous, $"the classes {string.Join(" and ", named.Select(method => method.Owner.Name).Distinct().Order(StringComparer.Ordinal))} each declare a static method '{name}'; name the export Class.method");

    var candidates = named.Where(method => Parameters(method.Match.Groups["parameters"].Value).Count == parameterCount).ToList();
    if (candidates.Count == 0)
      throw new JavaExportException(JavaExportProblem.Missing, $"the unit declares no static method '{export}' with {parameterCount} parameter{(parameterCount == 1 ? "" : "s")}");
    if (candidates.Count > 1)
      throw new JavaExportException(JavaExportProblem.Ambiguous, $"the export '{export}' is ambiguous: {candidates.Count} overloads take {parameterCount} parameter{(parameterCount == 1 ? "" : "s")}");

    var (owner, method) = candidates[0];
    var parameters = Parameters(method.Groups["parameters"].Value).Select(parameter => (parameter.Name,
      TypeOf(parameter.Type, declarations, owner) ?? throw new JavaExportException(JavaExportProblem.NoImage, $"the parameter '{parameter.Name}' of '{export}' has the type '{parameter.Type}', which has no image type"))).ToList();
    var resultType = Normalize(method.Groups["result"].Value);
    var result = resultType == "void" ? null
      : TypeOf(resultType, declarations, owner) ?? throw new JavaExportException(JavaExportProblem.NoImage, $"the result of '{export}' has the type '{resultType}', which has no image type");
    return new(owner.Package, owner.Name, name, parameters, result);
  }

  /// <summary>
  /// Whether a supplied signature fits a declaration: the same number of parameters, and each type
  /// the declared one, an unsigned integer of the same width in place of a signed one (Java has no
  /// unsigned types), an <c>opt</c> of it where the declared type is a reference, element by element
  /// in a <c>seq</c>; a parameter is <c>in</c>, or <c>inout</c> where it is an array.
  /// </summary>
  /// <param name="supplied">The signature of the vector file or the caller.</param>
  /// <param name="method">The declaration.</param>
  /// <returns>Whether they agree.</returns>
  public static bool Agree(CallSignature supplied, JavaMethod method) {
    ArgumentNullException.ThrowIfNull(supplied);
    ArgumentNullException.ThrowIfNull(method);
    return supplied.Parameters.Count == method.Parameters.Count
      && (supplied.Result is null ? method.Result is null : method.Result is not null && Fits(supplied.Result, method.Result))
      && supplied.Parameters.Zip(method.Parameters).All(pair => Fits(pair.First.Type, pair.Second.Type)
        && (pair.First.Mode == ParameterMode.In || pair.First.Mode == ParameterMode.InOut && pair.Second.Type.Image.Kind is ImageKind.Sequence or ImageKind.Bytes));
  }

  /// <summary>Whether an image type carries values of a Java type.</summary>
  private static bool Fits(ImageType image, JavaType type) {
    if (image.Kind == ImageKind.Optional)
      return type.IsReference && Fits(image.Element!, type);
    if (image.Kind == ImageKind.Record)
      return type.Image.Kind == ImageKind.Record && image.Fields.Count == type.Components.Count
        && image.Fields.Zip(type.Image.Fields, type.Components).All(field => field.First.Name == field.Second.Name && Fits(field.First.Type, field.Third));

    return Same(image, type.Image);
  }

  /// <summary>Whether two image types are equal but for the signedness of integers.</summary>
  private static bool Same(ImageType image, ImageType declared) => image.Kind switch {
    ImageKind.Integer => declared.Kind == ImageKind.Integer && image.Width == declared.Width,
    ImageKind.Sequence => declared.Kind == ImageKind.Sequence && Same(image.Element!, declared.Element!),
    _ => image.Equals(declared)
  };

  /// <summary>The Java type of a declared type, a record or enum of the unit included, as the driver names it.</summary>
  private static JavaType? TypeOf(string type, IReadOnlyList<Declaration> declarations, Declaration owner) {
    type = Normalize(type);
    if (ImageOf(type) is { } image)
      return new(type == "java.lang.String" ? "String" : type, image, []);

    var declaration = Resolve(type, declarations, owner);
    if (declaration is null)
      return null;
    if (declaration.Kind == "enum")
      return new(Qualified(declaration), ImageType.Enum(ImageType.I32), []);
    if (declaration.Kind != "record")
      return null;

    var components = new List<JavaType>();
    var fields = new List<ImageField>();
    foreach (var (name, componentType) in Parameters(declaration.Header)) {
      if (TypeOf(componentType, declarations, declaration) is not { } component)
        return null;

      components.Add(component);
      fields.Add(new(name, component.Image));
    }

    return fields.Count == 0 ? null : new(Qualified(declaration), ImageType.Record(fields), components);
  }

  /// <summary>The record or enum a type names: by its name inside the owner, then anywhere in the unit.</summary>
  private static Declaration? Resolve(string type, IReadOnlyList<Declaration> declarations, Declaration owner) {
    var simple = type[(type.LastIndexOf('.') + 1)..];
    var matching = declarations.Where(declaration => declaration.Name == type || Qualified(declaration) == type
      || !type.Contains('.', StringComparison.Ordinal) && declaration.Name[(declaration.Name.LastIndexOf('.') + 1)..] == simple).ToList();
    return matching.FirstOrDefault(declaration => declaration.Name == owner.Name + "." + simple)
      ?? matching.FirstOrDefault(declaration => declaration.Name == type || Qualified(declaration) == type)
      ?? (matching.Count == 1 ? matching[0] : null);
  }

  /// <summary>The name of a type as code of any package writes it.</summary>
  private static string Qualified(Declaration declaration) => declaration.Package is null ? declaration.Name : declaration.Package + "." + declaration.Name;

  /// <summary>The parameters of a list: name and type, annotations and <c>final</c> dropped.</summary>
  private static List<(string Name, string Type)> Parameters(string list) {
    var parameters = new List<(string, string)>();
    if (list.Trim().Length == 0)
      return parameters;

    var depth = 0;
    var start = 0;
    for (var index = 0; index <= list.Length; ++index) {
      var character = index < list.Length ? list[index] : ',';
      if (character == '<')
        ++depth;
      else if (character == '>')
        --depth;
      else if (character == ',' && depth == 0) {
        var parameter = Annotation().Replace(list[start..index], " ").Replace("final ", " ", StringComparison.Ordinal).Trim();
        var split = parameter.LastIndexOfAny([' ', '\t', '\n', '\r', ']', '.']);
        parameters.Add((parameter[(split + 1)..], parameter[..(split + 1)].Trim()));
        start = index + 1;
      }
    }

    return parameters;
  }

  /// <summary>The classes, records, enums and interfaces of a source, a nested one named <c>Outer.Inner</c>, with the ranges of their bodies.</summary>
  private static List<Declaration> Types(string text, string? package) {
    var found = new List<(string Kind, string Simple, int Start, int BodyStart, int BodyEnd, string Header)>();
    foreach (Match match in TypeDeclaration().Matches(text)) {
      var open = text.IndexOf('{', match.Index + match.Length);
      if (open < 0)
        continue;

      var header = "";
      if (match.Groups["kind"].Value == "record") {
        var parenthesis = text.IndexOf('(', match.Index + match.Length);
        var close = text.IndexOf(')', Math.Max(parenthesis, 0));
        if (parenthesis >= 0 && close > parenthesis && parenthesis < open)
          header = text[(parenthesis + 1)..close];
      }

      found.Add((match.Groups["kind"].Value, match.Groups["name"].Value, match.Index, open, Close(text, open), header));
    }

    return [.. found.Select(type => new Declaration(type.Kind, package,
      string.Join(".", found.Where(outer => outer.BodyStart < type.Start && type.Start < outer.BodyEnd).OrderBy(outer => outer.BodyStart).Select(outer => outer.Simple).Append(type.Simple)),
      type.BodyStart, type.BodyEnd, type.Header))];
  }

  /// <summary>The index of the brace that closes the one at an index, or the end of the text.</summary>
  private static int Close(string text, int open) {
    var depth = 0;
    for (var index = open; index < text.Length; ++index) {
      if (text[index] == '{')
        ++depth;
      else if (text[index] == '}' && --depth == 0)
        return index;
    }

    return text.Length;
  }

  /// <summary>How deep a position lies below the brace that opens a body: 0 directly inside it.</summary>
  private static int Depth(string text, int bodyStart, int position) {
    var depth = -1;
    for (var index = bodyStart; index < position; ++index) {
      if (text[index] == '{')
        ++depth;
      else if (text[index] == '}')
        --depth;
    }

    return depth;
  }

  /// <summary>The source with every comment, string, text block and character literal replaced by spaces, so that braces and words in them count for nothing.</summary>
  private static string Blank(string source) {
    var text = new StringBuilder(source);
    for (var index = 0; index < text.Length; ++index) {
      var rest = text.Length - index;
      if (text[index] == '/' && rest > 1 && text[index + 1] == '/') {
        for (; index < text.Length && text[index] != '\n'; ++index)
          text[index] = ' ';
      } else if (text[index] == '/' && rest > 1 && text[index + 1] == '*') {
        var end = source.IndexOf("*/", index + 2, StringComparison.Ordinal);
        Fill(index, end < 0 ? text.Length : end + 2);
      } else if (text[index] == '"' && rest > 2 && text[index + 1] == '"' && text[index + 2] == '"') {
        var end = source.IndexOf("\"\"\"", index + 3, StringComparison.Ordinal);
        Fill(index, end < 0 ? text.Length : end + 3);
      } else if (text[index] is '"' or '\'') {
        var quote = text[index];
        var end = index + 1;
        while (end < text.Length && text[end] != quote && text[end] != '\n')
          end += text[end] == '\\' ? 2 : 1;

        Fill(index, Math.Min(end + 1, text.Length));
      }
    }

    return text.ToString();

    void Fill(int start, int end) {
      for (var position = start; position < end; ++position)
        if (text[position] != '\n')
          text[position] = ' ';
    }
  }

  [GeneratedRegex(@"^\s*package\s+(?<package>[\w.]+)\s*;", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex PackageDeclaration();

  [GeneratedRegex(@"(?<![\w.$])(?<kind>class|record|enum|interface)\s+(?<name>[A-Za-z_$][\w$]*)", RegexOptions.CultureInvariant)]
  private static partial Regex TypeDeclaration();

  [GeneratedRegex(@"(?<modifiers>(?:\b(?:public|protected|private|static|final|synchronized|strictfp|native|abstract)\s+)+)(?:<[^<>]*>\s*)?(?<result>[\w.$]+(?:\s*<[^()]*?>)?(?:\s*\[\s*\])*)\s+(?<name>[A-Za-z_$][\w$]*)\s*\((?<parameters>[^()]*)\)", RegexOptions.CultureInvariant)]
  private static partial Regex Method();

  [GeneratedRegex(@"\b(?:public|protected|private|static|final|synchronized|strictfp|native|abstract)\b", RegexOptions.CultureInvariant)]
  private static partial Regex Modifiers();

  [GeneratedRegex(@"@[\w.]+(?:\([^)]*\))?", RegexOptions.CultureInvariant)]
  private static partial Regex Annotation();

}
