using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>One parameter as PHP's reflection declares it.</summary>
/// <param name="Name">The name without <c>$</c>.</param>
/// <param name="Declaration">The declared type as <c>(string) ReflectionType</c> prints it (<c>int</c>, <c>?int</c>, <c>int|float</c>); <see langword="null"/> when none is declared.</param>
/// <param name="ByReference">Whether it is declared <c>&amp;$name</c>.</param>
public sealed record PhpParameter(string Name, string? Declaration, bool ByReference);

/// <summary>
/// The PHP declarations the runner of #727 carries and the image types of #65 they stand for, the only
/// image knowledge the runner holds: <c>int</c> is <c>i64</c>, <c>float</c> <c>f64</c>, <c>bool</c>
/// <c>bool</c>, <c>string</c> <c>bytes</c>, <c>?T</c> and <c>T|null</c> <c>opt&lt;T&gt;</c>, a union of
/// two or more of them a <c>union</c> with its alternatives in the order <c>int</c>, <c>float</c>,
/// <c>bool</c>, <c>string</c>, <c>null</c>, a by-reference parameter mode <c>inout</c>, and the result
/// <c>void</c> no result. A list-shaped <c>array</c> is a <c>seq&lt;T&gt;</c>, but PHP does not declare
/// <c>T</c>, so only a stated signature can carry one; map-shaped arrays, objects, closures,
/// <c>mixed</c> and an undeclared type have no image type at all (<c>PLY0064</c>).
/// </summary>
public static class PhpTypes {

  private static readonly string[] _order = ["int", "float", "bool", "string", "null"];

  /// <summary>The image type of one declaration.</summary>
  /// <param name="declaration">The declaration, as reflection prints it.</param>
  /// <param name="subject">What is declared, for the message: <c>parameter 'a'</c>, <c>the result</c>.</param>
  /// <exception cref="ImageException">The declaration has no image type (<c>PLY0064</c>).</exception>
  public static ImageType ImageTypeOf(string declaration, string subject) {
    ArgumentNullException.ThrowIfNull(declaration);
    ArgumentNullException.ThrowIfNull(subject);
    var text = declaration.Trim();
    var nullable = text.StartsWith('?');
    var names = (nullable ? text[1..] : text).Split('|').Select(name => name.Trim().TrimStart('\\').ToLowerInvariant()).ToList();
    if (nullable)
      names.Add("null");
    if (names.Any(name => Array.IndexOf(_order, name) < 0)) {
      var reason = names.Contains("array") ? "PHP does not declare the element type of an array; state the signature" : "it has no image type";
      throw new ImageException($"signature: {subject} is declared '{declaration}', and {reason}");
    }

    var present = _order.Where(names.Contains).ToList();
    var values = present.Where(name => name != "null").Select(Scalar).ToList();
    return (values.Count, present.Contains("null")) switch {
      (0, _) => throw new ImageException($"signature: {subject} is declared '{declaration}', and it has no image type"),
      (1, false) => values[0],
      (1, true) => ImageType.Opt(values[0]),
      (_, false) => ImageType.Union(values),
      _ => ImageType.Union([.. values, ImageType.Null])
    };
  }

  /// <summary>The signature of a function from its declarations, every by-reference parameter <c>inout</c>.</summary>
  /// <param name="parameters">The parameters, in order.</param>
  /// <param name="result">The declared result type; <c>void</c> for none.</param>
  /// <exception cref="ImageException">A declaration is missing or has no image type (<c>PLY0064</c>).</exception>
  public static CallSignature SignatureOf(IReadOnlyList<PhpParameter> parameters, string? result) {
    ArgumentNullException.ThrowIfNull(parameters);
    var list = parameters.Select(parameter => new CallParameter(parameter.Name,
      ImageTypeOf(parameter.Declaration ?? throw new ImageException($"signature: parameter '{parameter.Name}' declares no type"), $"parameter '{parameter.Name}'"),
      parameter.ByReference ? ParameterMode.InOut : ParameterMode.In)).ToList();
    return result switch {
      null => throw new ImageException("signature: the result declares no type"),
      "void" => new(list, null),
      _ => new(list, ImageTypeOf(result, "the result"))
    };
  }

  private static ImageType Scalar(string name) => name switch {
    "int" => ImageType.I64,
    "float" => ImageType.F64,
    "bool" => ImageType.Bool,
    _ => ImageType.Bytes
  };

}
