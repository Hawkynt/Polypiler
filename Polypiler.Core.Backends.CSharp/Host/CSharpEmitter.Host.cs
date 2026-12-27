using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>The rows of the capability table the host operations (ADR 0010) are written with.</summary>
public static class CSharpHostRows {

  /// <summary>The process: <c>Environment</c> and <c>Console.Error</c>, in every profile.</summary>
  public const string Process = "host process";

  /// <summary>The files (#1760): <c>FileStream</c> and the encodings of <c>System.Text</c>, in every profile.</summary>
  public const string Files = "host files";

  /// <summary>The clock (#2067): <c>DateTime</c>, <c>Stopwatch</c> and <c>Thread.Sleep</c>, in every profile.</summary>
  public const string Clock = "host clock";

  /// <summary><c>RuntimeInformation.IsOSPlatform</c>, which names the platform where <c>Environment.OSVersion</c> cannot tell Linux from macOS.</summary>
  public const string RuntimeInformation = "RuntimeInformation.IsOSPlatform";

  /// <summary><c>TimeZoneInfo</c>, which gives the zone's DST flag and names on Windows (#2077) from .NET Framework 3.5 on.</summary>
  public const string TimeZoneInfo = "TimeZoneInfo";

  /// <summary><c>IncrementalHash</c>, which hashes the digests (#2993) from .NET Framework 4.8, .NET Standard 2.0 and .NET Core on.</summary>
  public const string Digests = "IncrementalHash";

}

public static partial class CSharpEmitter {

  /// <summary>A host operation as the writer writes it, outside any module: how a test reaches the arms of its switches (#2978).</summary>
  internal static CsExpression HostOperation(IrHost operation) => Bare().HostNode(operation)!.Value.Node;

  /// <summary>An operation as the writer writes one of the files, outside any module (#2978).</summary>
  internal static CsExpression FileOperation(IrHost operation) => Bare().FileNode(operation);

  private static Writer Bare() => new(new IrModule("Host", []), CSharpProfile.Net100, CSharpCapabilities.Default, [], FloatMode.Accurate);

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
  /// A profile without the row <see cref="CSharpHostRows.Process"/> cannot write an operation of the
  /// process, one without <see cref="CSharpHostRows.Files"/> an operation of the files, one without
  /// <see cref="CSharpHostRows.Clock"/> an operation of the clock: <see cref="Inexpressible"/>, once
  /// per operation.
  /// </summary>
  private static IEnumerable<Diagnostic> HostProblems(IrModule module, CSharpProfile profile, CSharpCapabilities table)
    => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>()
      .Where(operation => !table.HasApi(Row(operation.Op), profile))
      .Select(operation => InexpressibleDescriptor.At(IrHostOperations.Refusal(operation.Op, profile.Name))).Distinct();

  /// <summary>The row of the capability table an operation needs.</summary>
  private static string Row(IrHostOp op) => IrHostOperations.IsFile(op) ? CSharpHostRows.Files : IrHostOperations.IsClock(op) ? CSharpHostRows.Clock
    : IrHostDigests.IsDigest(op) ? CSharpHostRows.Digests : CSharpHostRows.Process;

  private sealed partial class Writer {

    /// <summary>
    /// A host operation, or <see langword="null"/> for any other expression: the arguments after the
    /// program, a write in UTF-8 to standard output or error through the nested class <c>HostStreams</c>, <c>Environment.Exit</c>, an
    /// environment variable, the platform and the program's full path, a random number through the nested class <c>HostRandom</c>,
    /// secure random bytes through <c>HostSecureRandom</c> (#2687);
    /// the files through the nested class <c>HostFile</c>.
    /// </summary>
    internal (CsExpression Node, int Binding)? HostNode(IrExpr expression) {
      if (expression is not IrHost operation)
        return null;

      CsExpression node = operation.Op switch {
        IrHostOp.Arguments => CSharpFragments.Expression(
          $"new {CollectionsNamespace}List<string>({Environment}GetCommandLineArgs()).GetRange(1, {Environment}GetCommandLineArgs().Length - 1)"),
        IrHostOp.WriteOutput or IrHostOp.WriteError => new CsInvocation(
          new CsMemberAccess(CSharpFragments.Expression(this.Nested(CSharpHostFiles.HostStreamsName)), operation.Op == IrHostOp.WriteOutput ? "Out" : "Err"), [this.Text(operation.Arguments[0])]),
        IrHostOp.Exit => new CsInvocation(CSharpFragments.Expression(Environment + "Exit"), [this.Stored(operation.Arguments[0])]),
        IrHostOp.Environment => new CsInvocation(CSharpFragments.Expression(Environment + "GetEnvironmentVariable"), [this.Stored(operation.Arguments[0])]),
        IrHostOp.Platform => CSharpFragments.Expression(this._table.HasApi(CSharpHostRows.RuntimeInformation, this._profile) ? RuntimePlatform : FrameworkPlatform),
        IrHostOp.Program => CSharpFragments.Expression($"global::System.IO.Path.GetFullPath({Environment}GetCommandLineArgs()[0])"),
        IrHostOp.Random => new CsInvocation(new CsMemberAccess(CSharpFragments.Expression(this.Nested(CSharpHostFiles.HostRandomName)), "Next"), []),
        IrHostOp.SecureRandomBytes => new CsInvocation(new CsMemberAccess(CSharpFragments.Expression(this.Nested(CSharpHostFiles.HostSecureRandomName)), "Bytes"), [this.Stored(operation.Arguments[0])]),
        // The digests (#2993): IncrementalHash of the algorithm, appended through HostDigest, which checks the range as the IR does.
        IrHostOp.DigestNew => CSharpFragments.Expression($"global::System.Security.Cryptography.IncrementalHash.CreateHash(global::System.Security.Cryptography.HashAlgorithmName.{((IrStrConst)operation.Arguments[0]).Value.Replace("-", "", System.StringComparison.Ordinal)})"),
        IrHostOp.DigestUpdate => new CsInvocation(new CsMemberAccess(CSharpFragments.Expression(this.Nested(CSharpHostFiles.HostDigestName)), "Update"), [.. operation.Arguments.Select(this.Stored)]),
        IrHostOp.DigestFinish => new CsInvocation(new CsMemberAccess(this.Operand(operation.Arguments[0], Primary), "GetHashAndReset"), []),
        _ when IrHostOperations.IsClock(operation.Op) => this.ClockNode(operation),
        _ when IrHostOperations.IsFile(operation.Op) => this.FileNode(operation),
        // An operation without an arm is a defect of this switch, never an operation of the files (#2978).
        _ => throw Unwritten(operation)
      };
      return (node with { Type = operation.Type }, Primary);
    }

    /// <summary>An operation of the clock (#2068): a method of the nested class <c>HostClock</c>.</summary>
    private CsExpression ClockNode(IrHost operation) {
      var type = CSharpFragments.Expression(this.Nested(CSharpHostFiles.HostClockName));
      var method = operation.Op switch {
        IrHostOp.WallClock => "Wall",
        IrHostOp.LocalOffset => "Offset",
        IrHostOp.MonotonicClock => "Monotonic",
        IrHostOp.LocalIsDst => "IsDst",
        IrHostOp.LocalAbbreviation => "Abbreviation",
        _ => "Sleep"
      };
      return new CsInvocation(new CsMemberAccess(type, method), [.. operation.Arguments.Select(this.Stored)]);
    }

    /// <summary>
    /// An operation of the files: <c>HostFile.Open</c> with the mode, the encoding and the newline
    /// handling as numbers, the read and write of text or bytes by the kind of the file, its close,
    /// <c>HostFile.Exists</c>, <c>HostFile.Remove</c>, standard input as <c>HostFile.Input</c>, the
    /// directories' <c>HostFile.MakeDirectory</c>, <c>HostFile.RemoveDirectory</c>, <c>HostFile.List</c>
    /// and <c>HostFile.Size</c> (#1942), and the status of a path, <c>HostFile.IsDirectory</c>,
    /// <c>HostFile.Modified</c>, <c>HostFile.Rename</c> and <c>HostFile.WorkingDirectory</c> (#2720), and a
    /// file as a stream of bytes, <c>HostFile.StreamOpen</c> and <c>HostFile.StreamCreate</c> (#2745).
    /// </summary>
    internal CsExpression FileNode(IrHost operation) {
      var type = CSharpFragments.Expression(this.Nested(CSharpHostFiles.HostFileName));
      if (operation.Op is IrHostOp.Input or IrHostOp.WorkingDirectory or IrHostOp.Rename or IrHostOp.StreamOpen or IrHostOp.StreamCreate)
        return new CsInvocation(new CsMemberAccess(type, operation.Op.ToString()), [.. operation.Arguments.Select(this.Stored)]);

      var binary = operation.Arguments[0].Type == IrHostFiles.BinaryFileType;
      return operation.Op switch {
        IrHostOp.Open => new CsInvocation(new CsMemberAccess(type, "Open"), [
          this.Stored(operation.Arguments[0]),
          new CsIntegerLiteral((int)operation.File!.Mode),
          new CsIntegerLiteral((int)(operation.File.Encoding ?? 0)),
          new CsIntegerLiteral((int)(operation.File.Newline ?? 0))
        ]),
        IrHostOp.Read or IrHostOp.ReadLine => new CsInvocation(new CsMemberAccess(this.Operand(operation.Arguments[0], Primary), binary ? "ReadBytes" : "ReadText"), [new CsBooleanLiteral(operation.Op == IrHostOp.ReadLine)]),
        IrHostOp.WriteFile => new CsInvocation(new CsMemberAccess(this.Operand(operation.Arguments[0], Primary), binary ? "WriteBytes" : "WriteText"), [this.Stored(operation.Arguments[1])]),
        IrHostOp.Close => new CsInvocation(new CsMemberAccess(this.Operand(operation.Arguments[0], Primary), "Close"), []),
        IrHostOp.Exists or IrHostOp.Remove or IrHostOp.MakeDirectory or IrHostOp.RemoveDirectory or IrHostOp.List or IrHostOp.Size or IrHostOp.IsDirectory or IrHostOp.Modified
          => new CsInvocation(new CsMemberAccess(type, operation.Op.ToString()), [this.Stored(operation.Arguments[0])]),
        _ => throw Unwritten(operation)
      };
    }

    /// <summary>The failure of a host operation the switches have no arm for (#2978): a defect of the backend, which writes no other operation in its place.</summary>
    private static ArgumentException Unwritten(IrHost operation)
      => new($"The host operation '{IrHostOperations.Name(operation.Op)}' has no form in the C# backend.", nameof(operation));

  }

}
