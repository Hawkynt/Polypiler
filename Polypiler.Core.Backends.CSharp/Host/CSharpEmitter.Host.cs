using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>The rows of the capability table the host operations (ADR 0010) are written with.</summary>
public static class CSharpHostRows {

  /// <summary>The process: <c>Environment</c> and <c>Console.Error</c>, in every profile.</summary>
  public const string Process = "host process";

  /// <summary><c>RuntimeInformation.IsOSPlatform</c>, which names the platform where <c>Environment.OSVersion</c> cannot tell Linux from macOS.</summary>
  public const string RuntimeInformation = "RuntimeInformation.IsOSPlatform";

}

public static partial class CSharpEmitter {

  private const string Environment = "global::System.Environment.";

  /// <summary>
  /// The platform as <c>RuntimeInformation</c> names it, which .NET Standard 2.0 and .NET Core have.
  /// </summary>
  private const string RuntimePlatform =
    "(global::System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(global::System.Runtime.InteropServices.OSPlatform.Windows) ? \"windows\""
    + " : global::System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(global::System.Runtime.InteropServices.OSPlatform.Linux) ? \"linux\""
    + " : global::System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(global::System.Runtime.InteropServices.OSPlatform.OSX) ? \"darwin\" : \"other\")";

  /// <summary>
  /// The platform as <c>Environment.OSVersion</c> names it in the .NET Framework: Windows, Unix as Linux,
  /// and Mono's value 6 for macOS, which <c>PlatformID.MacOSX</c> names from .NET Framework 3.5 on.
  /// </summary>
  private const string FrameworkPlatform =
    "(" + Environment + "OSVersion.Platform == global::System.PlatformID.Win32NT ? \"windows\""
    + " : " + Environment + "OSVersion.Platform == global::System.PlatformID.Unix ? \"linux\""
    + " : (int)" + Environment + "OSVersion.Platform == 6 ? \"darwin\" : \"other\")";

  /// <summary>
  /// A profile without the row <see cref="CSharpHostRows.Process"/> cannot write a host operation:
  /// <see cref="Inexpressible"/>, once per operation.
  /// </summary>
  private static IEnumerable<Diagnostic> HostProblems(IrModule module, CSharpProfile profile, CSharpCapabilities table)
    => table.HasApi(CSharpHostRows.Process, profile) ? []
      : module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>()
        .Select(operation => InexpressibleDescriptor.At(IrHostOperations.Refusal(operation.Op, profile.Name))).Distinct();

  private sealed partial class Writer {

    /// <summary>
    /// A host operation, or <see langword="null"/> for any other expression: the arguments after the
    /// program, a write to <c>Console.Out</c> or <c>Console.Error</c>, <c>Environment.Exit</c>, an
    /// environment variable and the platform.
    /// </summary>
    private (CsExpression Node, int Binding)? HostNode(IrExpr expression) {
      if (expression is not IrHost operation)
        return null;

      CsExpression node = operation.Op switch {
        IrHostOp.Arguments => CSharpFragments.Expression(
          $"new {CollectionsNamespace}List<string>({Environment}GetCommandLineArgs()).GetRange(1, {Environment}GetCommandLineArgs().Length - 1)"),
        IrHostOp.WriteOutput => new CsInvocation(CSharpFragments.Expression("global::System.Console.Out.Write"), [this.Text(operation.Arguments[0])]),
        IrHostOp.WriteError => new CsInvocation(CSharpFragments.Expression("global::System.Console.Error.Write"), [this.Text(operation.Arguments[0])]),
        IrHostOp.Exit => new CsInvocation(CSharpFragments.Expression(Environment + "Exit"), [this.Stored(operation.Arguments[0])]),
        IrHostOp.Environment => new CsInvocation(CSharpFragments.Expression(Environment + "GetEnvironmentVariable"), [this.Stored(operation.Arguments[0])]),
        _ => CSharpFragments.Expression(this._table.HasApi(CSharpHostRows.RuntimeInformation, this._profile) ? RuntimePlatform : FrameworkPlatform)
      };
      return (node with { Type = operation.Type }, Primary);
    }

  }

}
