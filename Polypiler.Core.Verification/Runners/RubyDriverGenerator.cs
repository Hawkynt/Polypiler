using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Generates <c>polypiler_driver.rb</c>, the program that calls one Ruby method (#733): the constants of
/// the export (the files to <c>require</c>, the signature and the trap table) and the method that makes
/// the call, written out as <c>Mod.name(a[0], a[1])</c> - no <c>send</c>, no <c>eval</c> - in front of the
/// driver and image codec of <c>Runners/Ruby/driver.txt</c>. The driver loads the files once and per
/// input line decodes the arguments, calls the method inside <c>begin … rescue Exception</c> with
/// standard output captured, checks the exact class of every value it encodes, and prints the output
/// image or the trap line.
/// </summary>
public static partial class RubyDriverGenerator {

  /// <summary>The file name of the driver in the run.</summary>
  public const string FileName = "polypiler_driver.rb";

  /// <summary>The file name of the input lines in the run, the driver's one argument.</summary>
  public const string InputFileName = "polypiler_input.txt";

  /// <summary>The exit code of a protocol error.</summary>
  public const int ProtocolExitCode = 97;

  /// <summary>The exit code of an export that is no defined method.</summary>
  public const int MissingExportExitCode = 98;

  private const string ResourceName = "Polypiler.Core.Verification.Runners.Ruby.driver.txt";

  private static readonly Lazy<string> _template = new(() => {
    using var stream = typeof(RubyDriverGenerator).Assembly.GetManifestResourceStream(ResourceName)!;
    using var reader = new StreamReader(stream, Encoding.UTF8);
    return reader.ReadToEnd().ReplaceLineEndings("\n");
  });

  /// <summary>The driver and image codec every driver shares, without the constants of an export.</summary>
  public static string Template => _template.Value;

  /// <summary>
  /// The receiver and the method of an export: <c>Mod.name</c> is the module method <c>name</c> of
  /// <c>Mod</c>, nested modules written with dots (<c>A.B.name</c> is <c>A::B.name</c>); a bare
  /// <c>name</c> is a top-level method, whose receiver is <see langword="null"/>.
  /// </summary>
  /// <param name="export">The export.</param>
  /// <exception cref="ArgumentException">A segment is no constant name, or the method no method name.</exception>
  public static (string? Receiver, string Method) Split(string export) {
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    var segments = export.Split('.');
    var method = segments[^1];
    if (!MethodName().IsMatch(method))
      throw new ArgumentException($"the export '{export}' does not end in a Ruby method name", nameof(export));
    if (segments[..^1].FirstOrDefault(segment => !ConstantName().IsMatch(segment)) is { } wrong)
      throw new ArgumentException($"the export '{export}' has '{wrong}', which is no Ruby module name", nameof(export));

    return (segments.Length > 1 ? string.Join("::", segments[..^1]) : null, method);
  }

  /// <summary>Why the driver cannot carry a signature, or <see langword="null"/> when it can.</summary>
  /// <param name="signature">The signature.</param>
  public static string? Unsupported(CallSignature signature) {
    ArgumentNullException.ThrowIfNull(signature);
    foreach (var parameter in signature.Parameters)
      if (Unsupported(parameter.Type) is { } type)
        return $"parameter '{parameter.Name}' has the type {type}, which has no Ruby value in the runner";

    return signature.Result is { } result && Unsupported(result) is { } kind ? $"the result has the type {kind}, which has no Ruby value in the runner" : null;
  }

  private static ImageType? Unsupported(ImageType type) => type.Kind switch {
    ImageKind.Utf16 or ImageKind.Union => type,
    ImageKind.Integer or ImageKind.Float or ImageKind.Boolean or ImageKind.Char16 or ImageKind.BigInt or ImageKind.Bytes or ImageKind.Utf8 => null,
    ImageKind.Sequence or ImageKind.Optional or ImageKind.Enum => Unsupported(type.Element!),
    ImageKind.Record or ImageKind.Tuple => type.Fields.Select(field => Unsupported(field.Type)).FirstOrDefault(inner => inner is not null),
    _ => type
  };

  /// <summary>The source of the driver of one method.</summary>
  /// <param name="requires">The files to <c>require</c>, in order, relative to the run's directory.</param>
  /// <param name="export">The method, as <see cref="Split"/> reads it.</param>
  /// <param name="signature">The images the method takes and gives.</param>
  /// <returns>The text of <c>polypiler_driver.rb</c>.</returns>
  /// <exception cref="ArgumentException">The export is no method name, or the signature names a type without a Ruby value.</exception>
  public static string Generate(IReadOnlyList<string> requires, string export, CallSignature signature) {
    ArgumentNullException.ThrowIfNull(requires);
    ArgumentNullException.ThrowIfNull(signature);
    var (receiver, method) = Split(export);
    if (Unsupported(signature) is { } reason)
      throw new ArgumentException(reason, nameof(signature));

    var arguments = string.Join(", ", signature.Parameters.Select((_, index) => $"arguments[{index}]"));
    var call = receiver is null ? $"{method}({arguments})" : $"{receiver}.{method}({arguments})";
    var defined = receiver is null
      ? $"Object.private_method_defined?(:{method}) || Object.method_defined?(:{method})"
      : $"Object.const_defined?({Literal(receiver)}) && {receiver}.respond_to?(:{method})";
    var text = new StringBuilder();
    text.Append("# <auto-generated/> The Polypiler driver of ").Append(export).Append(".\n");
    text.Append("REQUIRES = [").AppendJoin(", ", requires.Select(Literal)).Append("].freeze\n");
    text.Append("EXPORT = ").Append(Literal(export)).Append('\n');
    text.Append("SIGNATURE = ").Append(Literal(NodeDriverGenerator.Describe(signature, (type, _) => NodeDriverGenerator.Describe(type)))).Append(".freeze\n");
    text.Append(RubyTraps.Script).Append('\n');
    text.Append("def polypiler_defined? = ").Append(defined).Append('\n');
    text.Append("def polypiler_call(arguments) = ").Append(call).Append("\n\n");
    return text.Append(Template).ToString();
  }

  /// <summary>A Ruby literal of a string: single-quoted, with <c>\</c> and <c>'</c> escaped.</summary>
  /// <param name="text">The string.</param>
  public static string Literal(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";
  }

  /// <summary>
  /// A Ruby literal of a JSON value: an object is a hash with string keys in order, an array an array,
  /// a string a quoted string, a number as written, <c>true</c>, <c>false</c> and <c>null</c> as
  /// <c>true</c>, <c>false</c> and <c>nil</c>.
  /// </summary>
  /// <param name="node">The value.</param>
  public static string Literal(JsonNode? node) => node switch {
    null => "nil",
    JsonObject members => "{ " + string.Join(", ", members.Select(pair => $"{Literal(pair.Key)} => {Literal(pair.Value)}")) + " }",
    JsonArray elements => "[" + string.Join(", ", elements.Select(Literal)) + "]",
    _ => node.GetValueKind() switch {
      JsonValueKind.String => Literal(node.GetValue<string>()),
      JsonValueKind.True => "true",
      JsonValueKind.False => "false",
      _ => node.ToJsonString()
    }
  };

  [GeneratedRegex(@"\A[a-z_][A-Za-z0-9_]*[?!]?\z", RegexOptions.CultureInvariant)]
  private static partial Regex MethodName();

  [GeneratedRegex(@"\A[A-Z][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
  private static partial Regex ConstantName();

}
