using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The process, the clock and random numbers of the host (#3059, ADR 0010): a function of Go's own library
  // where one call is the operation, a helper where it is more. The files are in GoEmitter.Files.cs.
  private sealed partial class Writer {

    /// <summary>The variable that holds when the package was loaded, from which the monotonic clock counts; <see langword="null"/> until one is read.</summary>
    private string? _start;

    /// <summary>The encoding of the standard streams of the module written.</summary>
    private IrTextEncoding _streams;

    /// <summary>A write, the exit, a sleep or an operation on a file as statements; <see langword="null"/> for an operation that is a value.</summary>
    private IEnumerable<GoStmt>? HostChange(IrHost operation) {
      switch (operation.Op) {
        case IrHostOp.WriteOutput or IrHostOp.WriteError: {
          var stream = Member("os", operation.Op == IrHostOp.WriteOutput ? "Stdout" : "Stderr");
          var text = operation.Arguments[0];
          if (text is IrNull)
            return [];

          if (!this.MayBeNull(text))
            return [new GoExprStmt(this.Write(stream, this.Expression(text)))];

          var pointer = this.Named(this.Expression(this.Nullable(text)), _nullableString);
          return [new GoIf(null, new GoBinary(pointer, "!=", Name("nil")) { Type = IrType.Bool }, new GoBlock([new GoExprStmt(this.Write(stream, new GoStar(pointer) { Type = IrType.String }))]), null)];
        }
        case IrHostOp.Exit:
          return [new GoExprStmt(Call(Member("os", "Exit"), this.Converted("int", operation.Arguments[0])))];
        case IrHostOp.Sleep:
          return [new GoExprStmt(Call(Member("time", "Sleep"), this.Converted(Member("time", "Duration"), operation.Arguments[0])))];
        case IrHostOp.DigestUpdate:
          return [new GoExprStmt(this.CallHelper(GoHelpers.HostDigestUpdate, operation.Type, this.Operands(operation.Arguments)))];
        case IrHostOp.DigestFinish:
          return [new GoExprStmt(Call(new GoSelector(this.Expression(operation.Arguments[0]), "Reset")))];
        default:
          return this.FileOperation(operation) is { } call ? [new GoExprStmt(call)] : null;
      }
    }

    /// <summary>The write of a text to a standard stream: its UTF-8, or a byte per character where the module asks for it (#3977).</summary>
    private GoExpr Write(GoExpr stream, GoExpr text) => this._streams == IrTextEncoding.Latin1
      ? this.CallHelper(GoHelpers.HostWriteBytes, IrType.Void, stream, text)
      : Call(new GoSelector(stream, "WriteString"), text);

    private GoExpr Converted(string type, IrExpr value) => this.Converted(Name(type), value);

    /// <summary>A number as an argument of a type of Go's own; a literal takes the type itself.</summary>
    private GoExpr Converted(GoExpr type, IrExpr value) {
      var written = this.Expression(value);
      return IsUntyped(written) ? written : Call(type, written);
    }

    /// <summary>A host operation that is a value: a string that may be <c>null</c>, a variable of the environment, as the pointer it is.</summary>
    private GoExpr Host(IrHost operation) {
      GoExpr[] Written() => this.Operands(operation.Arguments);
      GoExpr Helped(string helper) => this.CallHelper(helper, operation.Type, Written());
      GoExpr Instant() => Call(Member("time", "Unix"), new GoInt(0), Written()[0]);
      switch (operation.Op) {
        case IrHostOp.Arguments:
          return Helped(GoHelpers.HostArguments);
        case IrHostOp.Environment when this.MayBeNull(operation.Arguments[0]):
          this.Helper(GoHelpers.HostEnvironment);
          return this.CallHelper(GoHelpers.HostEnvironmentOf, operation.Type, this.Expression(this.Nullable(operation.Arguments[0])));
        case IrHostOp.Environment:
          return Helped(GoHelpers.HostEnvironment);
        case IrHostOp.Platform:
          return Helped(GoHelpers.HostPlatform);
        case IrHostOp.Program:
          return Helped(GoHelpers.HostProgram);
        case IrHostOp.Random when this.Has(GoCapabilities.RandomV2):
          return Call(Member("rand", "Float64"));
        case IrHostOp.Random:
          return Helped(GoHelpers.HostRandom);
        case IrHostOp.SecureRandomBytes:
          return Helped(GoHelpers.HostSecureBytes);
        case IrHostOp.WallClock:
          return Call(new GoSelector(Call(Member("time", "Now")), "UnixNano"));
        case IrHostOp.MonotonicClock:
          return this.Conversion(IrType.I64, Call(Member("time", "Since"), Name(this._start ??= this.TakeHelper("plyStart"))));
        case IrHostOp.LocalOffset:
          return Helped(GoHelpers.HostOffset);
        case IrHostOp.LocalAbbreviation:
          return Helped(GoHelpers.HostAbbreviation);
        case IrHostOp.LocalIsDst:
          return Call(new GoSelector(Instant(), "IsDST"));
        case IrHostOp.DigestNew:
          return Call(NewDigest(((IrStrConst)operation.Arguments[0]).Value));
        case IrHostOp.DigestFinish:
          return Helped(GoHelpers.HostDigestFinish);
        default:
          return this.FileOperation(operation)!;
      }
    }

    /// <summary>The packages a module with digests (#4865) imports: their names are taken in such a module alone.</summary>
    private static readonly string[] _packagesOfDigests = ["hash", "crypto/md5", "crypto/sha1", "crypto/sha256", "crypto/sha512"];

    /// <summary>Whether the module hashes, or has a place for a digest.</summary>
    private bool _hasDigests;

    /// <summary>Whether a function of the module hashes or has a digest in its signature or a variable, or a class of it a field of one.</summary>
    private static bool HasDigests(IrModule module)
      => IrHostDigests.Of(module).Count > 0
        || module.Functions.Any(function => function.Parameters.Concat(function.Locals).Any(local => local.Type == IrHostDigests.DigestType))
        || module.Types.OfType<IrClassType>().Any(type => type.Fields.Any(field => field.Type == IrHostDigests.DigestType));

    /// <summary>The function of Go's library that makes a digest of an algorithm of <see cref="IrHostDigests.Algorithms"/>.</summary>
    private static GoSelector NewDigest(string algorithm) => algorithm switch {
      "MD5" => Member("md5", "New"),
      "SHA-1" => Member("sha1", "New"),
      "SHA-256" => Member("sha256", "New"),
      "SHA-384" => Member("sha512", "New384"),
      _ => Member("sha512", "New")
    };

    /// <summary>The variable <see cref="_start"/>, where the package reads the monotonic clock.</summary>
    private IEnumerable<GoDecl> StartDeclaration()
      => this._start is { } name ? [new GoVarDecl(new GoValueSpec([name], null, [Call(Member("time", "Now"))]))] : [];

  }

}
