using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Generates <c>polypiler_driver.php</c>, the program that calls one PHP function (#727): the constants of
/// the export (the files to <c>require</c>, the signature and the trap table) and the functions that
/// test for it, reflect it and call it, written out as <c>\Ns\f($a[0], $a[1])</c> - no
/// <c>call_user_func</c>, no <c>eval</c> - in front of the driver and image codec of
/// <c>Runners/Php/driver.php</c>. Without a signature the driver prints the function's declarations
/// instead of calling it.
/// </summary>
public static partial class PhpDriverGenerator {

  /// <summary>The file name of the driver in the run.</summary>
  public const string FileName = "polypiler_driver.php";

  /// <summary>The file name of the input lines in the run, the driver's one argument.</summary>
  public const string InputFileName = "polypiler_input.txt";

  /// <summary>The exit code of a build whose integers are not 8 bytes wide.</summary>
  public const int PlatformExitCode = 96;

  /// <summary>The exit code of a protocol error.</summary>
  public const int ProtocolExitCode = 97;

  /// <summary>The exit code of an export that is no defined function or static method.</summary>
  public const int MissingExportExitCode = 98;

  private const string ResourceName = "Polypiler.Core.Verification.Runners.Php.driver.php";

  private static readonly Lazy<string> _template = new(() => {
    using var stream = typeof(PhpDriverGenerator).Assembly.GetManifestResourceStream(ResourceName)!;
    using var reader = new StreamReader(stream, Encoding.UTF8);
    return reader.ReadToEnd().ReplaceLineEndings("\n");
  });

  /// <summary>The driver and image codec every driver shares, without its opening tag and the constants of an export.</summary>
  public static string Template => _template.Value;

  /// <summary>
  /// The class and the function of an export: <c>Ns\name</c> is the function <c>name</c> of the
  /// namespace <c>Ns</c>, <c>Ns\Class::method</c> the static method <c>method</c> of <c>Ns\Class</c>,
  /// a bare <c>name</c> a function of the global namespace. A leading backslash is allowed.
  /// </summary>
  /// <param name="export">The export.</param>
  /// <returns>The fully qualified class without its leading backslash, <see langword="null"/> for a function, and the function or method name.</returns>
  /// <exception cref="ArgumentException">A part is no PHP name.</exception>
  public static (string? Class, string Function) Split(string export) {
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    var text = export.StartsWith('\\') ? export[1..] : export;
    var colon = text.IndexOf("::", StringComparison.Ordinal);
    var path = colon < 0 ? text : text[..colon];
    var segments = path.Split('\\');
    if (segments.FirstOrDefault(segment => !Name().IsMatch(segment)) is { } wrong)
      throw new ArgumentException($"the export '{export}' has '{wrong}', which is no PHP name", nameof(export));
    if (colon < 0)
      return (null, path);

    var method = text[(colon + 2)..];
    return Name().IsMatch(method) ? (path, method) : throw new ArgumentException($"the export '{export}' does not end in a PHP method name", nameof(export));
  }

  /// <summary>Why the driver cannot carry a signature, or <see langword="null"/> when it can.</summary>
  /// <param name="signature">The signature.</param>
  public static string? Unsupported(CallSignature signature) {
    ArgumentNullException.ThrowIfNull(signature);
    foreach (var parameter in signature.Parameters)
      if (Unsupported(parameter.Type) is { } type)
        return $"parameter '{parameter.Name}' has the type {type}, which has no PHP value in the runner";

    return signature.Result is { } result && Unsupported(result) is { } kind ? $"the result has the type {kind}, which has no PHP value in the runner" : null;
  }

  private static ImageType? Unsupported(ImageType type) => type.Kind switch {
    ImageKind.Integer => type.Width == 8 && !type.Signed ? type : null,
    ImageKind.Float or ImageKind.Boolean or ImageKind.Bytes or ImageKind.Utf8 => null,
    ImageKind.Sequence or ImageKind.Optional => Unsupported(type.Element!),
    ImageKind.Union => type.Fields.Select(field => field.Type.Kind == ImageKind.Null ? null : Unsupported(field.Type)).FirstOrDefault(inner => inner is not null),
    _ => type
  };

  /// <summary>The source of the driver of one function.</summary>
  /// <param name="requires">The files to <c>require_once</c>, in order, relative to the run's directory.</param>
  /// <param name="export">The function, as <see cref="Split"/> reads it.</param>
  /// <param name="signature">The images the function takes and gives; <see langword="null"/> for a driver that prints the function's declarations.</param>
  /// <returns>The text of <c>polypiler_driver.php</c>.</returns>
  /// <exception cref="ArgumentException">The export is no PHP name, or the signature names a type without a PHP value.</exception>
  /// <param name="integerSize">The integer width the platform check sees instead of <c>PHP_INT_SIZE</c>; <see langword="null"/> for the build's own.</param>
  public static string Generate(IReadOnlyList<string> requires, string export, CallSignature? signature, int? integerSize = null) {
    ArgumentNullException.ThrowIfNull(requires);
    var (type, function) = Split(export);
    if (signature is not null && Unsupported(signature) is { } reason)
      throw new ArgumentException(reason, nameof(signature));

    var qualified = type is null ? function : $"{type}::{function}";
    var arguments = string.Join(", ", (signature?.Parameters ?? []).Select((_, index) => $"$a[{index}]"));
    var description = signature is null ? "null" : $"json_decode({Literal(NodeDriverGenerator.Describe(signature, (image, _) => NodeDriverGenerator.Describe(image)).ToJsonString())}, true, 512, JSON_THROW_ON_ERROR)";
    var text = new StringBuilder();
    text.Append("<?php\n\n// <auto-generated/> The Polypiler driver of ").Append(qualified).Append(".\n\ndeclare(strict_types=1);\n\n");
    text.Append("const POLYPILER_INT_SIZE = ").Append(integerSize is { } size ? size.ToString(System.Globalization.CultureInfo.InvariantCulture) : "PHP_INT_SIZE").Append(";\n");
    text.Append("const POLYPILER_REQUIRES = [").AppendJoin(", ", requires.Select(Literal)).Append("];\n");
    text.Append("const POLYPILER_EXPORT = ").Append(Literal(qualified)).Append(";\n");
    text.Append("define('POLYPILER_SIGNATURE', ").Append(description).Append(");\n");
    text.Append(PhpTraps.Script).Append('\n');
    if (type is null) {
      text.Append("function polypiler_defined(): bool { return function_exists(").Append(Literal(function)).Append("); }\n");
      text.Append("function polypiler_reflect(): ReflectionFunctionAbstract { return new ReflectionFunction(").Append(Literal(function)).Append("); }\n");
    } else {
      text.Append("function polypiler_defined(): bool { return method_exists(").Append(Literal(type)).Append(", ").Append(Literal(function))
        .Append(") && (new ReflectionMethod(").Append(Literal(type)).Append(", ").Append(Literal(function)).Append("))->isStatic(); }\n");
      text.Append("function polypiler_reflect(): ReflectionFunctionAbstract { return new ReflectionMethod(").Append(Literal(type)).Append(", ").Append(Literal(function)).Append("); }\n");
    }

    text.Append("function polypiler_call(array &$a): mixed { return \\").Append(qualified).Append('(').Append(arguments).Append("); }\n\n");
    return text.Append(Template).ToString();
  }

  /// <summary>A PHP literal of a string: single-quoted, with <c>\</c> and <c>'</c> escaped.</summary>
  /// <param name="text">The string.</param>
  public static string Literal(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";
  }

  [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
  private static partial Regex Name();

}
