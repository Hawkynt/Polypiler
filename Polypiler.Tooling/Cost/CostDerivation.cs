using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Polypiler.Tooling.Cost;

/// <summary>A cost-harness report that cannot be turned into a cost profile.</summary>
/// <param name="message">What is wrong, naming the report.</param>
public sealed class CostReportException(string message) : Exception(message);

/// <summary>
/// Turns a report of the cost harness (<c>tests/benchmarks/cost</c>, written by <c>cost-bench.yml</c>) into the
/// text of a <c>cost.yaml</c> (#2201), by one fixed rule:
/// <list type="bullet">
/// <item>the latency of a form is <c>round(10 × (t − t_loop) / (t_add − t_loop))</c>, at least 1, rounded half away
/// from zero, where <c>t</c> is the form's time per operation, <c>t_loop</c> that of the empty loop and <c>t_add</c>
/// that of <c>Add.u32</c> in the same launch; the ratio taken is the median over the launches;</item>
/// <item><c>loop.overhead</c> is <c>round(10 × unroll × t_loop / (t_add − t_loop))</c>, the median over the launches;</item>
/// <item>a size and an allocation count are copied from the report, which counted them from the form; memory is 0;</item>
/// <item>a helper's <c>call</c> takes the measured latency, its <c>body</c> latency 0 (the body runs inside the call);</item>
/// <item><c>default</c> is the cost of <c>Add.u32</c>; <c>unknownTripCount</c> is <see cref="UnknownTripCount"/>,
/// the count the cost model assumes, which no harness measures.</item>
/// </list>
/// The derivation compares no number with anything: time is record only (ADR 0006).
/// </summary>
public static class CostDerivation {

  /// <summary>The operation every latency is relative to: its own latency is 10.</summary>
  public const string Baseline = "Add.u32";

  /// <summary>The latency of <see cref="Baseline"/>; a latency is in its tenths.</summary>
  public const long Scale = 10;

  /// <summary>The trip count of a loop whose count is unknown, as in every profile of the repository.</summary>
  public const long UnknownTripCount = 16;

  private static readonly string[] _formOrder = ["native", "sequence", "helper"];

  /// <summary>The latency of a time by the rule: <c>round(10 × (t − loop) / (add − loop))</c>, at least 1.</summary>
  /// <param name="ratio">The median of <c>(t − loop) / (add − loop)</c> over the launches.</param>
  /// <returns>The latency.</returns>
  public static long Latency(double ratio) => Math.Max(1L, (long)Math.Round(Scale * ratio, MidpointRounding.AwayFromZero));

  /// <summary>The median of the values; of an even count, the mean of the middle two.</summary>
  /// <param name="values">The values, at least one.</param>
  /// <returns>The median.</returns>
  public static double Median(IReadOnlyList<double> values) {
    ArgumentNullException.ThrowIfNull(values);
    if (values.Count == 0)
      throw new ArgumentException("no values", nameof(values));
    var sorted = values.Order().ToArray();
    var middle = sorted.Length / 2;
    return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
  }

  /// <summary>Derives the text of the <c>cost.yaml</c> of a target profile from a report.</summary>
  /// <param name="json">The report.</param>
  /// <param name="reportPath">The report's path as the file will cite it: relative to the repository root, with <c>/</c>.</param>
  /// <param name="target">The target profile, <c>&lt;language&gt;/&lt;profile&gt;</c>; the report must be of it.</param>
  /// <returns>The text.</returns>
  /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
  /// <exception cref="CostReportException">The report is malformed, of another profile, or has no usable baseline.</exception>
  public static string Derive(string json, string reportPath, string target) {
    ArgumentNullException.ThrowIfNull(json);
    ArgumentNullException.ThrowIfNull(reportPath);
    ArgumentNullException.ThrowIfNull(target);
    JsonDocument document;
    try {
      document = JsonDocument.Parse(json);
    } catch (JsonException exception) {
      throw Problem(reportPath, $"not valid JSON: {exception.Message}");
    }

    using (document) {
      var root = document.RootElement;
      if (root.ValueKind != JsonValueKind.Object)
        throw Problem(reportPath, "an object is required");

      var language = Text(root, "language", reportPath);
      var profile = Text(root, "profile", reportPath);
      if ($"{language}/{profile}" != target)
        throw Problem(reportPath, $"it measures '{language}/{profile}', not '{target}'");

      var unroll = Number(Member(root, "method", reportPath), "unroll", reportPath, "method.unroll");
      var launches = Launches(Member(root, "launches", reportPath), reportPath);
      var forms = Member(root, "forms", reportPath);
      if (forms.ValueKind != JsonValueKind.Object)
        throw Problem(reportPath, "forms: an object is required");

      var text = new StringBuilder();
      text.Append(CultureInfo.InvariantCulture, $"# The cost profile of {target}, derived by `polypiler-tooling cost derive` from the report and run under\n");
      text.Append("# `source` (#2201): measure again with the workflow cost-bench.yml and derive, never edit by hand.\n");
      text.Append(CultureInfo.InvariantCulture, $"# A latency is in tenths of {Baseline} on the same runtime; a size is in {Text(Member(root, "method", reportPath), "size", reportPath)}.\n");
      text.Append(CultureInfo.InvariantCulture, $"profile: {profile}\n");
      text.Append("source:\n");
      text.Append("  kind: measured\n");
      text.Append(CultureInfo.InvariantCulture, $"  report: {Quote(reportPath)}\n");
      text.Append(CultureInfo.InvariantCulture, $"  run: {Quote(Text(root, "run", reportPath))}\n");
      text.Append(CultureInfo.InvariantCulture, $"  machine: {Quote(Text(root, "machine", reportPath))}\n");
      text.Append(CultureInfo.InvariantCulture, $"  runtime: {Quote(Text(root, "runtime", reportPath))}\n");
      text.Append(CultureInfo.InvariantCulture, $"unknownTripCount: {UnknownTripCount}\n");

      var baseline = Member(Member(forms, Baseline, reportPath, $"forms.{Baseline}"), "native", reportPath, $"forms.{Baseline}.native");
      text.Append(CultureInfo.InvariantCulture, $"default: {Cost(Scale, baseline, reportPath, $"forms.{Baseline}.native")}\n");
      var overhead = Median([.. launches.Select(launch => unroll * launch.Loop / (launch.Add - launch.Loop))]);
      text.Append(CultureInfo.InvariantCulture, $"loop: {{ overhead: {(long)Math.Round(Scale * overhead, MidpointRounding.AwayFromZero)} }}\n");
      text.Append("operations:\n");
      foreach (var operation in forms.EnumerateObject()) {
        text.Append(CultureInfo.InvariantCulture, $"  {operation.Name}:\n");
        if (operation.Value.ValueKind != JsonValueKind.Object)
          throw Problem(reportPath, $"forms.{operation.Name}: an object is required");
        foreach (var form in operation.Value.EnumerateObject().OrderBy(form => Array.IndexOf(_formOrder, form.Name))) {
          var key = $"forms.{operation.Name}.{form.Name}";
          if (!_formOrder.Contains(form.Name))
            throw Problem(reportPath, $"{key}: not a form (native, sequence, helper)");
          var latency = Latency(Median([.. launches.Select(launch => (launch.Time(operation.Name, form.Name, reportPath) - launch.Loop) / (launch.Add - launch.Loop))]));
          if (form.Name != "helper") {
            text.Append(CultureInfo.InvariantCulture, $"    {form.Name}: {Cost(latency, form.Value, reportPath, key)}\n");
            continue;
          }
          text.Append("    helper:\n");
          text.Append(CultureInfo.InvariantCulture, $"      call: {Cost(latency, Member(form.Value, "call", reportPath, key + ".call"), reportPath, key + ".call")}\n");
          text.Append(CultureInfo.InvariantCulture, $"      body: {Cost(0, Member(form.Value, "body", reportPath, key + ".body"), reportPath, key + ".body")}\n");
        }
      }
      return text.ToString();
    }
  }

  private sealed record Launch(int Index, double Loop, double Add, JsonElement Forms) {

    public double Time(string operation, string form, string reportPath) {
      if (!this.Forms.TryGetProperty(operation, out var forms) || forms.ValueKind != JsonValueKind.Object
          || !forms.TryGetProperty(form, out var time) || time.ValueKind != JsonValueKind.Number)
        throw Problem(reportPath, $"launch {this.Index + 1} has no time of {operation} {form}");
      return time.GetDouble();
    }

  }

  private static List<Launch> Launches(JsonElement element, string reportPath) {
    if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() == 0)
      throw Problem(reportPath, "launches: a non-empty list is required");

    var result = new List<Launch>();
    foreach (var launch in element.EnumerateArray()) {
      var index = result.Count;
      var forms = launch.ValueKind == JsonValueKind.Object && launch.TryGetProperty("forms", out var value) ? value : default;
      var loop = launch.ValueKind == JsonValueKind.Object && launch.TryGetProperty("loop", out var time) && time.ValueKind == JsonValueKind.Number
        ? time.GetDouble() : throw Problem(reportPath, $"launch {index + 1} has no time of the empty loop");
      if (forms.ValueKind != JsonValueKind.Object || !forms.TryGetProperty(Baseline, out var add) || add.ValueKind != JsonValueKind.Object
          || !add.TryGetProperty("native", out var native) || native.ValueKind != JsonValueKind.Number)
        throw Problem(reportPath, $"launch {index + 1} has no time of {Baseline}, which every latency is relative to");
      var baseline = native.GetDouble();
      if (baseline <= loop)
        throw Problem(reportPath, $"launch {index + 1}: {Baseline} ({Format(baseline)} ns) is not slower than the empty loop ({Format(loop)} ns)");
      result.Add(new(index, loop, baseline, forms));
    }
    return result;
  }

  private static string Cost(long latency, JsonElement form, string reportPath, string key) {
    var size = Number(form, "size", reportPath, key + ".size");
    var allocations = form.TryGetProperty("allocations", out _) ? Number(form, "allocations", reportPath, key + ".allocations") : 0;
    return allocations == 0
      ? string.Create(CultureInfo.InvariantCulture, $"{{ latency: {latency}, size: {size} }}")
      : string.Create(CultureInfo.InvariantCulture, $"{{ latency: {latency}, size: {size}, allocations: {allocations} }}");
  }

  private static JsonElement Member(JsonElement element, string name, string reportPath, string? key = null)
    => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : throw Problem(reportPath, $"{key ?? name} is missing");

  private static string Text(JsonElement element, string name, string reportPath)
    => Member(element, name, reportPath) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text
      ? text : throw Problem(reportPath, $"{name}: a non-empty string is required");

  private static long Number(JsonElement element, string name, string reportPath, string key)
    => Member(element, name, reportPath, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) && number >= 0
      ? number : throw Problem(reportPath, $"{key}: a non-negative integer is required");

  private static string Format(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

  private static string Quote(string text) {
    var result = new StringBuilder("\"");
    foreach (var c in text)
      result.Append(c switch {
        '"' => "\\\"",
        '\\' => "\\\\",
        < ' ' => string.Create(CultureInfo.InvariantCulture, $"\\x{(int)c:x2}"),
        _ => c.ToString()
      });
    return result.Append('"').ToString();
  }

  private static CostReportException Problem(string reportPath, string problem) => new($"report '{reportPath}': {problem}");

}
