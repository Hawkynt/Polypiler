using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.io.File</c> and its <c>kotlin.io</c> extensions (#2720), as the JDK has them on a Unix file
/// system: a class <c>File</c> of the module that holds the path, normalised as <c>UnixFileSystem</c>
/// normalises it - repeated <c>/</c> collapsed, a trailing one dropped - and functions of the module for
/// the members, over the host operations of the IR (ADR 0010). A member that the JDK answers with
/// <c>false</c>, <c>0</c> or <c>null</c> where the file system fails catches the IR's <c>IoError</c>; a
/// read or a write of a file raises it, as a <c>FileNotFoundException</c> or an <c>IOException</c>.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.io.File

  /// <summary>The class of the files, made at the first use.</summary>
  private Container? _javaFile;

  /// <summary>Whether a type is the class of the files.</summary>
  private bool IsJavaFile(IrType type) => this._javaFile is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a simple name stands for the class of <c>java.io</c> of that name: imported by its name or with <c>java.io.*</c>.</summary>
  private bool ImportsJavaIo(string name) => this._imports.Any(import => import == "java.io." + name || import == "java.io.*");

  /// <summary>The type of a name of a class of <c>java.io</c> the subset has, or <see langword="null"/>.</summary>
  private IrType? JavaIoTypeNamed(KTypeRef type) => type.Arguments.Count > 0 ? null : type.Name switch {
    "java.io.File" => this.JavaFileType(type),
    "File" when this.ImportsJavaIo("File") => this.JavaFileType(type),
    _ => this.JavaStreamTypeNamed(type)
  };

  /// <summary>The class of the files: the normalised path.</summary>
  private Container JavaFileClass(KNode at) => this._javaFile ??= this.LibraryClass("File", [("path", TypeRef("String"), IrType.String)], at);

  private IrType JavaFileType(KNode at) => IrType.Object(this.JavaFileClass(at).Type!);

  /// <summary>The path of a file.</summary>
  private IrExpr PathOf(IrExpr file) => new IrFieldLoad(file, this._javaFile!.Fields[0]);

  /// <summary>A file of a path that is normalised already.</summary>
  private IrExpr NewJavaFile(IrExpr path, KNode at) {
    var type = this.JavaFileClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [path]);
  }

  /// <summary>Whether a call of <c>File(…)</c> stands for the constructor of <c>java.io.File</c>: imported, and no class of the files of the name.</summary>
  private bool IsJavaFileConstructor(string name) => name == "File" && this.ImportsJavaIo("File") && this.TypeNamed(name) is null;

  /// <summary>
  /// <c>File(path)</c>, <c>File(parent, child)</c> of a <c>String?</c> or a <c>File?</c> parent: the path
  /// normalised; a parent of <c>null</c> is none, and an empty one is <c>/</c>, as <c>UnixFileSystem</c>
  /// resolves against its default parent.
  /// </summary>
  private IrExpr NewJavaFile(KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Count is not (1 or 2) || arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"File of {arguments.Count} arguments is outside the imported subset: it takes a path, or a parent and a child");

    if (arguments.Count == 1) {
      var path = this.Value(this.Expression(arguments[0], IrType.String));
      if (!path.Type.IsString)
        throw Refuse(KotlinFrontend.Function, arguments[0], $"File of a {Spelled(path.Type)}, which is no String, is outside the imported subset");

      return this.NewJavaFile(new IrCall(this.FileNormalized(), IrType.String, [path]), call);
    }

    var parent = arguments[0] is KNull ? new IrNone(IrType.Optional(IrType.String)) : this.ParentPath(this.Expression(arguments[0], null), arguments[0]);
    var child = this.Coerce(this.Expression(arguments[1], IrType.String), IrType.String, arguments[1]);
    return this.NewJavaFile(new IrCall(this.FileChild(), IrType.String, [parent, child]), call);
  }

  /// <summary>The parent of <c>File(parent, child)</c> as an optional path: a <c>String</c>, a <c>File</c>, or a nullable one of either.</summary>
  private IrExpr ParentPath(IrExpr parent, KNode at) {
    var optional = IrType.Optional(IrType.String);
    var type = parent.Type.IsOptional ? parent.Type.Underlying! : parent.Type;
    if (!type.IsString && !this.IsJavaFile(type))
      throw Refuse(KotlinFrontend.Function, at, $"the parent of File, a {Spelled(parent.Type)}, is outside the imported subset: it is a String or a File");

    if (!parent.Type.IsOptional)
      return new IrSome(type.IsString ? parent : this.PathOf(parent));

    if (type.IsString)
      return parent;

    var held = this.Once(parent, "parent");
    return new IrConditional(new IrIsNone(held), new IrNone(optional), new IrSome(this.PathOf(new IrUnwrap(held) { IsTested = true })));
  }

  /// <summary><c>::File</c>: the lambda that makes a file of its one <c>String</c>, or <see langword="null"/> for any other reference.</summary>
  private (KLambda Lambda, IrFunctionType Type)? JavaFileReference(KReference reference) {
    if (reference.Receiver is not null || !this.IsJavaFileConstructor(reference.Name) || this.Scope.FindFunction(reference.Name) is not null || this._functions.ContainsKey(reference.Name))
      return null;

    var at = reference.At;
    var parameter = new KParameter("path", new KTypeRef("String", [], false) { At = at }, null) { At = at };
    var body = new KCall(new KName("File") { At = at }, [new KName("path") { At = at }], null) { At = at };
    return (new KLambda([parameter], [new KExpressionStatement(body) { At = at }]) { At = at }, new IrFunctionType([IrType.String], this.JavaFileType(reference)));
  }

  /// <summary>
  /// <c>f.name</c> and the other properties of a file, or <see langword="null"/> for a name it has none
  /// of: <c>path</c>, <c>name</c>, <c>parent</c>, <c>parentFile</c>, <c>isAbsolute</c>, <c>absolutePath</c>,
  /// <c>absoluteFile</c>, <c>isDirectory</c>, <c>isFile</c>, <c>isHidden</c>, and <c>kotlin.io</c>'s
  /// <c>extension</c> and <c>nameWithoutExtension</c>.
  /// </summary>
  private IrExpr? JavaFileProperty(IrExpr receiver, KMember member) {
    var file = this.Once(receiver, "file");
    IrExpr Path() => this.PathOf(file);
    IrExpr Name() => new IrCall(this.FileName(), IrType.String, [Path()]);
    switch (member.Name) {
      case "path":
        return Path();
      case "name":
        return Name();
      case "parent":
        return new IrCall(this.FileParent(), IrType.Optional(IrType.String), [Path()]);
      case "parentFile": {
        var parent = this.Once(new IrCall(this.FileParent(), IrType.Optional(IrType.String), [Path()]), "parent");
        var type = this.JavaFileType(member);
        return new IrConditional(new IrIsNone(parent), new IrNone(IrType.Optional(type)), new IrSome(this.NewJavaFile(new IrUnwrap(parent) { IsTested = true }, member)));
      }
      case "isAbsolute":
        return Starts(Path(), "/");
      case "absolutePath":
        return new IrCall(this.FileAbsolute(), IrType.String, [Path()]);
      case "absoluteFile":
        return this.NewJavaFile(new IrCall(this.FileAbsolute(), IrType.String, [Path()]), member);
      case "isDirectory":
        return IrHost.Of(IrHostOp.IsDirectory, Path());
      case "isFile": {
        var path = this.Once(Path(), "path");
        return Binary(IrBinaryOp.LogicalAnd, IrHost.Of(IrHostOp.Exists, path), Not(IrHost.Of(IrHostOp.IsDirectory, path)));
      }
      case "isHidden":
        return Starts(Name(), ".");
      case "extension":
        return new IrCall(this.FileExtension(), IrType.String, [Name()]);
      case "nameWithoutExtension":
        return new IrCall(this.FileBaseName(), IrType.String, [Name()]);
      default:
        return null;
    }
  }

  /// <summary>
  /// <c>f.exists()</c> and the other functions of a file, or <see langword="null"/> for a name it has none
  /// of. Those of the files read, write and rename on the host; the text of a file is UTF-8, without a
  /// <c>Charset</c> or with <c>Charsets.UTF_8</c>.
  /// </summary>
  private IrExpr? JavaFileCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (member.Name == "copyTo" && call.Trailing is null)
      return this.FileCopy(receiver, call);

    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var count = arguments.Count;
    var charset = member.Name is "readText" or "writeText" && count == (member.Name == "readText" ? 1 : 2) && this.IsUtf8(arguments[^1]);
    if (charset)
      count--;

    var file = this.Once(receiver, "file");
    IrExpr Path() => this.PathOf(file);
    IrType Optional(IrType type) => IrType.Optional(type);
    switch (member.Name, count) {
      case ("exists", 0):
        return IrHost.Of(IrHostOp.Exists, Path());
      case ("length", 0):
        return new IrCall(this.FileLength(), IrType.I64, [Path()]);
      case ("lastModified", 0):
        return new IrCall(this.FileModified(), IrType.I64, [Path()]);
      case ("listFiles", 0): {
        var type = this.JavaFileType(member);
        return new IrCall(this.FileListing(member), Optional(IrType.Array(type)), [file]);
      }
      case ("list", 0):
        return new IrCall(this.FileNames(), Optional(IrType.Array(IrType.String)), [Path()]);
      case ("mkdir", 0):
        return new IrCall(this.FileMakeDirectory(), IrType.Bool, [Path()]);
      case ("mkdirs", 0):
        return new IrCall(this.FileMakeDirectories(), IrType.Bool, [Path()]);
      case ("delete", 0):
        return new IrCall(this.FileDelete(), IrType.Bool, [Path()]);
      case ("renameTo", 1): {
        var target = this.Value(this.Expression(arguments[0], receiver.Type));
        if (!this.IsJavaFile(target.Type))
          throw Refuse(KotlinFrontend.Function, arguments[0], $"renameTo of a {Spelled(target.Type)}, which is no File, is outside the imported subset");

        return new IrCall(this.FileRename(), IrType.Bool, [Path(), this.PathOf(target)]);
      }
      case ("readText", 0):
        return new IrCall(this.FileReadText(), IrType.String, [Path()]);
      case ("writeText", 1):
        return new IrCall(this.FileWriteText(), IrType.Void, [Path(), this.Coerce(this.Expression(arguments[0], IrType.String), IrType.String, arguments[0])]);
      case ("readBytes", 0):
        return new IrCall(this.FileReadBytes(), IrType.Array(IrType.I8), [Path()]);
      case ("writeBytes", 1): {
        var bytes = this.Value(this.Expression(arguments[0], IrType.Array(IrType.I8)));
        if (bytes.Type != IrType.Array(IrType.I8))
          throw Refuse(KotlinFrontend.Function, arguments[0], $"writeBytes of a {Spelled(bytes.Type)}, which is no ByteArray, is outside the imported subset");

        return new IrCall(this.FileWriteBytes(), IrType.Void, [Path(), bytes]);
      }
      case ("inputStream" or "outputStream", 0):
        return this.FileStreamCall(Path(), member.Name, call);
      case ("toString", 0):
        return Path();
      case ("hashCode", 0):
        return new IrCall(this.FileHash(), IrType.I32, [Path()]);
      default:
        return null;
    }
  }

  /// <summary>Whether an argument names UTF-8: <c>Charsets.UTF_8</c>, <c>StandardCharsets.UTF_8</c>, qualified or not.</summary>
  private bool IsUtf8(KExpression argument)
    => argument is KMember { Name: "UTF_8", Receiver: KName { Name: "Charsets" or "StandardCharsets" } or KMember { Name: "Charsets" or "StandardCharsets" } } member
      && (member.Receiver is not KName { Name: var owner } || this.Scope.Find(owner) is null && this.TypeNamed(owner) is null);

  /// <summary>
  /// <c>FileNotFoundException(message)</c> and <c>EOFException(message)</c> of <c>java.io</c> (#2720): an
  /// <c>IoError</c>, of the kind <c>NotFound</c> for the first, so that a catch of it selects it; without a
  /// message the IR's. <see langword="null"/> for any other call.
  /// </summary>
  private IrExpr? JavaIoException(string name, KCall call) {
    if (name is not ("FileNotFoundException" or "EOFException") || this.TypeNamed(name) is not null || call.Trailing is not null || call.Arguments.Count > 1)
      return null;

    var message = call.Arguments is [var given] ? this.Text(this.Expression(given, IrType.String), given) : new IrStrConst("I/O error occurred.");
    var kind = name == "FileNotFoundException" ? IrIoErrorKind.NotFound : IrIoErrorKind.Other;
    return new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [message, new IrConst(IrType.I32, (int)kind)]);
  }

  /// <summary><c>java.io.File(…)</c> and the exceptions of <c>java.io</c> by their qualified names, imported or not; <see langword="null"/> for any other name.</summary>
  private IrExpr? QualifiedJavaIo(KMember member, KCall call) {
    if (this.Scope.Find("java") is not null)
      return null;

    return member.Name switch {
      "File" => this.NewJavaFile(call),
      "IOException" when call.Trailing is null && call.Arguments.Count <= 1 => call.Arguments is [var message]
        ? this.NewException(IrExceptionClass.IoError, this.Text(this.Expression(message, IrType.String), message))
        : new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.Constructor(IrExceptionClass.IoError, 0), []),
      _ => this.NewJavaStream(member.Name, call) ?? this.JavaIoException(member.Name, call)
    };
  }

  /// <summary>A refusal of a member of a file the subset does not have.</summary>
  private static KotlinRefusal JavaFileMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of java.io.File is outside the imported subset");

  private static IrExpr Starts(IrExpr text, string prefix) => new IrIntrinsic(IrIntrinsicOp.StrStartsWith, IrType.Bool, [text, new IrStrConst(prefix)]);

  private static IrExpr Concat(params IrExpr[] parts) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);

  private static IrExpr LastSlash(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [text, new IrStrConst("/")]);

  private static IrStmt Ignoring(IrHostOp op, params IrExpr[] arguments) => new IrExprStmt(IrHost.Of(op, arguments));

  /// <summary>A try whose every <c>IoError</c> returns a value instead.</summary>
  private static IrStmt OrOnFailure(IEnumerable<IrStmt> body, IrExpr fallback)
    => new IrTry(new IrBlock([.. body]), [new IrCatch(IrExceptionClass.IoError, null, null, Returning(fallback))], null);

  private static IrExpr False => new IrConst(IrType.Bool, 0);

  private static IrExpr True => new IrConst(IrType.Bool, 1);

  /// <summary>A path as <c>UnixFileSystem.normalize</c> makes it: every run of <c>/</c> one, and a trailing one dropped unless it is the whole path.</summary>
  private string FileNormalized() => this.Helper("java file normalize", IrType.String, [new IrLocal("path", IrType.String)], parameters => {
    var path = parameters[0];
    return [
      new IrWhile(new IrIntrinsic(IrIntrinsicOp.StrContains, IrType.Bool, [Local(path), new IrStrConst("//")]), new IrBlock([
        new IrAssign(path, new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [Local(path), new IrStrConst("//"), new IrStrConst("/")]))
      ])),
      new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Greater, TextLength(Local(path)), Integer(1)), new IrIntrinsic(IrIntrinsicOp.StrEndsWith, IrType.Bool, [Local(path), new IrStrConst("/")])),
        Returning(Substring(Local(path), Integer(0), Binary(IrBinaryOp.Subtract, TextLength(Local(path)), Integer(1)))), null),
      new IrReturn(Local(path))
    ];
  });

  /// <summary>A normalised child resolved against a normalised parent, as <c>UnixFileSystem.resolve</c> joins them.</summary>
  private string FileResolved() => this.Helper("java file resolve", IrType.String, [new IrLocal("parent", IrType.String), new IrLocal("child", IrType.String)], parameters => {
    var (parent, child) = (Local(parameters[0]), Local(parameters[1]));
    var root = new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [parent, new IrStrConst("/")]);
    return [
      new IrIf(Binary(IrBinaryOp.Equal, TextLength(child), Integer(0)), Returning(parent), null),
      new IrIf(Starts(child, "/"), Returning(new IrConditional(root, child, Concat(parent, child))), null),
      new IrReturn(new IrConditional(root, Concat(parent, child), Concat(parent, new IrStrConst("/"), child)))
    ];
  });

  /// <summary>The path of <c>File(parent, child)</c>: the child alone without a parent, against <c>/</c> for an empty one.</summary>
  private string FileChild() => this.Helper("java file child", IrType.String, [new IrLocal("parent", IrType.Optional(IrType.String)), new IrLocal("child", IrType.String)], parameters => {
    var (parent, child) = (parameters[0], parameters[1]);
    var normalized = new IrCall(this.FileNormalized(), IrType.String, [Local(child)]);
    var given = new IrUnwrap(Local(parent)) { IsTested = true };
    var resolved = new IrCall(this.FileResolved(), IrType.String, [
      new IrConditional(Binary(IrBinaryOp.Equal, TextLength(given), Integer(0)), new IrStrConst("/"), new IrCall(this.FileNormalized(), IrType.String, [given])),
      normalized
    ]);
    return [new IrReturn(new IrConditional(new IrIsNone(Local(parent)), normalized, resolved))];
  });

  /// <summary><c>getName</c>: the path after its last <c>/</c>.</summary>
  private string FileName() => this.Helper("java file name", IrType.String, [new IrLocal("path", IrType.String)], parameters
    => [new IrReturn(Substring(Local(parameters[0]), Binary(IrBinaryOp.Add, LastSlash(Local(parameters[0])), Integer(1))))]);

  /// <summary><c>getParent</c>: the path before its last <c>/</c>; <c>/</c> for a name under the root, <see langword="null"/> without a <c>/</c> or for the root.</summary>
  private string FileParent() => this.Helper("java file parent", IrType.Optional(IrType.String), [new IrLocal("path", IrType.String)], parameters => {
    var path = Local(parameters[0]);
    var index = new IrLocal("index", IrType.I32);
    var prefix = new IrLocal("prefix", IrType.I32);
    var none = new IrNone(IrType.Optional(IrType.String));
    return [
      new IrDeclare(index, LastSlash(path)),
      new IrDeclare(prefix, new IrConditional(Starts(path, "/"), Integer(1), Integer(0))),
      new IrIf(Binary(IrBinaryOp.Less, Local(index), Local(prefix)),
        Returning(new IrConditional(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Greater, Local(prefix), Integer(0)), Binary(IrBinaryOp.Greater, TextLength(path), Local(prefix))),
          new IrSome(Substring(path, Integer(0), Local(prefix))), none)), null),
      new IrReturn(new IrSome(Substring(path, Integer(0), Local(index))))
    ];
  });

  /// <summary><c>getAbsolutePath</c>: an absolute path itself, any other resolved against the working directory.</summary>
  private string FileAbsolute() => this.Helper("java file absolute", IrType.String, [new IrLocal("path", IrType.String)], parameters => {
    var path = Local(parameters[0]);
    return [new IrReturn(new IrConditional(Starts(path, "/"), path, new IrCall(this.FileResolved(), IrType.String, [IrHost.Of(IrHostOp.WorkingDirectory), path])))];
  });

  /// <summary><c>kotlin.io</c>'s <c>extension</c>: the name after its last <c>.</c>, empty without one.</summary>
  private string FileExtension() => this.Helper("java file extension", IrType.String, [new IrLocal("name", IrType.String)], parameters => {
    var name = Local(parameters[0]);
    var dot = new IrLocal("dot", IrType.I32);
    return [
      new IrDeclare(dot, new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [name, new IrStrConst(".")])),
      new IrReturn(new IrConditional(Binary(IrBinaryOp.Less, Local(dot), Integer(0)), new IrStrConst(""), Substring(name, Binary(IrBinaryOp.Add, Local(dot), Integer(1)))))
    ];
  });

  /// <summary><c>kotlin.io</c>'s <c>nameWithoutExtension</c>: the name before its last <c>.</c>, all of it without one.</summary>
  private string FileBaseName() => this.Helper("java file base name", IrType.String, [new IrLocal("name", IrType.String)], parameters => {
    var name = Local(parameters[0]);
    var dot = new IrLocal("dot", IrType.I32);
    return [
      new IrDeclare(dot, new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [name, new IrStrConst(".")])),
      new IrReturn(new IrConditional(Binary(IrBinaryOp.Less, Local(dot), Integer(0)), name, Substring(name, Integer(0), Local(dot))))
    ];
  });

  /// <summary><c>length()</c>: the bytes of a file; 0 for a directory, which the JDK leaves unspecified, and for nothing.</summary>
  private string FileLength() => this.Helper("java file length", IrType.I64, [new IrLocal("path", IrType.String)], parameters
    => [OrOnFailure([new IrReturn(new IrConvert(IrType.I64, IrHost.Of(IrHostOp.Size, Local(parameters[0])), IrConversion.Saturate))], new IrConst(IrType.I64, 0))]);

  /// <summary><c>lastModified()</c>: the milliseconds since 1970 of the last change; 0 for nothing.</summary>
  private string FileModified() => this.Helper("java file modified", IrType.I64, [new IrLocal("path", IrType.String)], parameters
    => [OrOnFailure([new IrReturn(Binary(IrBinaryOp.Divide, IrHost.Of(IrHostOp.Modified, Local(parameters[0])), new IrConst(IrType.I64, 1_000_000)))], new IrConst(IrType.I64, 0))]);

  /// <summary><c>list()</c>: the names in a directory, in ordinal order; <see langword="null"/> where it cannot be listed.</summary>
  private string FileNames() {
    var type = IrType.Array(IrType.String);
    return this.Helper("java file names", IrType.Optional(type), [new IrLocal("path", IrType.String)], parameters => {
      var names = new IrLocal("names", IrType.List(IrType.String));
      return [
        new IrDeclare(names, null),
        OrOnFailure([new IrAssign(names, IrHost.Of(IrHostOp.List, Local(parameters[0])))], new IrNone(IrType.Optional(type))),
        new IrReturn(new IrSome(new IrCollection(IrCollectionOp.ListCopyToArray, type, [Local(names)])))
      ];
    });
  }

  /// <summary><c>listFiles()</c>: a file per name in a directory, resolved against it; <see langword="null"/> where it cannot be listed.</summary>
  private string FileListing(KNode at) {
    var file = this.JavaFileType(at);
    var type = IrType.Array(file);
    return this.Helper("java file listing", IrType.Optional(type), [new IrLocal("directory", file)], parameters => {
      var names = new IrLocal("names", IrType.List(IrType.String));
      var files = new IrLocal("files", IrType.List(file));
      var index = new IrLocal("index", IrType.I32);
      var directory = this.PathOf(Local(parameters[0]));
      return [
        new IrDeclare(names, null),
        OrOnFailure([new IrAssign(names, IrHost.Of(IrHostOp.List, directory))], new IrNone(IrType.Optional(type))),
        new IrDeclare(files, new IrCollection(IrCollectionOp.ListNew, IrType.List(file), [])),
        new IrDeclare(index, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), Count(Local(names))), new IrBlock([
          new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(files), this.NewJavaFile(new IrCall(this.FileResolved(), IrType.String, [directory, Get(Local(names), Local(index))]), at)])),
          Increment(index)
        ])),
        new IrReturn(new IrSome(new IrCollection(IrCollectionOp.ListCopyToArray, type, [Local(files)])))
      ];
    });
  }

  /// <summary><c>mkdir()</c>: whether the directory was made; <c>false</c> where it exists or its parent does not.</summary>
  private string FileMakeDirectory() => this.Helper("java file mkdir", IrType.Bool, [new IrLocal("path", IrType.String)], parameters
    => [OrOnFailure([Ignoring(IrHostOp.MakeDirectory, Local(parameters[0])), new IrReturn(True)], False)]);

  /// <summary>
  /// <c>mkdirs()</c>: <c>false</c> where the path exists; else the directory made, or its parent made or
  /// found first and then it, as <c>File.mkdirs</c> climbs the absolute path.
  /// </summary>
  private string FileMakeDirectories() => this.Helper("java file mkdirs", IrType.Bool, [new IrLocal("path", IrType.String)], parameters => {
    var path = Local(parameters[0]);
    var absolute = new IrLocal("absolute", IrType.String);
    var parent = new IrLocal("parent", IrType.Optional(IrType.String));
    var name = this.FileMakeDirectories();
    var up = new IrUnwrap(Local(parent)) { IsTested = true };
    var made = new IrCall(this.FileMakeDirectory(), IrType.Bool, [Local(absolute)]);
    return [
      new IrIf(IrHost.Of(IrHostOp.Exists, path), Returning(False), null),
      new IrIf(new IrCall(this.FileMakeDirectory(), IrType.Bool, [path]), Returning(True), null),
      new IrDeclare(absolute, new IrCall(this.FileAbsolute(), IrType.String, [path])),
      new IrDeclare(parent, new IrCall(this.FileParent(), IrType.Optional(IrType.String), [Local(absolute)])),
      new IrIf(new IrIsNone(Local(parent)), Returning(False), null),
      new IrReturn(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.LogicalOr, new IrCall(name, IrType.Bool, [up]), IrHost.Of(IrHostOp.Exists, up)), made))
    ];
  });

  /// <summary>
  /// <c>copyTo(target, overwrite, bufferSize)</c> of <c>kotlin.io</c> (#2977), its arguments by position or by
  /// name, evaluated in the order written: the target returned once the copy is made. <c>bufferSize</c>, a
  /// positive constant, changes nothing a program sees; any other is refused, as a size of zero or less
  /// fails or never ends on the JVM.
  /// </summary>
  private IrExpr FileCopy(IrExpr receiver, KCall call) {
    string[] names = ["target", "overwrite", "bufferSize"];
    var given = new KExpression?[names.Length];
    var order = new List<int>();
    var position = 0;
    foreach (var argument in call.Arguments) {
      var index = argument switch {
        KNamedArgument named => Array.IndexOf(names, named.Name),
        KSpread => -1,
        _ => position++
      };
      if (index < 0 || index >= names.Length || given[index] is not null)
        throw Refuse(KotlinFrontend.Function, argument, "copyTo takes a target, overwrite and bufferSize, each once");

      given[index] = argument is KNamedArgument { Value: var value } ? value : argument;
      order.Add(index);
    }

    if (given[0] is not { } targetArgument)
      throw Refuse(KotlinFrontend.Function, call, "copyTo without a target is outside the imported subset");
    if (given[2] is { } size && size is not KInteger { Long: false, Unsigned: false, Value: > 0 and <= int.MaxValue })
      throw Refuse(KotlinFrontend.Function, size, "copyTo with a bufferSize but a positive constant is outside the imported subset");

    var source = this.Once(receiver, "source");
    IrExpr? target = null;
    IrExpr overwrite = False;
    foreach (var index in order) {
      if (index == 0) {
        var file = this.Value(this.Expression(targetArgument, receiver.Type));
        if (!this.IsJavaFile(file.Type))
          throw Refuse(KotlinFrontend.Function, targetArgument, $"copyTo of a {Spelled(file.Type)}, which is no File, is outside the imported subset");

        target = this.Once(file, "target");
      } else if (index == 1) {
        overwrite = this.Once(this.Coerce(this.Expression(given[1]!, IrType.Bool), IrType.Bool, given[1]!), "overwrite");
      }
    }

    this._pending.Add(new IrExprStmt(new IrCall(this.FileCopied(), IrType.Void, [this.PathOf(source), this.PathOf(target!), overwrite])));
    return target!;
  }

  /// <summary>
  /// The copy of <c>kotlin.io</c>'s <c>File.copyTo</c> (#2977): a missing source a <c>NoSuchFileException</c>, a
  /// target that exists a <c>FileAlreadyExistsException</c> without <c>overwrite</c> and removed with it, a
  /// directory made for a directory, and for a file the directories of the target made and the bytes
  /// copied. The exceptions are the IR's <c>IoError</c> with the messages of <c>FileSystemException</c>,
  /// <c>"source -> target: reason"</c>, of kinds no <c>FileNotFoundException</c> clause selects.
  /// </summary>
  private string FileCopied() => this.Helper("java file copy", IrType.Void, [new IrLocal("from", IrType.String), new IrLocal("to", IrType.String), new IrLocal("overwrite", IrType.Bool)], parameters => {
    var (from, to, overwrite) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
    IrStmt Fail(IrIoErrorKind kind, IrExpr message)
      => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [message, new IrConst(IrType.I32, (int)kind)]));
    IrExpr Both(string reason) => Concat(from, new IrStrConst(" -> "), to, new IrStrConst(": " + reason));
    IrStmt Unless(IrExpr condition, IrStmt failure) => new IrIf(Not(condition), new IrBlock([failure]), null);
    var parent = new IrLocal("parent", IrType.Optional(IrType.String));
    return [
      Unless(IrHost.Of(IrHostOp.Exists, from), Fail(IrIoErrorKind.Other, Concat(from, new IrStrConst(": The source file doesn't exist.")))),
      new IrIf(IrHost.Of(IrHostOp.Exists, to), new IrBlock([
        Unless(overwrite, Fail(IrIoErrorKind.AlreadyExists, Both("The destination file already exists."))),
        Unless(new IrCall(this.FileDelete(), IrType.Bool, [to]), Fail(IrIoErrorKind.AlreadyExists, Both("Tried to overwrite the destination, but failed to delete it.")))
      ]), null),
      new IrIf(IrHost.Of(IrHostOp.IsDirectory, from),
        new IrBlock([Unless(new IrCall(this.FileMakeDirectories(), IrType.Bool, [to]), Fail(IrIoErrorKind.Other, Both("Failed to create target directory.")))]),
        new IrBlock([
          new IrDeclare(parent, new IrCall(this.FileParent(), IrType.Optional(IrType.String), [to])),
          new IrIf(Not(new IrIsNone(Local(parent))), new IrBlock([new IrExprStmt(new IrCall(this.FileMakeDirectories(), IrType.Bool, [new IrUnwrap(Local(parent))]))]), null),
          new IrExprStmt(new IrCall(this.FileWriteBytes(), IrType.Void, [to, new IrCall(this.FileReadBytes(), IrType.Array(IrType.I8), [from])]))
        ]))
    ];
  });

  /// <summary><c>delete()</c>: a file or an empty directory removed; <c>false</c> where it cannot be.</summary>
  private string FileDelete() => this.Helper("java file delete", IrType.Bool, [new IrLocal("path", IrType.String)], parameters => {
    var path = Local(parameters[0]);
    return [
      OrOnFailure([
        new IrIf(IrHost.Of(IrHostOp.IsDirectory, path), new IrBlock([Ignoring(IrHostOp.RemoveDirectory, path)]), new IrBlock([Ignoring(IrHostOp.Remove, path)])),
        new IrReturn(True)
      ], False)
    ];
  });

  /// <summary><c>renameTo(f)</c>: whether the file or directory was renamed, as <c>rename</c> replaces a file at the target.</summary>
  private string FileRename() => this.Helper("java file rename", IrType.Bool, [new IrLocal("from", IrType.String), new IrLocal("to", IrType.String)], parameters
    => [OrOnFailure([Ignoring(IrHostOp.Rename, Local(parameters[0]), Local(parameters[1])), new IrReturn(True)], False)]);

  /// <summary>
  /// A file opened, used and closed on every way out: <paramref name="use"/> gives the statements over the
  /// open file and the value returned, if any.
  /// </summary>
  private static List<IrStmt> WithFile(IrExpr path, IrFileOpen how, IrLocal file, IEnumerable<IrStmt> use)
    => [
      new IrDeclare(file, IrHost.Open(path, how)),
      new IrTry(new IrBlock([.. use]), [], new IrBlock([Ignoring(IrHostOp.Close, Local(file))]))
    ];

  /// <summary><c>readText()</c>: the text of a file in UTF-8, its line ends as they are.</summary>
  private string FileReadText() => this.Helper("java file read text", IrType.String, [new IrLocal("path", IrType.String)], parameters => {
    var file = new IrLocal("file", IrHostFiles.TextFileType);
    return WithFile(Local(parameters[0]), IrFileOpen.Text(IrHostMode.Read, IrTextEncoding.Utf8, IrNewline.Untranslated), file, [new IrReturn(IrHost.Of(IrHostOp.Read, Local(file)))]);
  });

  /// <summary><c>writeText(s)</c>: a file created or emptied and the text written in UTF-8, its line ends as they are.</summary>
  private string FileWriteText() => this.Helper("java file write text", IrType.Void, [new IrLocal("path", IrType.String), new IrLocal("text", IrType.String)], parameters => {
    var file = new IrLocal("file", IrHostFiles.TextFileType);
    return WithFile(Local(parameters[0]), IrFileOpen.Text(IrHostMode.Write, IrTextEncoding.Utf8, IrNewline.Untranslated), file, [Ignoring(IrHostOp.WriteFile, Local(file), Local(parameters[1]))]);
  });

  /// <summary><c>readBytes()</c>: the bytes of a file.</summary>
  private string FileReadBytes() => this.Helper("java file read bytes", IrType.Array(IrType.I8), [new IrLocal("path", IrType.String)], parameters => {
    var file = new IrLocal("file", IrHostFiles.BinaryFileType);
    return WithFile(Local(parameters[0]), IrFileOpen.Bytes(IrHostMode.Read), file, [
      new IrReturn(new IrCall(this.BytesConverted(IrType.I8), IrType.Array(IrType.I8), [IrHost.Of(IrHostOp.Read, Local(file))]))
    ]);
  });

  /// <summary><c>writeBytes(b)</c>: a file created or emptied and the bytes written.</summary>
  private string FileWriteBytes() => this.Helper("java file write bytes", IrType.Void, [new IrLocal("path", IrType.String), new IrLocal("bytes", IrType.Array(IrType.I8))], parameters => {
    var file = new IrLocal("file", IrHostFiles.BinaryFileType);
    return WithFile(Local(parameters[0]), IrFileOpen.Bytes(IrHostMode.Write), file, [
      Ignoring(IrHostOp.WriteFile, Local(file), new IrCall(this.BytesConverted(IrType.U8), IrType.Array(IrType.U8), [Local(parameters[1])]))
    ]);
  });

  /// <summary>
  /// The bytes of an array as the other byte type, each of the same bits: the host's <c>u8</c> as
  /// Kotlin's <c>ByteArray</c> of <c>i8</c>, and back.
  /// </summary>
  private string BytesConverted(IrType target) {
    var source = target == IrType.I8 ? IrType.U8 : IrType.I8;
    return this.Helper(target == IrType.I8 ? "bytes signed" : "bytes unsigned", IrType.Array(target), [new IrLocal("bytes", IrType.Array(source))], parameters => {
      var bytes = Local(parameters[0]);
      var converted = new IrLocal("converted", IrType.Array(target));
      var index = new IrLocal("index", IrType.I32);
      return [
        new IrDeclare(converted, new IrNewArray(IrType.Array(target), new IrArrayLength(bytes))),
        new IrDeclare(index, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), new IrArrayLength(bytes)), new IrBlock([
          new IrStore(Local(converted), Local(index), new IrConvert(target, new IrArrayLoad(bytes, Local(index)))),
          Increment(index)
        ])),
        new IrReturn(Local(converted))
      ];
    });
  }

  /// <summary><c>hashCode()</c> of a file on Unix: the path's <c>String.hashCode</c> xor 1234321.</summary>
  private string FileHash() => this.Helper("java file hash", IrType.I32, [new IrLocal("path", IrType.String)], parameters =>
    [new IrReturn(Binary(IrBinaryOp.Xor, new IrCall(this.StringHash(), IrType.I32, [Local(parameters[0])]), Integer(1234321)))]);

  /// <summary><c>String.hashCode()</c> as the JDK specifies it: <c>s[0]*31^(n-1) + … + s[n-1]</c> over the UTF-16 code units, wrapping at 32 bits; 0 for the empty string.</summary>
  private string StringHash() => this.Helper("java string hash", IrType.I32, [new IrLocal("text", IrType.String)], parameters => {
    var text = Local(parameters[0]);
    var hash = new IrLocal("hash", IrType.I32);
    var index = new IrLocal("index", IrType.I32);
    return [
      new IrDeclare(hash, Integer(0)),
      new IrDeclare(index, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
        new IrAssign(hash, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Local(hash), Integer(31)), CodeAt(text, Local(index)))),
        Increment(index)
      ])),
      new IrReturn(Local(hash))
    ];
  });

  #endregion

}
