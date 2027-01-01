using System;
using System.Linq;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The context a Perl sub is called in.</summary>
public enum PerlContext {

  /// <summary>Scalar context: the result is one scalar.</summary>
  Scalar,

  /// <summary>List context: the result is the list the sub returns.</summary>
  List

}

/// <summary>
/// What a Perl call needs besides its images (#440). A Perl sub declares neither types nor context,
/// so the signature is never derived: it is the caller's, as written, and only checked for image
/// types the driver can carry. The context comes from the profile, <c>perl/5;context=list</c> or
/// <c>;context=scalar</c>, scalar when it names none. The image types map to Perl values as integer
/// and float scalars, <c>1</c>/<c>0</c> for <c>bool</c>, character strings for <c>utf8</c> and
/// <c>utf16</c>, octet strings for <c>bytes</c>, array references for <c>seq</c> and <c>tuple</c>,
/// <c>undef</c> or the value for <c>opt</c>, hash references for <c>record</c>; a <c>tuple</c> result
/// in list context is the list the sub returns. <c>bigint</c>, <c>union</c> and <c>null</c> have no
/// Perl value of their own here.
/// </summary>
public static class PerlSignatures {

  /// <summary>The context a profile names.</summary>
  /// <param name="profile">The profile, such as <c>perl/5;context=list</c>.</param>
  /// <returns>The context; <see cref="PerlContext.Scalar"/> when the profile names none.</returns>
  /// <exception cref="ArgumentException">The profile names another context, or names one twice.</exception>
  public static PerlContext Context(string profile) {
    ArgumentNullException.ThrowIfNull(profile);
    var named = profile.Split(';').Skip(1).Select(part => part.Trim()).Where(part => part.StartsWith("context=", StringComparison.Ordinal)).Select(part => part["context=".Length..]).ToList();
    return named.Count switch {
      0 => PerlContext.Scalar,
      1 when named[0] == "scalar" => PerlContext.Scalar,
      1 when named[0] == "list" => PerlContext.List,
      1 => throw new ArgumentException($"the profile '{profile}' names the context '{named[0]}'; a Perl sub is called in scalar or list context", nameof(profile)),
      _ => throw new ArgumentException($"the profile '{profile}' names the context {named.Count} times", nameof(profile))
    };
  }

  /// <summary>Why the driver cannot carry a signature, or <see langword="null"/> when it can.</summary>
  /// <param name="signature">The signature.</param>
  /// <returns>The reason, naming the first type without a Perl value.</returns>
  public static string? Unsupported(CallSignature signature) {
    ArgumentNullException.ThrowIfNull(signature);
    foreach (var parameter in signature.Parameters)
      if (Unsupported(parameter.Type) is { } type)
        return $"parameter '{parameter.Name}' has the type {parameter.Type}, and {type} has no Perl value in the runner";

    return signature.Result is { } result && Unsupported(result) is { } inner ? $"the result has the type {result}, and {inner} has no Perl value in the runner" : null;
  }

  private static ImageType? Unsupported(ImageType type) => type.Kind switch {
    ImageKind.BigInt or ImageKind.Union or ImageKind.Null => type,
    ImageKind.Sequence or ImageKind.Optional or ImageKind.Enum => Unsupported(type.Element!),
    ImageKind.Record or ImageKind.Tuple => type.Fields.Select(field => Unsupported(field.Type)).FirstOrDefault(found => found is not null),
    _ => null
  };

  /// <summary>
  /// The sub an export names, fully qualified: <c>Div::div</c> as it is, a bare <c>add</c> in
  /// <c>main</c>.
  /// </summary>
  /// <param name="export">The export.</param>
  /// <exception cref="ArgumentException">The export is no Perl sub name.</exception>
  public static string Qualified(string export) {
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    var parts = export.Split("::");
    if (parts.Any(part => part.Length == 0 || !(char.IsAsciiLetter(part[0]) || part[0] == '_') || !part.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')))
      throw new ArgumentException($"'{export}' is no Perl sub name", nameof(export));

    return parts.Length == 1 ? "main::" + export : export;
  }

  /// <summary>The module file a package lives in by Perl's convention: <c>Div::div</c> in <c>Div.pm</c>, <c>A::B::f</c> in <c>A/B.pm</c>; <see langword="null"/> for <c>main</c>.</summary>
  /// <param name="export">The export.</param>
  public static string? ModuleOf(string export) {
    var qualified = Qualified(export);
    var package = qualified[..qualified.LastIndexOf("::", StringComparison.Ordinal)];
    return package == "main" ? null : package.Replace("::", "/", StringComparison.Ordinal) + ".pm";
  }

}
