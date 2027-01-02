using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of the files of the host (#4583, ADR 0010 items 1, 3 and 4). A file of <c>os</c> is read and
/// written as bytes; its text, its lines, what a use of a closed file is and what kind of failure an error
/// tells are the IR's. The first read takes the rest of the file, as the interpreter does, so that data that
/// does not decode fails there whatever line it is in.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The text of the panic of a file used behind its close.</summary>
  public const string FileClosed = "file closed";

  /// <summary>The name of the error type of an operation of the host that failed: its kind, its path and the error of the system.</summary>
  public const string FileError = "plyFileError";

  /// <summary>The name of the helper that gives the kind of an exception of the class <c>IoError</c>.</summary>
  public const string IoKind = "plyIoKind";

  /// <summary>The name of the helper that gives the path of an exception of the class <c>IoError</c>, or <c>nil</c>.</summary>
  public const string IoPath = "plyIoPath";

  /// <summary>The name of the helper that gives the kind of failure an error of the system tells.</summary>
  private const string FailureKind = "plyFailureKind";

  /// <summary>The name of the helper that panics with a <see cref="FileError"/> where there is an error.</summary>
  private const string Failed = "plyFailed";

  /// <summary>The name of the type of an open file, which <see cref="TextFile"/> and <see cref="BinaryFile"/> embed.</summary>
  private const string OpenFile = "plyFile";

  /// <summary>The name of the helper that opens a file for one of the two types.</summary>
  private const string OpenAny = "plyOpenFile";

  /// <summary>The name of the type of an open text file.</summary>
  public const string TextFile = "plyTextFile";

  /// <summary>The name of the type of an open binary file.</summary>
  public const string BinaryFile = "plyBinaryFile";

  /// <summary>The name of the helper that opens a text file: its path, the flags of <c>os</c>, Python's names of its encoding and of its newline handling.</summary>
  public const string OpenText = "plyOpenText";

  /// <summary>The name of the helper that opens a binary file: its path and the flags of <c>os</c>.</summary>
  public const string OpenBinary = "plyOpenBinary";

  /// <summary>The name of the helper of standard input as a text file.</summary>
  public const string Input = "plyInput";

  /// <summary>The name of the helper of standard input as a text file of a byte per character (#3977).</summary>
  public const string InputBytes = "plyInputBytes";

  private const string DecodeText = "plyDecodeText";

  private const string EncodeText = "plyEncodeText";

  private const string LineEnd = "plyLineEnd";

  /// <summary>The name of the helper that tells whether a path names a file or a directory.</summary>
  public const string PathExists = "plyExists";

  /// <summary>The name of the helper that tells whether a path names a directory.</summary>
  public const string IsDirectory = "plyIsDirectory";

  /// <summary>The name of the helper that removes a file.</summary>
  public const string RemoveFile = "plyRemove";

  /// <summary>The name of the helper that makes a directory.</summary>
  public const string MakeDirectory = "plyMakeDirectory";

  /// <summary>The name of the helper that removes an empty directory, which leaves a file alone.</summary>
  public const string RemoveDirectory = "plyRemoveDirectory";

  /// <summary>The name of the helper of the names in a directory, ordered by their code units.</summary>
  public const string ListDirectory = "plyListDirectory";

  /// <summary>The name of the helper of the length of a file.</summary>
  public const string FileSize = "plyFileSize";

  /// <summary>The name of the helper of the time a path last changed.</summary>
  public const string Modified = "plyModified";

  /// <summary>The name of the helper that renames as POSIX's <c>rename</c> does, on every system.</summary>
  public const string Rename = "plyRename";

  /// <summary>The name of the helper of the working directory.</summary>
  public const string WorkingDirectory = "plyWorkingDirectory";

  private static readonly string[] _failures = [Failed, FailureKind, FileError];

  /// <summary>The helpers a helper of the files calls.</summary>
  private static readonly Dictionary<string, string[]> _fileParts = new() {
    [Failed] = _failures,
    [IoKind] = [FileError],
    [IoPath] = [FileError],
    [TextFile] = [OpenFile, .. _failures, DecodeText, EncodeText, LineEnd],
    [BinaryFile] = [OpenFile, .. _failures],
    [OpenText] = [TextFile, OpenAny, OpenFile, .. _failures, DecodeText, EncodeText, LineEnd],
    [OpenBinary] = [BinaryFile, OpenAny, OpenFile, .. _failures],
    [Input] = [TextFile, OpenFile, .. _failures, DecodeText, EncodeText, LineEnd],
    [InputBytes] = [TextFile, OpenFile, .. _failures, DecodeText, EncodeText, LineEnd],
    [RemoveFile] = _failures,
    [MakeDirectory] = _failures,
    [RemoveDirectory] = _failures,
    [ListDirectory] = [CompareText, .. _failures],
    [FileSize] = _failures,
    [Modified] = _failures,
    [Rename] = [RemoveDirectory, .. _failures],
    [WorkingDirectory] = _failures
  };

  /// <summary>The helpers a helper of the files calls, all of them; none for any other.</summary>
  /// <param name="name">The name of the helper.</param>
  /// <returns>Their names.</returns>
  public static IReadOnlyList<string> PartsOfFile(string name) => _fileParts.TryGetValue(name, out var parts) || _streamParts.TryGetValue(name, out parts) ? parts : [];

  /// <summary>Whether a file of the package holds helpers of the files, which all name <see cref="Failed"/> but those of one call.</summary>
  /// <param name="file">The file.</param>
  /// <returns><see langword="true"/> where one of them may import a package of its own.</returns>
  public static bool HasFiles(GoFile file) => file.Declarations.Any(declaration => declaration is GoFuncDecl { Name: Failed });

  /// <summary>The text of a helper of the files, or <see langword="null"/> for another name.</summary>
  private static string? FileText(string name) => _files.GetValueOrDefault(name);

  private static readonly Dictionary<string, string> _files = new() {
    [FileError] = """
      // plyFileError is an operation of the host that failed: the kind of the failure, the path it concerns, if any, and the error.
      type plyFileError struct {
      	kind int32
      	path *string
      	err  error
      }

      func (e *plyFileError) Error() string {
      	return e.err.Error()
      }

      func (e *plyFileError) Unwrap() error {
      	return e.err
      }
      """,
    [IoKind] = """
      func plyIoKind(err error) int32 {
      	if e, ok := err.(*plyFileError); ok {
      		return e.kind
      	}
      	return 0
      }
      """,
    [IoPath] = """
      func plyIoPath(err error) *string {
      	if e, ok := err.(*plyFileError); ok {
      		return e.path
      	}
      	return nil
      }
      """,
    [FailureKind] = $$"""
      func plyFailureKind(path string, err error) int32 {
      	switch {
      	case errors.Is(err, syscall.EISDIR):
      		return {{(int)IrIoErrorKind.IsADirectory}}
      	case errors.Is(err, syscall.ENOTDIR):
      		return {{(int)IrIoErrorKind.NotADirectory}}
      	case errors.Is(err, syscall.ENOTEMPTY):
      		return {{(int)IrIoErrorKind.DirectoryNotEmpty}}
      	case errors.Is(err, fs.ErrPermission):
      		return {{(int)IrIoErrorKind.PermissionDenied}}
      	case errors.Is(err, fs.ErrExist):
      		return {{(int)IrIoErrorKind.AlreadyExists}}
      	case errors.Is(err, syscall.EINVAL):
      		return {{(int)IrIoErrorKind.InvalidArgument}}
      	case errors.Is(err, fs.ErrNotExist):
      		// Windows says so of a file in the path as well.
      		for dir := filepath.Dir(path); dir != filepath.Dir(dir); dir = filepath.Dir(dir) {
      			if info, err := os.Stat(dir); err == nil && !info.IsDir() {
      				return {{(int)IrIoErrorKind.NotADirectory}}
      			}
      		}
      		return {{(int)IrIoErrorKind.NotFound}}
      	}
      	return {{(int)IrIoErrorKind.Other}}
      }
      """,
    [Failed] = """
      func plyFailed(path string, err error) {
      	if err != nil {
      		named := path
      		panic(&plyFileError{kind: plyFailureKind(path, err), path: &named, err: err})
      	}
      }
      """,
    [OpenFile] = $$"""
      // plyFile is an open file, which is either read or written.
      type plyFile struct {
      	file   *os.File
      	path   string
      	writes bool
      	closed bool
      }

      func (f *plyFile) use(writes bool) {
      	if f.closed {
      		panic("{{FileClosed}}")
      	}
      	if f.writes != writes {
      		panic("{{UnsupportedOperation}}")
      	}
      }

      func (f *plyFile) rest() []uint8 {
      	var data bytes.Buffer
      	if info, err := f.file.Stat(); err == nil && info.Mode().IsRegular() {
      		data.Grow(int(info.Size()) + bytes.MinRead)
      	}
      	_, err := data.ReadFrom(f.file)
      	plyFailed(f.path, err)
      	return data.Bytes()
      }

      func (f *plyFile) close() {
      	if f.closed {
      		return
      	}
      	if f.file != os.Stdin {
      		plyFailed(f.path, f.file.Close())
      	}
      	f.closed = true
      }
      """,
    [OpenAny] = """
      func plyOpenFile(path string, flags int) plyFile {
      	// Everybody may read and write a new file, 0666, as far as the umask lets them.
      	file, err := os.OpenFile(path, flags, 0666)
      	if err == nil && flags == os.O_RDONLY {
      		// Go opens a directory to read as well.
      		if info, failed := file.Stat(); failed == nil && info.IsDir() {
      			file.Close()
      			err = &fs.PathError{Op: "open", Path: path, Err: syscall.EISDIR}
      		}
      	}
      	plyFailed(path, err)
      	return plyFile{file: file, path: path, writes: flags != os.O_RDONLY}
      }
      """,
    [TextFile] = """
      // plyTextFile is an open file of text. Its newline is what ends a line and what \n is written as, empty for
      // any of the three, or "universal", which reads each of them as \n and writes \n as the system does.
      type plyTextFile struct {
      	plyFile
      	encoding string
      	newline  string
      	marked   bool
      	decoded  bool
      	text     string
      }

      func (f *plyTextFile) decode() {
      	f.use(false)
      	if f.decoded {
      		return
      	}
      	f.text = plyDecodeText(f.rest(), f.encoding)
      	if f.newline == "universal" && strings.Contains(f.text, "\r") {
      		f.text = strings.NewReplacer("\r\n", "\n", "\r", "\n").Replace(f.text)
      	}
      	f.decoded = true
      }

      func (f *plyTextFile) read() string {
      	f.decode()
      	text := f.text
      	f.text = ""
      	return text
      }

      func (f *plyTextFile) readLine() string {
      	f.decode()
      	end := plyLineEnd(f.text, f.newline)
      	line := f.text[:end]
      	f.text = f.text[end:]
      	return line
      }

      func (f *plyTextFile) write(text string) {
      	f.use(true)
      	newline := f.newline
      	if newline == "universal" && runtime.GOOS == "windows" {
      		newline = "\r\n"
      	}
      	if newline == "\r\n" || newline == "\r" {
      		text = strings.ReplaceAll(text, "\n", newline)
      	}
      	if f.encoding != "utf-8" {
      		text = plyEncodeText(text, f.encoding, f.marked)
      	}
      	_, err := f.file.WriteString(text)
      	plyFailed(f.path, err)
      	f.marked = true
      }
      """,
    [LineEnd] = """
      func plyLineEnd(text, newline string) int {
      	var end int
      	switch newline {
      	case "":
      		end = strings.IndexAny(text, "\r\n")
      		if end >= 0 && strings.HasPrefix(text[end:], "\r\n") {
      			end++
      		}
      	case "\r\n":
      		end = strings.Index(text, newline)
      		if end >= 0 {
      			end++
      		}
      	case "\r":
      		end = strings.Index(text, newline)
      	default:
      		end = strings.Index(text, "\n")
      	}
      	if end < 0 {
      		return len(text)
      	}
      	return end + 1
      }
      """,
    [DecodeText] = $$"""
      func plyDecodeText(data []uint8, encoding string) string {
      	valid := true
      	switch encoding {
      	case "latin-1":
      		text := make([]rune, len(data))
      		for i, b := range data {
      			text[i] = rune(b)
      		}
      		return string(text)
      	case "ascii":
      		for _, b := range data {
      			valid = valid && b < utf8.RuneSelf
      		}
      	case "utf-16":
      		var order binary.ByteOrder = binary.LittleEndian
      		if bytes.HasPrefix(data, []uint8{0xFE, 0xFF}) {
      			order = binary.BigEndian
      		} else {
      			valid = len(data) == 0 || bytes.HasPrefix(data, []uint8{0xFF, 0xFE})
      		}
      		valid = valid && len(data)%2 == 0
      		var text strings.Builder
      		for i := 2; valid && i < len(data); i += 2 {
      			r := rune(order.Uint16(data[i:]))
      			if utf16.IsSurrogate(r) {
      				i += 2
      				if i < len(data) {
      					r = utf16.DecodeRune(r, rune(order.Uint16(data[i:])))
      				}
      				valid = i < len(data) && r != utf8.RuneError
      			}
      			text.WriteRune(r)
      		}
      		if valid {
      			return text.String()
      		}
      	default:
      		if encoding == "utf-8-sig" {
      			data = bytes.TrimPrefix(data, []uint8("\uFEFF"))
      		}
      		valid = utf8.Valid(data)
      	}
      	if !valid {
      		panic(&plyFileError{kind: {{(int)IrIoErrorKind.InvalidData}}, err: errors.New("the data is no " + encoding)})
      	}
      	return string(data)
      }
      """,
    [EncodeText] = $$"""
      func plyEncodeText(text, encoding string, marked bool) string {
      	var data strings.Builder
      	limit := rune(0xFF)
      	switch encoding {
      	case "utf-8-sig":
      		if marked {
      			return text
      		}
      		return "\uFEFF" + text
      	case "utf-16":
      		if !marked {
      			text = "\uFEFF" + text
      		}
      		for _, unit := range utf16.Encode([]rune(text)) {
      			data.WriteByte(uint8(unit))
      			data.WriteByte(uint8(unit >> 8))
      		}
      		return data.String()
      	case "ascii":
      		limit = 0x7F
      	}
      	for _, r := range text {
      		if r > limit {
      			panic(&plyFileError{kind: {{(int)IrIoErrorKind.InvalidData}}, err: errors.New("the text has no form in " + encoding)})
      		}
      		data.WriteByte(uint8(r))
      	}
      	return data.String()
      }
      """,
    [OpenText] = """
      func plyOpenText(path string, flags int, encoding, newline string) *plyTextFile {
      	f := &plyTextFile{plyFile: plyOpenFile(path, flags), encoding: encoding, newline: newline}
      	if flags&os.O_APPEND != 0 {
      		info, err := f.file.Stat()
      		plyFailed(path, err)
      		f.marked = info.Size() > 0
      	}
      	return f
      }
      """,
    [Input] = """
      func plyInput() *plyTextFile {
      	return &plyTextFile{plyFile: plyFile{file: os.Stdin}, encoding: "utf-8"}
      }
      """,
    [InputBytes] = """
      func plyInputBytes() *plyTextFile {
      	return &plyTextFile{plyFile: plyFile{file: os.Stdin}, encoding: "latin-1"}
      }
      """,
    [BinaryFile] = """
      // plyBinaryFile is an open file of bytes. What it gives are parts of what was read, none of them given twice.
      type plyBinaryFile struct {
      	plyFile
      	loaded bool
      	data   []uint8
      }

      func (f *plyBinaryFile) take(line bool) []uint8 {
      	f.use(false)
      	if !f.loaded {
      		f.data = f.rest()
      		f.loaded = true
      	}
      	end := len(f.data)
      	if line {
      		if feed := bytes.Index(f.data, []uint8("\n")); feed >= 0 {
      			end = feed + 1
      		}
      	}
      	taken := f.data[:end:end]
      	f.data = f.data[end:]
      	return taken
      }

      func (f *plyBinaryFile) read() []uint8 {
      	return f.take(false)
      }

      func (f *plyBinaryFile) readLine() []uint8 {
      	return f.take(true)
      }

      func (f *plyBinaryFile) write(data []uint8) {
      	f.use(true)
      	_, err := f.file.Write(data)
      	plyFailed(f.path, err)
      }
      """,
    [OpenBinary] = """
      func plyOpenBinary(path string, flags int) *plyBinaryFile {
      	return &plyBinaryFile{plyFile: plyOpenFile(path, flags)}
      }
      """,
    [PathExists] = """
      func plyExists(path string) bool {
      	_, err := os.Stat(path)
      	return err == nil
      }
      """,
    [IsDirectory] = """
      func plyIsDirectory(path string) bool {
      	info, err := os.Stat(path)
      	return err == nil && info.IsDir()
      }
      """,
    [RemoveFile] = """
      func plyRemove(path string) {
      	info, err := os.Lstat(path)
      	if err == nil && info.IsDir() {
      		// Go removes an empty directory as well.
      		err = &fs.PathError{Op: "remove", Path: path, Err: syscall.EISDIR}
      	} else if err == nil {
      		err = os.Remove(path)
      	}
      	plyFailed(path, err)
      }
      """,
    [MakeDirectory] = """
      func plyMakeDirectory(path string) {
      	plyFailed(path, os.Mkdir(path, os.ModePerm))
      }
      """,
    [RemoveDirectory] = """
      func plyRemoveDirectory(path string) {
      	info, err := os.Lstat(path)
      	if err == nil && !info.IsDir() {
      		err = &fs.PathError{Op: "remove", Path: path, Err: syscall.ENOTDIR}
      	} else if err == nil {
      		err = os.Remove(path)
      		if errors.Is(err, fs.ErrExist) {
      			// Windows has a number of its own for a directory that is not empty.
      			err = &fs.PathError{Op: "remove", Path: path, Err: syscall.ENOTEMPTY}
      		}
      	}
      	plyFailed(path, err)
      }
      """,
    [ListDirectory] = """
      func plyListDirectory(path string) *[]string {
      	entries, err := os.ReadDir(path)
      	if info, failed := os.Stat(path); failed == nil && !info.IsDir() {
      		err = &fs.PathError{Op: "readdir", Path: path, Err: syscall.ENOTDIR}
      	}
      	plyFailed(path, err)
      	names := make([]string, len(entries))
      	for i, entry := range entries {
      		names[i] = strings.ToValidUTF8(entry.Name(), "\uFFFD")
      	}
      	sort.Slice(names, func(i, j int) bool {
      		return plyCompareText(names[i], names[j]) < 0
      	})
      	return &names
      }
      """,
    [FileSize] = """
      func plyFileSize(path string) float64 {
      	info, err := os.Stat(path)
      	if err == nil && info.IsDir() {
      		err = &fs.PathError{Op: "stat", Path: path, Err: syscall.EISDIR}
      	}
      	plyFailed(path, err)
      	return float64(info.Size())
      }
      """,
    [Modified] = """
      func plyModified(path string) int64 {
      	info, err := os.Stat(path)
      	plyFailed(path, err)
      	return info.ModTime().UnixNano()
      }
      """,
    [Rename] = """
      func plyRename(from, to string) {
      	source, err := os.Lstat(from)
      	plyFailed(from, err)
      	if target, missing := os.Lstat(to); missing == nil && !os.SameFile(source, target) {
      		// Go refuses every directory as the target.
      		if source.IsDir() {
      			plyRemoveDirectory(to)
      		} else if target.IsDir() {
      			plyFailed(to, &fs.PathError{Op: "rename", Path: to, Err: syscall.EISDIR})
      		}
      	}
      	err = os.Rename(from, to)
      	if errors.Is(err, fs.ErrNotExist) || errors.Is(err, syscall.ENOTDIR) {
      		plyFailed(to, err)
      	}
      	plyFailed(from, err)
      }
      """,
    [WorkingDirectory] = """
      func plyWorkingDirectory() string {
      	path, err := os.Getwd()
      	plyFailed(".", err)
      	return strings.ToValidUTF8(path, "\uFFFD")
      }
      """
  };

}
