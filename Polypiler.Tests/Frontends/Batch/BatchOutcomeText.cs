using System.Text;
using Polypiler.Core.Frontends.Batch;

namespace Polypiler.Tests.Frontends.Batch;

/// <summary>
/// The Batch frontend's answer to a source as text: the lifted module as IR, one statement per line,
/// or every diagnostic as <c>line: code: message</c>. The goldens of the fixtures and the probes seal
/// this text, so the generated parser of #1644 must reproduce it byte for byte.
/// </summary>
internal static class BatchOutcomeText {

  public static string Of(string file, string source) {
    var result = BatchFrontend.Import(file, source);
    if (result.Diagnostics.Count != 0) {
      var text = new StringBuilder();
      foreach (var diagnostic in result.Diagnostics)
        text.Append($"{diagnostic.Line}: {diagnostic.Code}: {diagnostic.Message}\n");

      return text.ToString();
    }

    return BatchIrText.Of(result.Module!);
  }

}
