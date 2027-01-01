namespace Polypiler.Core.IR;

/// <summary>What <see cref="IrHostOp.Open"/> opens a file for, as Python's <c>open()</c> names the modes <c>r</c>, <c>w</c>, <c>a</c> and <c>x</c>.</summary>
public enum IrHostMode {

  /// <summary>Reading a file that exists.</summary>
  Read,

  /// <summary>Writing a file, created or emptied.</summary>
  Write,

  /// <summary>Writing at the end of a file, created where it does not exist.</summary>
  Append,

  /// <summary>Writing a file that must not exist yet.</summary>
  Exclusive

}

/// <summary>The encodings of a text file (ADR 0010 item 4), each with strict errors.</summary>
public enum IrTextEncoding {

  /// <summary>UTF-8, the encoding every frontend passes unless the source names another.</summary>
  Utf8,

  /// <summary>UTF-8 with a byte order mark written at the start of a file and skipped where a file starts with one.</summary>
  Utf8Sig,

  /// <summary>ISO 8859-1: a byte per code point below 256.</summary>
  Latin1,

  /// <summary>ASCII: a byte per code point below 128.</summary>
  Ascii,

  /// <summary>UTF-16 with a byte order mark: little-endian with the mark <c>FF FE</c> written, either order read by its mark; a file of text without a mark does not decode.</summary>
  Utf16

}

/// <summary>How a text file treats line terminators, as Python's <c>open(newline=…)</c> does.</summary>
public enum IrNewline {

  /// <summary><c>None</c>: <c>\r\n</c> and <c>\r</c> are read as <c>\n</c>, and <c>\n</c> is written as the host's separator.</summary>
  Universal,

  /// <summary><c>''</c>: nothing is translated, and a line ends at <c>\n</c>, <c>\r\n</c> or <c>\r</c>.</summary>
  Untranslated,

  /// <summary><c>'\n'</c>: nothing is translated, and a line ends at <c>\n</c>.</summary>
  Lf,

  /// <summary><c>'\r\n'</c>: <c>\n</c> is written as <c>\r\n</c>, and a line ends at <c>\r\n</c>.</summary>
  Crlf,

  /// <summary><c>'\r'</c>: <c>\n</c> is written as <c>\r</c>, and a line ends at <c>\r</c>.</summary>
  Cr

}

/// <summary>What a host operation failed with (ADR 0010 item 3), the <see cref="IrExceptionClass.Kind"/> of an <see cref="IrExceptionClass.IoError"/>.</summary>
public enum IrIoErrorKind {

  /// <summary>Any other failure.</summary>
  Other,

  /// <summary>The file, or a directory of its path, does not exist.</summary>
  NotFound,

  /// <summary>The host does not allow it.</summary>
  PermissionDenied,

  /// <summary>An exclusive creation of a file that exists.</summary>
  AlreadyExists,

  /// <summary>The path names a directory where a file is needed.</summary>
  IsADirectory,

  /// <summary>A part of the path that should be a directory is a file.</summary>
  NotADirectory,

  /// <summary>Bytes that do not decode, or text that does not encode, in the encoding of a text file.</summary>
  InvalidData,

  /// <summary>A value too large for the type the platform holds it in: POSIX's <c>EOVERFLOW</c>, such as a year beyond C's <c>int</c>.</summary>
  ValueTooLarge,

  /// <summary>An argument the platform rejects: POSIX's <c>EINVAL</c>, such as a sleep whose deadline is beyond the kernel's clock.</summary>
  InvalidArgument,

  /// <summary>A directory removed that still has entries (#1942).</summary>
  DirectoryNotEmpty

}

/// <summary>How <see cref="IrHostOp.Open"/> opens a file: its mode, and for a text file its encoding and newline handling.</summary>
/// <param name="Mode">The mode.</param>
/// <param name="Binary">Whether the file is read and written as bytes.</param>
/// <param name="Encoding">The encoding of a text file; <see langword="null"/> for a binary one.</param>
/// <param name="Newline">The newline handling of a text file; <see langword="null"/> for a binary one.</param>
public sealed record IrFileOpen(IrHostMode Mode, bool Binary, IrTextEncoding? Encoding, IrNewline? Newline) {

  /// <summary>A text file.</summary>
  /// <param name="mode">The mode.</param>
  /// <param name="encoding">The encoding.</param>
  /// <param name="newline">The newline handling.</param>
  /// <returns>How it is opened.</returns>
  public static IrFileOpen Text(IrHostMode mode, IrTextEncoding encoding = IrTextEncoding.Utf8, IrNewline newline = IrNewline.Universal) => new(mode, false, encoding, newline);

  /// <summary>A binary file.</summary>
  /// <param name="mode">The mode.</param>
  /// <returns>How it is opened.</returns>
  public static IrFileOpen Bytes(IrHostMode mode) => new(mode, true, null, null);

}

/// <summary>
/// The files of the host (#1760, ADR 0010): the two opaque types of an open file, classes of the library
/// no module declares, and the rules of how one is opened.
/// </summary>
public static class IrHostFiles {

  static IrHostFiles() {
    TextFile = Opaque("TextFile");
    BinaryFile = Opaque("BinaryFile");
    TextFileType = IrType.Object(TextFile);
    BinaryFileType = IrType.Object(BinaryFile);
    Bytes = IrType.Array(IrType.U8);
    ReadStreamType = IrType.Stream(IrType.U8, IrStreamCapabilities.Read | IrStreamCapabilities.Seek | IrStreamCapabilities.Length);
    WriteStreamType = IrType.Stream(IrType.U8, IrStreamCapabilities.Write);
  }

  /// <summary>The class of an open text file, which is read and written as strings.</summary>
  public static IrClassType TextFile { get; }

  /// <summary>The class of an open binary file, which is read and written as <c>u8[]</c>.</summary>
  public static IrClassType BinaryFile { get; }

  /// <summary>The type of a reference to an open text file.</summary>
  public static IrType TextFileType { get; }

  /// <summary>The type of a reference to an open binary file.</summary>
  public static IrType BinaryFileType { get; }

  /// <summary>What a binary file holds, <c>u8[]</c>.</summary>
  public static IrType Bytes { get; }

  /// <summary>The type of a file <see cref="IrHostOp.StreamOpen"/> opens (#2745): <c>stream&lt;u8, rsl&gt;</c>, read, positioned and of a length.</summary>
  public static IrType ReadStreamType { get; }

  /// <summary>The type of a file <see cref="IrHostOp.StreamCreate"/> creates (#2745): <c>stream&lt;u8, w&gt;</c>, written in order.</summary>
  public static IrType WriteStreamType { get; }

  /// <summary>The type of a file opened as text or as bytes.</summary>
  /// <param name="binary">Whether it is binary.</param>
  /// <returns><see cref="BinaryFileType"/> or <see cref="TextFileType"/>.</returns>
  public static IrType TypeOf(bool binary) => binary ? BinaryFileType : TextFileType;

  /// <summary>Whether a type is one of an open file.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> for <see cref="TextFileType"/> and <see cref="BinaryFileType"/>.</returns>
  public static bool IsFile(IrType type) => type == TextFileType || type == BinaryFileType;

  /// <summary>What a file of a type is read and written as: <c>u8[]</c> for a binary file, a string for every other type.</summary>
  /// <param name="file">The type of the file.</param>
  /// <returns>The type of its content.</returns>
  public static IrType ContentOf(IrType file) => file == BinaryFileType ? Bytes : IrType.String;

  /// <summary>Why a way to open a file is wrong, or <see langword="null"/>: a text file needs an encoding and a newline handling, a binary file takes neither.</summary>
  /// <param name="file">How it is opened.</param>
  /// <returns>The problem, or <see langword="null"/>.</returns>
  public static string? Problem(IrFileOpen file)
    => file.Binary && (file.Encoding is not null || file.Newline is not null) ? "HostOpen of a binary file with an encoding or a newline handling"
      : !file.Binary && (file.Encoding is null || file.Newline is null) ? "HostOpen of a text file without an encoding or a newline handling"
      : null;

  /// <summary>The name Python gives an encoding: <c>utf-8</c>, <c>utf-8-sig</c>, <c>latin-1</c>, <c>ascii</c> or <c>utf-16</c>.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <returns>Its name.</returns>
  public static string Name(IrTextEncoding encoding) => encoding switch {
    IrTextEncoding.Utf8 => "utf-8",
    IrTextEncoding.Utf8Sig => "utf-8-sig",
    IrTextEncoding.Latin1 => "latin-1",
    IrTextEncoding.Ascii => "ascii",
    _ => "utf-16"
  };

  internal static IrClassType Opaque(string name) {
    var type = new IrClassType(name) { IsLibrary = true, IsSealed = true };
    type.Inherit(null, []);
    type.Define([]);
    type.DefineMembers([], [], [], []);
    return type;
  }

}
