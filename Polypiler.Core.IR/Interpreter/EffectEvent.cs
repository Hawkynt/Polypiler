using System;

namespace Polypiler.Core.IR.Interpreter;

/// <summary>
/// One observable effect of a run (#119, PRD §17.1), in the order the run had it: a line written to the
/// standard output, an event an external's model emitted, an event an operation's evaluator emitted.
/// </summary>
/// <param name="Channel">What the effect reaches: <c>stdout</c>, a device such as <c>vic2</c>, a file.</param>
/// <param name="Kind">What happened there, such as <c>Write</c> or <c>Device.Write</c>.</param>
/// <param name="Payload">What it carried, as text the same on every host: the line written, the values separated by spaces.</param>
public sealed record EffectEvent(string Channel, string Kind, string Payload) {

  /// <summary>The channel of the standard output, whose events are the lines a run writes.</summary>
  public const string StandardOutput = "stdout";

  /// <summary>The kind of an event of <see cref="StandardOutput"/>.</summary>
  public const string Write = "Write";

  /// <summary>The event as a trace prints it: <c>Kind:Channel Payload</c>, such as <c>Device.Write:vic2 53280 0</c>.</summary>
  /// <returns>The text.</returns>
  public override string ToString() => this.Payload.Length == 0 ? $"{this.Kind}:{this.Channel}" : $"{this.Kind}:{this.Channel} {this.Payload}";

  /// <summary>Checks the parts of an event made by a model or an evaluator.</summary>
  internal EffectEvent Checked() {
    ArgumentException.ThrowIfNullOrEmpty(this.Channel, nameof(this.Channel));
    ArgumentException.ThrowIfNullOrEmpty(this.Kind, nameof(this.Kind));
    ArgumentNullException.ThrowIfNull(this.Payload, nameof(this.Payload));
    return this;
  }

}
