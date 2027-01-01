using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Generates <c>driver.ts</c>, the program that calls one export of a TypeScript module on node: an ES
/// module that <c>tsc</c> compiles to <c>out/driver.js</c> next to the unit under test. It shares the
/// image codec and the call loop of the JavaScript driver (<see cref="NodeDriverGenerator.Template"/>:
/// <c>DataView</c> reads at running offsets, a direct call inside <c>try</c>/<c>catch</c>, one line per
/// call) and carries the trap table of <see cref="TypeScriptTraps"/>. The declaration says how a
/// sequence travels: a <c>T[]</c> is a plain array and a <c>Uint8ClampedArray</c> stays one, where the
/// JavaScript driver would hand over a typed array; an absent optional value is <c>undefined</c> unless
/// the type admits <c>null</c>. The codec is JavaScript, so the file opts out of
/// type checking; the unit under test does not.
/// </summary>
public static class TypeScriptDriverGenerator {

  /// <summary>The file name of the driver in the run.</summary>
  public const string FileName = "driver.ts";

  /// <summary>The compiled driver node runs.</summary>
  public const string Program = TypeScriptRunner.OutputDirectory + "/driver.js";

  /// <summary>The exit code of a protocol error.</summary>
  public const int ProtocolExitCode = 97;

  /// <summary>The exit code of an export that does not exist or is not a function.</summary>
  public const int MissingExportExitCode = 98;

  /// <summary>The source of the driver of one export.</summary>
  /// <param name="module">The unit under test, a <c>.ts</c> or <c>.mts</c> file relative to the run's directory.</param>
  /// <param name="export">The export.</param>
  /// <param name="signature">The images the export takes and gives.</param>
  /// <param name="declaration">The export's declaration, which says how sequences travel; <see langword="null"/> when there is none.</param>
  /// <returns>The text of <c>driver.ts</c>.</returns>
  /// <exception cref="ArgumentException">The module is no TypeScript module, or the export is empty or has an empty segment.</exception>
  public static string Generate(string module, string export, CallSignature signature, TypeScriptDeclaration? declaration) {
    ArgumentException.ThrowIfNullOrWhiteSpace(module);
    ArgumentNullException.ThrowIfNull(signature);
    var described = NodeDriverGenerator.Describe(signature, (type, index) => Describe(type, declaration is null ? null
      : index < 0 ? declaration.Result
      : index < declaration.Parameters.Count ? TypeScriptSignatures.TypeOf(declaration.Parameters[index])
      : null));
    return "// @ts-nocheck\n" + NodeDriverGenerator.Compose(TypeScriptRunner.OutputDirectory + "/" + Compiled(module), false, export, described, ProtocolExitCode, MissingExportExitCode, TypeScriptTraps.Script);
  }

  /// <summary>The file <c>tsc</c> writes for a module, relative to the output directory: <c>.ts</c> becomes <c>.js</c>, <c>.mts</c> <c>.mjs</c>.</summary>
  /// <param name="module">The module.</param>
  /// <exception cref="ArgumentException">The file is no TypeScript module of an ES package.</exception>
  public static string Compiled(string module) {
    ArgumentNullException.ThrowIfNull(module);
    if (module.EndsWith(".d.ts", StringComparison.Ordinal))
      throw new ArgumentException($"'{module}' declares types only", nameof(module));

    return module.EndsWith(".mts", StringComparison.Ordinal) ? module[..^4] + ".mjs"
      : module.EndsWith(".ts", StringComparison.Ordinal) ? module[..^3] + ".js"
      : throw new ArgumentException($"'{module}' is no .ts or .mts module", nameof(module));
  }

  /// <summary>An image type as the driver reads it, with the constructor of each sequence the declaration names.</summary>
  /// <param name="type">The image type.</param>
  /// <param name="declared">The declared type; <see langword="null"/> when there is none.</param>
  public static JsonObject Describe(ImageType type, TypeScriptType? declared) {
    ArgumentNullException.ThrowIfNull(type);
    var described = NodeDriverGenerator.Describe(type);
    Hint(described, type, declared);
    return described;
  }

  private static void Hint(JsonObject described, ImageType type, TypeScriptType? declared) {
    if (declared is null)
      return;

    if (type.Kind == ImageKind.Optional) {
      if (declared.Kind == TypeScriptTypeKind.Union && !declared.Elements.Any(element => element is { Kind: TypeScriptTypeKind.Keyword, Name: "null" }))
        described["u"] = true;
      Hint(described["e"]!.AsObject(), type.Element!, TypeScriptSignatures.Present(declared));
      return;
    }

    declared = TypeScriptSignatures.Present(declared);
    switch (type.Kind) {
      case ImageKind.Sequence when declared.Kind == TypeScriptTypeKind.Array:
        described["a"] = "Array";
        Hint(described["e"]!.AsObject(), type.Element!, declared.Elements[0]);
        return;
      case ImageKind.Sequence when declared is { Kind: TypeScriptTypeKind.TypedArray, Name: "Uint8ClampedArray" }:
        described["a"] = declared.Name;
        return;
      case ImageKind.Tuple when declared.Kind == TypeScriptTypeKind.Tuple:
        var elements = described["f"]!.AsArray();
        for (var index = 0; index < type.Fields.Count && index < declared.Elements.Count; ++index)
          Hint(elements[index]!.AsObject(), type.Fields[index].Type, declared.Elements[index]);
        return;
      case ImageKind.Record when declared.Kind == TypeScriptTypeKind.Object:
        var fields = described["f"]!.AsArray();
        for (var index = 0; index < type.Fields.Count; ++index)
          if (declared.Members.FirstOrDefault(member => member.Name == type.Fields[index].Name) is { } member)
            Hint(fields[index]![1]!.AsObject(), type.Fields[index].Type, TypeScriptSignatures.TypeOf(member));
        return;
    }
  }

}
