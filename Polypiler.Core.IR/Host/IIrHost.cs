using System;
using System.Collections.Generic;
using System.Text;

namespace Polypiler.Core.IR;

/// <summary>The streams a host operation writes to.</summary>
public enum IrHostStream {

  /// <summary>Standard output.</summary>
  Output,

  /// <summary>Standard error.</summary>
  Error

}

/// <summary>The process the interpreter runs the host operations of a module against (ADR 0010).</summary>
public interface IIrHost {

  /// <summary>The command-line arguments after the program.</summary>
  IReadOnlyList<string> Arguments { get; }

  /// <summary>The platform, one of <see cref="IrHostOperations.Platforms"/>.</summary>
  string Platform { get; }

  /// <summary>Writes text to a stream, without a terminator.</summary>
  /// <param name="stream">The stream.</param>
  /// <param name="text">The text.</param>
  void Write(IrHostStream stream, string text);

  /// <summary>The value of an environment variable.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The value, or <see langword="null"/> when it is not set.</returns>
  string? Environment(string name);

}

/// <summary>
/// A host of fixed arguments, environment and platform that records what is written: the one the tests
/// run a module against. A line <see cref="IrWriteLine"/> writes goes to standard output with <c>\n</c>.
/// </summary>
/// <param name="arguments">The command-line arguments.</param>
/// <param name="environment">The environment variables that are set.</param>
/// <param name="platform">The platform, one of <see cref="IrHostOperations.Platforms"/>.</param>
public sealed class FixedHost(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, string platform = "linux") : IIrHost {

  private readonly StringBuilder _output = new();
  private readonly StringBuilder _error = new();

  /// <inheritdoc />
  public IReadOnlyList<string> Arguments { get; } = arguments;

  /// <inheritdoc />
  public string Platform { get; } = platform;

  /// <summary>What was written to standard output.</summary>
  public string Output => this._output.ToString();

  /// <summary>What was written to standard error.</summary>
  public string Error => this._error.ToString();

  /// <inheritdoc />
  public void Write(IrHostStream stream, string text) => (stream == IrHostStream.Output ? this._output : this._error).Append(text);

  /// <inheritdoc />
  public string? Environment(string name) => environment.TryGetValue(name, out var value) ? value : null;

}

/// <summary>
/// Thrown by the interpreter for <see cref="IrHostOp.Exit"/>: no exception of the IR, so no catch of the
/// program stops it and no finally block runs. The caller of the module catches it.
/// </summary>
/// <param name="status">The exit status.</param>
public sealed class IrExitException(int status) : Exception($"The program exited with the status {status}.") {

  /// <summary>The exit status.</summary>
  public int Status { get; } = status;

}
