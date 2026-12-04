using System;

namespace Polypiler.Core.Types;

/// <summary>The diagnostics of the type registry (#133), thrown as <see cref="TypeRegistryException"/>.</summary>
public static class TypeDiagnostics {

  /// <summary><c>PLY0200</c>: a spelling names no type.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unknown = new("PLY0200", DiagnosticSeverity.Error, ExitCode.InvalidSource, "unknown type '{0}'", "types.registry.unknown");

  /// <summary><c>PLY0201</c>: a type, or an alias in its namespace, is registered a second time.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Duplicate = new("PLY0201", DiagnosticSeverity.Error, ExitCode.InternalError, "type '{0}' is already registered", "types.registry.duplicate");

  /// <summary><c>PLY0202</c>: a descriptor, an alias or a contract that says something impossible.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Invalid = new("PLY0202", DiagnosticSeverity.Error, ExitCode.InternalError, "invalid descriptor for '{0}': {1}", "types.registry.invalid");

  /// <summary><c>PLY0203</c>: a conversion no contract defines.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NoConversion = new("PLY0203", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "no conversion from {0} to {1} is defined", "types.registry.conversion");

  /// <summary><c>PLY0204</c>: a name without a namespace that aliases different types in different namespaces.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Ambiguous = new("PLY0204", DiagnosticSeverity.Error, ExitCode.InvalidSource, "alias '{0}' is ambiguous without a namespace: {1}", "types.registry.ambiguous");

}

/// <summary>A refusal of the type registry, with the diagnostic that says why.</summary>
public sealed class TypeRegistryException : Exception {

  /// <summary>Creates the exception of a diagnostic.</summary>
  /// <param name="descriptor">The registered code.</param>
  /// <param name="arguments">The values of its message's placeholders.</param>
  public TypeRegistryException(DiagnosticDescriptor descriptor, params object[] arguments)
    : this(Diagnostic.Create(descriptor, null, arguments)) { }

  private TypeRegistryException(Diagnostic diagnostic) : base($"{diagnostic.Code}: {diagnostic.Message}") => this.Diagnostic = diagnostic;

  /// <summary>Why the registry refused.</summary>
  public Diagnostic Diagnostic { get; }

}
