using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.CbmBasic;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>
/// The C64 BASIC V2 token codec on any line content (#1008), its zero bytes, which end a line, left out:
/// the listing tokenizes back to exactly the bytes, and the only diagnostic is <c>PLY3910</c> for a byte
/// that is no token.
/// </summary>
public sealed class CbmBasicTokensFuzzTarget : IFuzzTarget {

  /// <inheritdoc/>
  public string Id => "cbmbasic-tokens";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    var content = input.ToArray().Where(value => value != 0).Take(255).ToArray();
    var listed = new DiagnosticBag();
    var text = string.Concat(CbmBasicV2Dialect.Instance.Detokenize(content, 10, listed).Select(token => token.Text));
    var read = new DiagnosticBag();
    Check(content, CbmBasicV2Dialect.Instance.Tokenize(text, 10, read), [.. listed.Items, .. read.Items]);
  }

  /// <summary>Fails a round trip that changed the bytes or reported anything but <c>PLY3910</c>.</summary>
  /// <param name="content">The content.</param>
  /// <param name="tokenized">The bytes its listing tokenized to.</param>
  /// <param name="diagnostics">The diagnostics of both directions.</param>
  /// <exception cref="InvalidOperationException">The round trip breaks the codec's contract.</exception>
  public static void Check(byte[] content, byte[] tokenized, IReadOnlyList<Diagnostic> diagnostics) {
    ArgumentNullException.ThrowIfNull(content);
    ArgumentNullException.ThrowIfNull(tokenized);
    ArgumentNullException.ThrowIfNull(diagnostics);
    if (diagnostics.Any(item => item.Code != "PLY3910"))
      throw new InvalidOperationException($"the round trip reported {string.Join(", ", diagnostics.Select(item => item.Code))}");
    if (!content.AsSpan().SequenceEqual(tokenized))
      throw new InvalidOperationException($"{Convert.ToHexString(content)} came back as {Convert.ToHexString(tokenized)}");
  }

}
