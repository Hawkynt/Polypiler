using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>Scripting.FileSystemObject</c> (#1852): the classes of the frontend's own that a script creating
/// one carries (<see cref="FileSystem"/>, <see cref="TextStream"/>), whose file system
/// <c>CreateObject("Scripting.FileSystemObject")</c> makes. A text stream has a field of the IR's open
/// text file besides those its source declares. The members reach the host's files through the
/// built-ins <c>PlyIrFile…</c>, which only a procedure of these classes names: <c>PlyIrFileKind</c>
/// (0 for a path that names nothing, 1 for a file, 2 for a folder), <c>PlyIrFileReadLine</c> and
/// <c>PlyIrFileRead</c> as values, <c>PlyIrFileOpen</c> with the mode of <see cref="IrHostMode"/> as a
/// literal, <c>PlyIrFileWrite</c>, <c>PlyIrFileClose</c> and <c>PlyIrFileRemove</c> as statements. The
/// folder, the file and their collections (#1942) add <c>PlyIrFileList</c>, the names in a folder as an
/// array, and <c>PlyIrFileSize</c>, a <c>Double</c>, as values, <c>PlyIrFileMakeDir</c> and
/// <c>PlyIrFileRemoveDir</c> as statements. A
/// file is opened as Latin-1 whose lines end at <c>\n</c>, as cscript reads an ANSI file. The members
/// cscript has and the classes have not, and a Unicode file, are refused by name.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The name of the class of the file system a script creates, which the frontend added to the module; <see langword="null"/> where it creates none.</summary>
  public string? FileSystem { get; init; }

  /// <summary>The name of the class of the text stream of the file system, added with it.</summary>
  public string? TextStream { get; init; }

  /// <summary>The classes of the file system and of its text stream, once the classes are named.</summary>
  private ClassInfo? _fileSystem;

  private ClassInfo? _textStream;

  /// <summary>
  /// The names of the classes of a folder, a file, and the collections of folders and of files (#1942),
  /// added with the file system; <see langword="null"/> where the script creates none.
  /// </summary>
  public IReadOnlyList<string>? FileObjects { get; init; }

  /// <summary>The classes of a folder, a file and their collections, once the classes are named.</summary>
  private ClassInfo? _folder, _fileObject, _folders, _files;

  /// <summary>The open file of a text stream.</summary>
  private IrField? _file;

  /// <summary>The members of cscript's file system and text stream that the classes do not take: each is refused by name.</summary>
  /// <remarks>
  /// A folder's and a file's <c>Path</c> and <c>ParentFolder</c> are absolute paths the IR's host does not
  /// give; their dates, attributes, short names and drive, and the copy, move and stream of them, the
  /// classes do not have.
  /// </remarks>
  private static readonly HashSet<string> _notTaken = new([
    "CopyFile", "CopyFolder", "DriveExists", "Drives", "GetAbsolutePathName",
    "GetDrive", "GetDriveName", "GetFileVersion", "GetSpecialFolder", "GetStandardStream",
    "GetTempName", "MoveFile", "MoveFolder",
    "Path", "ParentFolder", "DateCreated", "DateLastAccessed", "DateLastModified", "Attributes", "ShortName", "ShortPath",
    "Drive", "IsRootFolder", "OpenAsTextStream", "Copy", "Move"
  ], StringComparer.OrdinalIgnoreCase);

  /// <summary>Whether the procedure being lowered is a member of a class of the file system, which alone names the built-ins of the host's files.</summary>
  private bool InFileSystem => this._class is { } owner && (ReferenceEquals(owner, this._fileSystem) || ReferenceEquals(owner, this._textStream) || this.IsFileObject(owner) || ReferenceEquals(owner, this._adoStream));

  /// <summary>Whether a class is that of a folder, a file or a collection of them (#1942).</summary>
  private bool IsFileObject(ClassInfo info)
    => ReferenceEquals(info, this._folder) || ReferenceEquals(info, this._fileObject) || ReferenceEquals(info, this._folders) || ReferenceEquals(info, this._files);

  /// <summary>The classes of a folder, a file and their collections, by the names the frontend gave them.</summary>
  private void NameFileObjects() {
    if (this.FileObjects is not [var folder, var file, var folders, var files])
      return;
    this._folder = this._classes[folder];
    this._fileObject = this._classes[file];
    this._folders = this._classes[folders];
    this._files = this._classes[files];
  }

  /// <summary>The name <c>TypeName</c> gives an object of a folder, a file or a collection of them; <see langword="null"/> for any other class.</summary>
  private string? FileObjectTypeName(ClassInfo info)
    => ReferenceEquals(info, this._folder) ? "Folder"
      : ReferenceEquals(info, this._fileObject) ? "File"
      : ReferenceEquals(info, this._folders) ? "Folders"
      : ReferenceEquals(info, this._files) ? "Files"
      : null;

  /// <summary>The field of the open file, added to those of the text stream's class.</summary>
  private void FileFields(ClassInfo info, List<IrField> fields) {
    if (!ReferenceEquals(info, this._textStream))
      return;
    this._file = new IrField("plyFile", IrHostFiles.TextFileType, false) { Visibility = IrVisibility.Private };
    fields.Add(this._file);
  }

  /// <summary>
  /// The arguments of a member of the file system with those it leaves out given cscript's defaults:
  /// <c>OpenTextFile</c> reads, creates nothing and takes ANSI, <c>CreateTextFile</c> overwrites in ANSI,
  /// <c>DeleteFile</c> spares a read-only file and <c>WriteLine</c> writes an empty line; the ArrayList's
  /// <c>IndexOf</c> is given <c>Empty</c> for its start, on which it raises 5 (#1890);
  /// <c>DeleteFolder</c> and the <c>Delete</c> of a folder or a file spare what is read-only (#1942).
  /// </summary>
  private IReadOnlyList<VbaValue> WithOptional(ClassInfo info, string name, IReadOnlyList<VbaValue> arguments) {
    if (!ReferenceEquals(info, this._fileSystem) && !ReferenceEquals(info, this._textStream) && !ReferenceEquals(info, this._arrayList) && !this.IsFileObject(info) && !ReferenceEquals(info, this._adoStream))
      return arguments;
    VbaValue Number(int value) => new(new IrConst(IrType.I16, value), VbaType.Integer);
    var empty = new VbaValue(new IrVariantOf(IrVariantTag.Empty, null), VbaType.Variant) { Tags = VbaTags.Empty };
    VbaValue Truth(bool value) => new(new IrConst(IrType.Bool, value ? 1 : 0), VbaType.Boolean);
    (int Required, VbaValue[] Optional) member = name.ToLowerInvariant() switch {
      "opentextfile" => (1, [Number(1), Truth(false), Number(0)]),
      "createtextfile" => (1, [Truth(true), Truth(false)]),
      "deletefile" or "deletefolder" => (1, [Truth(false)]),
      "delete" => (0, [Truth(false)]),
      "writeline" => (0, [new(new IrStrConst(""), VbaType.String)]),
      // The ArrayList's IndexOf without its start (#1890), which raises 5 as in Microsoft's cscript.
      "indexof" when ReferenceEquals(info, this._arrayList) => (1, [empty]),
      // The stream's (#1924): ReadText reads the rest, WriteText writes no line separator, SaveToFile creates a file that does not exist.
      "readtext" when ReferenceEquals(info, this._adoStream) => (0, [Number(-1)]),
      "writetext" when ReferenceEquals(info, this._adoStream) => (1, [Number(0)]),
      "savetofile" when ReferenceEquals(info, this._adoStream) => (1, [Number(1)]),
      _ => (0, [])
    };
    if (arguments.Count < member.Required || arguments.Count >= member.Required + member.Optional.Length)
      return arguments;
    return [.. arguments, .. member.Optional[(arguments.Count - member.Required)..]];
  }

  /// <summary>The open file of the text stream a member runs on.</summary>
  private IrExpr File => new IrFieldLoad(new IrLocalRef(this._me!), this._file!);

  /// <summary>A built-in of the host's files that gives a value.</summary>
  private VbaValue FileValue(string key, IReadOnlyList<VbaExpr> arguments, int line) {
    switch (key) {
      case "plyirfilekind":
        var path = this.Temporary(IrType.String, this.Coerce(this.Expression(arguments[0]), VbaType.String, line));
        return new(new IrLocalRef(this.Kind(path)), VbaType.Long);
      case "plyirfilereadline":
        return new(IrHost.Of(IrHostOp.ReadLine, this.File), VbaType.String);
      case "plyirfilelist":
        return this.Names(this.Coerce(this.Expression(arguments[0]), VbaType.String, line));
      case "plyirfilesize":
        return new(IrHost.Of(IrHostOp.Size, this.Coerce(this.Expression(arguments[0]), VbaType.String, line)), VbaType.Double);
      case "plyirfileload":
        return this.LoadedFile(arguments, line);
      default:
        return new(IrHost.Of(IrHostOp.Read, this.File), VbaType.String);
    }
  }

  /// <summary>The names of the entries of a folder as a new array of Variants from 0 (#1942).</summary>
  private VbaValue Names(IrExpr path) {
    var names = this.Temporary(IrType.List(IrType.String), IrHost.Of(IrHostOp.List, path));
    var items = this.Temporary(_sequence.Ir, NewArray(_sequence, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(names)])));
    var index = this.Temporary(IrType.I32, I32(0));
    var name = new IrLocal($"ply{++this._temporaries}", IrType.String);
    this._declared.Add(name);
    this._pending.Add(new IrForEachCollection(new IrLocalRef(names), EnumerationMode.Checked, name, null, new IrBlock([
      new IrStore(new IrLocalRef(items), new IrLocalRef(index), new IrVariantOf(IrVariantTag.String, new IrLocalRef(name))),
      new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), I32(1)))
    ])));
    return new(new IrLocalRef(items), _sequence);
  }

  /// <summary>
  /// What a path names: 0 nothing, 1 a file, 2 a folder. The host tells only whether it exists; a folder
  /// is what cannot be opened to read because it is one, as every host the IR runs on reports.
  /// </summary>
  private IrLocal Kind(IrLocal path) {
    var kind = this.Temporary(IrType.I32, I32(0));
    var opened = new IrLocal($"ply{++this._temporaries}", IrHostFiles.TextFileType);
    var failed = new IrLocal($"ply{++this._temporaries}", IrType.Object(IrExceptionClass.IoError));
    this._declared.Add(opened);
    this._declared.Add(failed);
    var folder = new IrBinary(IrBinaryOp.Equal, new IrFieldLoad(new IrLocalRef(failed), IrExceptionClass.Kind), I32((int)IrIoErrorKind.IsADirectory));
    this._pending.Add(new IrIf(IrHost.Of(IrHostOp.Exists, new IrLocalRef(path)), new IrBlock([
      new IrAssign(kind, I32(1)),
      new IrTry(new IrBlock([
        new IrDeclare(opened, IrHost.Open(new IrLocalRef(path), IrFileOpen.Text(IrHostMode.Read, IrTextEncoding.Latin1, IrNewline.Lf))),
        new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(opened)))
      ]), [new IrCatch(IrExceptionClass.IoError, failed, null, new IrBlock([new IrIf(folder, new IrBlock([new IrAssign(kind, I32(2))]), null)]))], null)
    ]), null));
    return kind;
  }

  /// <summary>A built-in of the host's files called as a statement.</summary>
  private List<IrStmt> FileStatement(string name, VbaCallStatement call) {
    IrExpr Text(int index) => this.Coerce(this.Expression(call.Arguments[index]), VbaType.String, call.Line);
    switch (name.ToLowerInvariant()) {
      case "plyirfileopen":
        var mode = (IrHostMode)((VbaInteger)call.Arguments[1]).Value;
        var opened = IrHost.Open(Text(0), IrFileOpen.Text(mode, IrTextEncoding.Latin1, IrNewline.Lf));
        return [new IrFieldStore(new IrLocalRef(this._me!), this._file!, opened)];
      case "plyirfilewrite":
        return [new IrExprStmt(IrHost.Of(IrHostOp.WriteFile, this.File, Text(0)))];
      case "plyirfileclose":
        return [new IrExprStmt(IrHost.Of(IrHostOp.Close, this.File))];
      case "plyirfilemakedir":
        return [new IrExprStmt(IrHost.Of(IrHostOp.MakeDirectory, Text(0)))];
      case "plyirfileremovedir":
        return [new IrExprStmt(IrHost.Of(IrHostOp.RemoveDirectory, Text(0)))];
      case "plyirfilesave":
        return this.SavedFile(call);
      default:
        return [new IrExprStmt(IrHost.Of(IrHostOp.Remove, Text(0)))];
    }
  }

  /// <summary>
  /// Refuses by name, in a script that creates a file system, what its classes do not take: a member
  /// of cscript's file system or text stream they lack, where no class of the script has a member of
  /// that name, and a format of <c>OpenTextFile</c> or <c>CreateTextFile</c> but ANSI.
  /// </summary>
  private void RefuseFileSystem(VbaModule parsed) {
    if (this._fileSystem is null)
      return;
    var script = parsed.Declarations.Where(declaration => declaration is not VbaClassDeclaration type
      || !ReferenceEquals(this._classes[type.Name], this._fileSystem) && !ReferenceEquals(this._classes[type.Name], this._textStream)).ToList();
    var own = new HashSet<string>(script.OfType<VbaClassDeclaration>().SelectMany(type => type.Members.Select(member => member.Name)
      .Concat(type.Fields.SelectMany(field => field.Variables).Select(variable => variable.Name))), StringComparer.OrdinalIgnoreCase);
    try {
      foreach (var node in Nodes(script))
        this.RefuseFileSystem(node, own);
    } catch (VbaRefusal refusal) {
      this.Report(refusal);
    }
  }

  private void RefuseFileSystem(VbaNode node, HashSet<string> own) {
    switch (node) {
      case VbaMember { Name: var member } when _notTaken.Contains(member) && !own.Contains(member):
        throw this.Unsupported(node.Line, $"the member '{member}' of a FileSystemObject or a TextStream");
      case VbaCall { Target: VbaMember target, Arguments: var arguments }:
        this.RefuseFormat(target.Name, arguments, own, node.Line);
        break;
      case VbaCallStatement { Target: VbaMember target, Arguments: var arguments }:
        this.RefuseFormat(target.Name, arguments, own, node.Line);
        break;
    }
  }

  /// <summary>The format of <c>OpenTextFile</c>, its fourth argument, or <c>CreateTextFile</c>, its third: ANSI as a literal alone.</summary>
  private void RefuseFormat(string member, IReadOnlyList<VbaExpr> arguments, HashSet<string> own, int line) {
    if (own.Contains(member))
      return;
    var at = member.Equals("OpenTextFile", StringComparison.OrdinalIgnoreCase) ? 3 : member.Equals("CreateTextFile", StringComparison.OrdinalIgnoreCase) ? 2 : -1;
    if (at < 0 || arguments.Count <= at)
      return;
    var format = arguments[at];
    if (format is VbaInteger { Value: 0 } or VbaBoolean { Value: false })
      return;
    var unicode = format is VbaUnary { Operator: "-", Operand: VbaInteger { Value: 1 } } or VbaBoolean { Value: true }
      || format is VbaName { Name: var truth } && truth.Equals("vbTrue", StringComparison.OrdinalIgnoreCase);
    var useDefault = format is VbaUnary { Operator: "-", Operand: VbaInteger { Value: 2 } }
      || format is VbaName { Name: var given } && given.Equals("vbUseDefault", StringComparison.OrdinalIgnoreCase);
    throw this.Unsupported(line, unicode ? $"{member} of a Unicode file"
      : useDefault ? $"{member} with TristateUseDefault"
      : $"{member} of a format that is no literal of ANSI");
  }

  /// <summary>Every node of a part of the module's syntax.</summary>
  private static IEnumerable<VbaNode> Nodes(object? node) {
    if (node is null or string)
      yield break;
    if (node is System.Collections.IEnumerable items) {
      foreach (var item in items)
        foreach (var inner in Nodes(item))
          yield return inner;
      yield break;
    }

    if (node.GetType().Namespace != typeof(VbaNode).Namespace)
      yield break;
    if (node is VbaNode syntax)
      yield return syntax;
    foreach (var property in node.GetType().GetProperties())
      if (property.GetIndexParameters().Length == 0)
        foreach (var inner in Nodes(property.GetValue(node)))
          yield return inner;
  }

}
