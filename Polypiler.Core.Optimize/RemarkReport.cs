using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize;

/// <summary>
/// The remarks of the optimizer as a person and as a tool read them (#1998): the lines of
/// <c>--explain-opt</c> and the JSON of <c>--remarks</c>, both grouped by rule, the rules in the
/// order they first remarked, the remarks of a rule in the order they happened.
/// </summary>
public static class RemarkReport {

  /// <summary>The version of the JSON form, which <c>spec/schemas/remarks.schema.json</c> describes.</summary>
  public const int SchemaVersion = 1;

  /// <summary>
  /// The lines of <c>--explain-opt</c>. An application is <c>O0100 rotate from a shift pair: 'F' statement 1</c>,
  /// followed by <c>O0121 applied: &lt;what was proven&gt; [proof: &lt;proof&gt;]</c> when it needed a proof; a refusal is
  /// <c>O0100 not applied (effects): 'G' statement 1: operand may trap or have effects</c>.
  /// </summary>
  /// <param name="result">What the optimizer made of a module.</param>
  /// <returns>The lines.</returns>
  public static IEnumerable<string> Lines(OptimizationResult result) {
    var names = result.Applications.GroupBy(application => application.Id).ToDictionary(group => group.Key, group => group.First().Name);
    foreach (var remark in Grouped(result.Remarks))
      if (remark is AppliedRemark applied) {
        yield return $"{applied.Rule} {names[applied.Rule]}: {applied.Site}";
        if (applied.Proof is not null)
          yield return $"{applied.Rule} applied: {applied.Detail} [proof: {applied.Proof}]";
      } else {
        var refused = (RefusedRemark)remark;
        yield return $"{refused.Rule} not applied ({RewriteRemark.NameOf(refused.Reason)}): {refused.Site}: {refused.Detail}";
      }
  }

  /// <summary>The JSON of <c>--remarks</c>: the schema version and every remark, grouped by rule.</summary>
  /// <param name="remarks">The remarks, in the order they happened.</param>
  /// <returns>The JSON text, indented, with LF line ends and a final line end.</returns>
  public static string Json(IReadOnlyList<RewriteRemark> remarks) {
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" })) {
      writer.WriteStartObject();
      writer.WriteNumber("schemaVersion", SchemaVersion);
      writer.WriteStartArray("remarks");
      foreach (var remark in Grouped(remarks)) {
        writer.WriteStartObject();
        writer.WriteString("rule", remark.Rule);
        writer.WriteString("function", remark.Site.Function);
        writer.WriteString("statement", remark.Site.Position);
        if (remark is AppliedRemark applied) {
          writer.WriteString("status", "applied");
          if (applied.Proof is not null) {
            writer.WriteString("proof", applied.Proof);
            writer.WriteString("detail", applied.Detail);
          }
        } else {
          var refused = (RefusedRemark)remark;
          writer.WriteString("status", "refused");
          writer.WriteString("reason", RewriteRemark.NameOf(refused.Reason));
          writer.WriteString("detail", refused.Detail);
        }

        writer.WriteEndObject();
      }

      writer.WriteEndArray();
      writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
  }

  private static IEnumerable<RewriteRemark> Grouped(IEnumerable<RewriteRemark> remarks) => remarks.GroupBy(remark => remark.Rule).SelectMany(group => group);

}
