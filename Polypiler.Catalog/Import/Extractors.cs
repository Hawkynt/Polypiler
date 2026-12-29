using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using Polypiler.Core.Verification.Oracles;

namespace Polypiler.Catalog.Import;

/// <summary>
/// <c>cipher-node</c> (#600): runs <c>node tooling/catalog/extractors/cipher-node.mjs &lt;file&gt; &lt;algorithm&gt;</c>,
/// which lets one Cipher algorithm file register its algorithms and prints the embedded test cases of the named one as
/// JSON lines <c>{"index","input","expected"}</c>. Origin <c>upstream</c>; reference <c>&lt;path&gt;#&lt;algorithm&gt;[&lt;index&gt;]</c>.
/// </summary>
public sealed class CipherNodeExtractor : IVectorExtractor {

  /// <summary>The extractor's name.</summary>
  public const string ExtractorName = "cipher-node";

  /// <summary>The script, relative to the tree root.</summary>
  public const string Script = "tooling/catalog/extractors/cipher-node.mjs";

  /// <summary>The exit code of the script for an algorithm the file does not register.</summary>
  public const int NotRegistered = 3;

  /// <inheritdoc/>
  public string Name => ExtractorName;

  /// <inheritdoc/>
  public ExtractionResult Extract(ExtractionRequest request) {
    ArgumentNullException.ThrowIfNull(request);
    var algorithm = request.Block.Algorithm!;
    var run = request.Runner.Run("node", [Path.Combine(request.TreeRoot, Script.Replace('/', Path.DirectorySeparatorChar)), request.SourceFile, algorithm], Extractors.Timeout);
    if (run is { End: ExtractorEnd.Exited, ExitCode: NotRegistered })
      return ExtractionResult.Failed($"algorithm '{algorithm}' is not registered by {request.Entry.Path}");
    if (Extractors.Failure(this.Name, run) is { } failure)
      return ExtractionResult.Failed(failure);

    var vectors = ImmutableArray.CreateBuilder<ImportedVector>();
    foreach (var line in run.Stdout.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)) {
      string? index = null, input = null, expected = null;
      try {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("index", out var number) && number.ValueKind == JsonValueKind.Number
          && root.TryGetProperty("input", out var inputText) && inputText.ValueKind == JsonValueKind.String
          && root.TryGetProperty("expected", out var expectedText) && expectedText.ValueKind == JsonValueKind.String) {
          index = number.GetRawText();
          input = inputText.GetString();
          expected = expectedText.GetString();
        }
      } catch (JsonException) {
        // Not JSON: reported below like a line of the wrong shape.
      }

      if (index is null)
        return ExtractionResult.Failed($"vector is malformed: '{line}' is not a line {{\"index\",\"input\",\"expected\"}}");
      if (Extractors.Hex(input) is not { } inputBytes || Extractors.Hex(expected) is not { } outputBytes)
        return ExtractionResult.Failed("output is not hex");
      vectors.Add(new(request.Block.Export, inputBytes, outputBytes, VectorOrigin.Upstream, $"{request.Entry.Path}#{algorithm}[{index}]"));
    }

    return vectors.Count == 0
      ? ExtractionResult.Failed($"extractor '{this.Name}' returned no vector")
      : ExtractionResult.Of(vectors.ToImmutable(), new("upstream-embedded", request.Entry.Path, $"the test cases of '{algorithm}', read by {Script}", "node"));
  }

}

/// <summary>
/// <c>reference-run</c> (#600): runs the block's command with its toolchain once per input, <c>{input}</c> replaced by
/// the input in hex and <c>{root}</c> by the tree root, and reads the expected bytes as one hex line from standard
/// output. Origin <c>upstream</c> or <c>independent</c> as the block declares.
/// </summary>
public sealed class ReferenceRunExtractor : IVectorExtractor {

  /// <summary>The extractor's name.</summary>
  public const string ExtractorName = "reference-run";

  /// <summary>The placeholder of the input in the command.</summary>
  public const string InputPlaceholder = "{input}";

  /// <summary>The placeholder of the tree root in the command.</summary>
  public const string RootPlaceholder = "{root}";

  /// <inheritdoc/>
  public string Name => ExtractorName;

  /// <inheritdoc/>
  public ExtractionResult Extract(ExtractionRequest request) {
    ArgumentNullException.ThrowIfNull(request);
    var block = request.Block;
    var written = $"{block.Toolchain} {string.Join(' ', block.Command)}";
    var vectors = ImmutableArray.CreateBuilder<ImportedVector>();
    foreach (var input in block.Inputs) {
      var hex = Convert.ToHexString(input.AsSpan());
      var arguments = block.Command.Select(argument => argument.Replace(RootPlaceholder, request.TreeRoot, StringComparison.Ordinal).Replace(InputPlaceholder, hex, StringComparison.Ordinal)).ToList();
      var run = request.Runner.Run(block.Toolchain!, arguments, Extractors.Timeout);
      if (Extractors.Failure(this.Name, run) is { } failure)
        return ExtractionResult.Failed(failure);

      var lines = run.Stdout.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
      if (lines.Count == 0)
        return ExtractionResult.Failed($"extractor '{this.Name}' returned no vector");
      if (lines.Count > 1 || Extractors.Hex(lines[0]) is not { } output)
        return ExtractionResult.Failed("output is not hex");
      vectors.Add(new(block.Export, input, output, block.Implementation, $"reference-run: {written}"));
    }

    return vectors.Count == 0
      ? ExtractionResult.Failed($"extractor '{this.Name}' returned no vector")
      : ExtractionResult.Of(vectors.ToImmutable(), new("reference-run", block.Toolchain!, written, block.Toolchain!));
  }

}

/// <summary><c>published</c> (#600): the values typed into the descriptor from a named document; origin <c>published</c>.</summary>
public sealed class PublishedExtractor : IVectorExtractor {

  /// <summary>The extractor's name.</summary>
  public const string ExtractorName = "published";

  /// <inheritdoc/>
  public string Name => ExtractorName;

  /// <inheritdoc/>
  public ExtractionResult Extract(ExtractionRequest request) {
    ArgumentNullException.ThrowIfNull(request);
    var block = request.Block;
    return ExtractionResult.Of([.. block.Values.Select(value => new ImportedVector(block.Export, value.Input, value.Output, VectorOrigin.Published, block.Reference!))],
      new("published", block.Reference!, "values typed into the family descriptor", "polypiler-tooling catalog import"));
  }

}
