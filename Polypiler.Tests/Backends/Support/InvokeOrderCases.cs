namespace Polypiler.Backends.Testing;

/// <summary>
/// The call of a function value whose middle argument assigns a variable (#3744): the callee, the arguments
/// left of the assignment and the assignment, then the argument right of it, each with its effect on a log
/// the result spells.
/// </summary>
internal static class InvokeOrderCases {

  /// <summary>The JavaScript source: a callee and three arguments with effects, the middle one an assignment.</summary>
  public const string Script = """
    class Log {
      constructor(f) { this.v = 0; this.f = f; }
      add(d) { this.v = (this.v * 10 + d) | 0; return d; }
      pick() { this.v = (this.v * 10 + 5) | 0; return this.f; }
    }
    export function ordered(k) {
      const log = new Log((p, q, r) => ((p | 0) * 100 + (q | 0) * 10 + (r | 0)) | 0);
      let x = k | 0;
      const r = log.pick()(log.add(1), (x = (x + log.v) | 0), log.add(3));
      return (r * 1000 + log.v) | 0;
    }
    """;

  /// <summary>What node 22 gives for each argument; an order that hoisted the assignment first would read 0 for 51.</summary>
  public static readonly (int Argument, string Value)[] Node = [(0, "613513"), (2, "633513"), (-7, "543513")];

}
