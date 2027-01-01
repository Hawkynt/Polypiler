using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow.Verification;

/// <summary>The signature of a function a DIR function may call: its parameter types and its return type.</summary>
/// <param name="Parameters">The types of the parameters, in order.</param>
/// <param name="ReturnType">The type it returns; <c>void</c> for none.</param>
public sealed record DirSignature(IReadOnlyList<IrType> Parameters, IrType ReturnType) {

  /// <summary>The types of the parameters, in order.</summary>
  public IReadOnlyList<IrType> Parameters { get; } = Parameters ?? throw new ArgumentNullException(nameof(Parameters));

}

/// <summary>
/// What <see cref="DirVerifier"/> knows beyond the function it checks: the signatures of the functions of
/// the module, against which calls and the function's own parameters are checked, and the rules that
/// operation families add (<see cref="DirVerifierRuleRegistry"/>).
/// </summary>
public sealed class DirModuleContext {

  private readonly Dictionary<string, DirSignature> _signatures;

  /// <summary>A context of signatures and rules.</summary>
  /// <param name="signatures">The signature of each function, by name.</param>
  /// <param name="rules">The rules to run on every instruction; <see langword="null"/> for none.</param>
  public DirModuleContext(IEnumerable<KeyValuePair<string, DirSignature>> signatures, DirVerifierRuleRegistry? rules = null) {
    ArgumentNullException.ThrowIfNull(signatures);
    this._signatures = new Dictionary<string, DirSignature>(signatures, StringComparer.Ordinal);
    this.Rules = rules ?? new DirVerifierRuleRegistry();
  }

  /// <summary>The context that knows no function and runs no rule.</summary>
  public static DirModuleContext Empty { get; } = new([]);

  /// <summary>The rules run on every instruction.</summary>
  public DirVerifierRuleRegistry Rules { get; }

  /// <summary>The context of a DIR module: the signature of each of its functions.</summary>
  /// <param name="module">The module.</param>
  /// <param name="rules">The rules to run; <see langword="null"/> for none.</param>
  /// <returns>The context.</returns>
  public static DirModuleContext Of(DirModule module, DirVerifierRuleRegistry? rules = null) {
    ArgumentNullException.ThrowIfNull(module);
    return new(module.Functions.Select(function => KeyValuePair.Create(function.Name, new DirSignature([.. function.Parameters.Select(function.TypeOf)], function.ReturnType))), rules);
  }

  /// <summary>The context of the tree module a DIR function was converted from: the signature each function has there.</summary>
  /// <param name="module">The module.</param>
  /// <param name="rules">The rules to run; <see langword="null"/> for none.</param>
  /// <returns>The context.</returns>
  public static DirModuleContext Of(IrModule module, DirVerifierRuleRegistry? rules = null) {
    ArgumentNullException.ThrowIfNull(module);
    return new(module.Functions.Select(function => KeyValuePair.Create(function.Name, new DirSignature([.. function.Parameters.Select(parameter => parameter.Type)], function.ReturnType))), rules);
  }

  /// <summary>The signature of a function.</summary>
  /// <param name="function">The name of the function.</param>
  /// <returns>The signature; <see langword="null"/> for a function the context does not know.</returns>
  public DirSignature? SignatureOf(string function) => this._signatures.GetValueOrDefault(function);

}
