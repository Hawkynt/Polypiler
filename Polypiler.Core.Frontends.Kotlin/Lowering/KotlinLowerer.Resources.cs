using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// A class's resources (#4285): <c>C::class.java.getResourceAsStream(p)</c> and <c>javaClass.getResourceAsStream(p)</c>
/// as <c>Class.getResourceAsStream</c> finds them, with the program's directory as the root of the classpath. A name
/// with a leading <c>/</c> is absolute from the root, any other in the directory of the class's package; the resource
/// is an input stream of the file there, a missing one null. Each call notes what must ship beside the program.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The package each class and object of the files is declared in, by its name; null for none.</summary>
  private readonly Dictionary<string, string?> _packages = new(StringComparer.Ordinal);

  /// <summary>The notes of the resources already reported, once each.</summary>
  private readonly HashSet<string> _shipped = new(StringComparer.Ordinal);

  /// <summary>
  /// The class whose resources <c>receiver.getResourceAsStream</c> reads: <c>C::class.java</c>, or <c>javaClass</c>
  /// and <c>this.javaClass</c> in a class; <see langword="null"/> for any other receiver.
  /// </summary>
  private Container? ResourceOwner(KExpression receiver) {
    switch (receiver) {
      case KMember { Name: "java", Receiver: KReference { Name: "class", Receiver: { } named } }:
        return this.NamedContainer(named);
      case KName { Name: "javaClass" } when this.Scope.Find("javaClass") is null:
      case KMember { Name: "javaClass", Receiver: KName { Name: "this" }, Safe: false }:
        if (ReferenceEquals(this._container, this._file))
          return null;

        // The runtime class's package: one of a subclass declared elsewhere would be another.
        return this._container.IsOpen
          ? throw Refuse(KotlinFrontend.Type, receiver, $"javaClass of the open class '{this._container.SimpleName}' is outside the imported subset: a subclass in another package reads its own package's resources; name the class, {this._container.SimpleName}::class.java")
          : this._container;
      default:
        return null;
    }
  }

  /// <summary>The directory of the package of a class, <c>com/x/y</c>, empty for the default package.</summary>
  private string PackageDirectory(Container container) {
    var top = container;
    while (top.Outer is { } outer && !ReferenceEquals(outer, this._file))
      top = outer;

    return (this._packages.GetValueOrDefault(top.Name) ?? "").Replace('.', '/');
  }

  /// <summary><c>getResourceAsStream(name)</c> of a class: the input stream of the file, or null.</summary>
  private IrExpr ClassResource(Container owner, KExpression resource, KCall call) {
    var directory = this.PackageDirectory(owner);
    this.NoteShipped(resource, directory, call);
    var name = this.TextArgument(resource, "getResourceAsStream");
    var type = IrType.Optional(this.InputStreamType(call));
    var helper = this.Helper($"class resource {directory}", type, [new IrLocal("name", IrType.String)], parameters => {
      var given = Local(parameters[0]);
      var (program, cut, path) = (new IrLocal("program", IrType.String), new IrLocal("cut", IrType.I32), new IrLocal("path", IrType.String));
      IrExpr LastOf(string separator) => new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [Local(program), new IrStrConst(separator)]);
      // Class.resolveName: a leading slash is taken off, any other name is put in the package's directory.
      IrExpr relative = directory.Length == 0 ? given : Concat(new IrStrConst(directory + "/"), given);
      IrExpr resolved = new IrConditional(Starts(given, "/"), new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [given, Integer(1)]), relative);
      return [
        new IrDeclare(program, IrHost.Of(IrHostOp.Program)),
        new IrDeclare(cut, LastOf("/")),
        new IrIf(new IrBinary(IrBinaryOp.Greater, LastOf("\\"), Local(cut)), new IrBlock([new IrAssign(cut, LastOf("\\"))]), null),
        new IrDeclare(path, Concat(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(program), Integer(0), new IrBinary(IrBinaryOp.Add, Local(cut), Integer(1))]), resolved)),
        new IrIf(new IrBinary(IrBinaryOp.LogicalOr, Not(IrHost.Of(IrHostOp.Exists, Local(path))), IrHost.Of(IrHostOp.IsDirectory, Local(path))),
          new IrBlock([new IrReturn(new IrNone(type))]), null),
        new IrReturn(new IrSome(this.OpenedStream(true, Local(path), call)))
      ];
    });
    return new IrCall(helper, type, [name]);
  }

  /// <summary>
  /// The note of what a call reads from the program's directory: the resource a constant names, the directory a
  /// template's constant start names, or the package's directory for a relative name.
  /// </summary>
  private void NoteShipped(KExpression resource, string directory, KCall call) {
    string Resolved(string name) => name.StartsWith('/') ? name[1..] : directory.Length == 0 ? name : directory + "/" + name;
    var note = resource switch {
      KString { Value: var name } => $"the resource '{Resolved(name)}' is read from the program's directory: ship it beside the program",
      KTemplate { Parts: [KString { Value: var start }, ..] } when Resolved(start).Contains('/') =>
        $"the resources under '{Resolved(start)[..(Resolved(start).LastIndexOf('/') + 1)]}' are read from the program's directory: ship them beside the program",
      _ => $"resources are read from the program's directory, relative names under '{directory}/': ship them beside the program"
    };
    if (this._shipped.Add(note))
      this.Report(KotlinFrontend.ShippedResource, call.At, note);
  }
}
