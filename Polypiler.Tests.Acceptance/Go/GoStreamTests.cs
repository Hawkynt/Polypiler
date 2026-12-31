using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// Streams of bytes in Go (#4594): the file streams of <c>java.io</c> against what <c>kotlinc</c> 2.4.21 and its JDK
/// printed for the same snippet on Linux, and every operation on the readers and writers of Go's own library a caller
/// may hand over, against <c>docs/reference/streams.md</c>.
/// </summary>
[TestFixture, Category("EndToEnd"), Category("Layer.go"), RequiresToolchain("go")]
public sealed class GoStreamTests {

  private const string Ten = "val p = File(\"ten.bin\"); ";
  private const string Closed = "val s = FileInputStream(\"ten.bin\"); s.close(); ";

  /// <summary>The snippets of <c>KotlinJavaStreamsTests</c> that use a file, with what the JDK printed; <c>ten.bin</c> holds 0, 30, 60, … 270 as bytes.</summary>
  private static readonly (string Body, string Expected)[] _files = [
    (Ten + "FileInputStream(p).use { listOf(it.read(), it.read(), it.read()) }", "[0, 30, 60]"),
    (Ten + "FileInputStream(p).use { s -> val b = ByteArray(4); val out = mutableListOf<Int>(); while (true) { val n = s.read(b, 0, 4); out.add(n); if (n < 0) break }; out }", "[4, 4, 2, -1]"),
    (Ten + "FileInputStream(p).use { it.read(ByteArray(2), 0, 0) }", "0"),
    ("FileInputStream(File(\"empty.bin\")).use { listOf(it.read(), it.read(ByteArray(3)), it.available(), it.readBytes().size) }", "[-1, -1, 0, 0]"),
    (Closed + "s.read()", "IOException: Stream Closed"),
    (Closed + "s.read(ByteArray(2), 0, 0)", "0"),
    (Closed + "s.skip(1)", "IOException: Bad file descriptor"),
    (Closed + "s.available()", "IOException: Stream Closed"),
    (Closed + "s.close(); \"ok\"", "ok"),
    (Ten + "FileInputStream(p).use { \"\" + it.skip(3) + \" \" + it.read() }", "3 90"),
    (Ten + "FileInputStream(p).use { it.read(); it.read(); \"\" + it.skip(-1) + \" \" + it.read() }", "-1 30"),
    (Ten + "FileInputStream(p).use { \"\" + it.skip(-1) + \" \" + it.read() }", "IOException: Invalid argument"),
    (Ten + "FileInputStream(p).use { \"\" + it.skip(20) + \" \" + it.read() + \" \" + it.available() }", "20 -1 0"),
    (Ten + "FileInputStream(p).use { listOf(it.available(), it.read(), it.available()) }", "[10, 0, 9]"),
    (Ten + "FileInputStream(p).use { it.read(); it.readBytes().toList() }", "[30, 60, 90, 120, -106, -76, -46, -16, 14]"),
    (Ten + "FileInputStream(p).use { listOf(it.readNBytes(3).toList(), it.readNBytes(100).toList(), it.readNBytes(1).toList()) }", "[[0, 30, 60], [90, 120, -106, -76, -46, -16, 14], []]"),
    ("FileInputStream(File(\"nope.bin\")).use { it.read() }", "FileNotFoundException: nope.bin (No such file or directory)"),
    ("FileInputStream(File(\"d\")).use { it.read() }", "FileNotFoundException: d (Is a directory)"),
    (Ten + "FileInputStream(p).use { it.channel.position(5); \"\" + it.read() + \" \" + it.channel.position() }", "150 6"),
    (Ten + "FileInputStream(p).use { it.channel.position(20); \"\" + it.read() + \" \" + it.read(ByteArray(3), 0, 3) + \" \" + it.read(ByteArray(3), 0, 0) + \" \" + it.available() + \" \" + it.skip(2) }", "-1 -1 0 0 2"),
    (Ten + "FileInputStream(p).use { it.channel.position(-1); 0 }", "IllegalArgumentException"),
    (Ten + "FileInputStream(p).use { val b = ByteArray(16); listOf(it.read(b, 2, 14), it.read(b)) }", "[10, -1]"),
    ("val o = FileOutputStream(File(\"out1.bin\")); o.write(65); o.write(byteArrayOf(1, 2, 3)); o.write(byteArrayOf(9, 8, 7, 6), 1, 2); o.write(-200); o.flush(); o.close(); File(\"out1.bin\").readBytes().toList()", "[65, 1, 2, 3, 8, 7, 56]"),
    ("val o = FileOutputStream(File(\"out2.bin\")); o.close(); o.write(1)", "IOException: Stream Closed"),
    ("val o = FileOutputStream(File(\"out3.bin\")); o.close(); o.close(); o.flush(); \"ok\"", "ok"),
    ("FileOutputStream(File(\"d\")); \"made\"", "FileNotFoundException: d (Is a directory)"),
    ("FileOutputStream(\"nodir/x\"); \"made\"", "FileNotFoundException: nodir/x (No such file or directory)")
  ];

  /// <summary>The snippets as functions <c>f0</c>, <c>f1</c>, … whose value is a text, or the class and the message of what was thrown.</summary>
  private static string Source => "import java.io.*\n" + string.Concat(_files.Select((file, index) => "fun f" + index.ToString(CultureInfo.InvariantCulture) + "(): String = try { \"\" + 0.let { _ -> " + file.Body
    + " } } catch (e: FileNotFoundException) { \"FileNotFoundException: \" + e.message } catch (e: IOException) { \"IOException: \" + e.message } catch (e: IllegalArgumentException) { \"IllegalArgumentException\" }\n"));

  private static GoTranslation Translated(IrModule module, string profile) {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    var translation = GoFixtures.Translate(module, GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    return translation;
  }

  private static string[] Lines(GoTranslation translation, string main) {
    var (exit, output, errors) = GoDriver.Programs(translation.Files!, main, new Dictionary<string, string>(), [[]]).Single();
    Assert.That((exit, errors), Is.EqualTo((0, "")), output);
    return output.TrimEnd('\n').Split('\n');
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void AFileOfJavaIo_DoesWhatTheJdkDoes(string profile) {
    var imported = KotlinFrontend.Import("Streams.kt", Source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    var given = Lines(Translated(imported.Module!, profile), """
      package main

      import (
      	"fmt"
      	"os"

      	gen "polytest/gen"
      )

      func main() {
      	os.Mkdir("d", 0777)
      	os.WriteFile("ten.bin", []byte{0, 30, 60, 90, 120, 150, 180, 210, 240, 14}, 0666)
      	os.WriteFile("empty.bin", nil, 0666)
      	for _, f := range []func() string{
      """ + string.Concat(_files.Select((_, index) => "gen.F" + index.ToString(CultureInfo.InvariantCulture) + ", ")) + """
      } {
      		fmt.Println(f())
      	}
      }
      """);
    Assert.That(given.Zip(_files, (line, file) => $"{file.Body}: {line}"), Is.EqualTo(_files.Select(file => $"{file.Body}: {file.Expected}")));
  }

  private static IrType Stream(IrStreamCapabilities capabilities) => IrType.Stream(IrType.U8, capabilities);

  private static IrStrConst S(string text) => new(text);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExpr View(IrLocal array) => Op(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), R(array));

  /// <summary>
  /// A module with one public function for each operation, and two that read: <c>Kind</c> gives the class of what fails,
  /// 1 for an invalid operation, 100 and its kind for an I/O error, and <c>Path</c> the path of the latter.
  /// </summary>
  private static IrModule Operations() {
    var all = new IrLocal("s", Stream(IrStreamCapabilities.All));
    var (reader, writer, seeker, sized, closer) = (new IrLocal("r", Stream(IrStreamCapabilities.Read)), new IrLocal("w", Stream(IrStreamCapabilities.Write)), new IrLocal("s", Stream(IrStreamCapabilities.Seek)), new IrLocal("s", Stream(IrStreamCapabilities.Length)), new IrLocal("s", Stream(IrStreamCapabilities.None)));
    var (data, position, path, error) = (new IrLocal("p", IrHostFiles.Bytes), new IrLocal("n", IrType.I64), new IrLocal("path", IrType.String), new IrLocal("e", IrType.Object(IrExceptionClass.IoError)));
    IrFunction Value(string name, IrType type, IrLocal[] parameters, IrExpr value) => new(name, true, type, parameters, [], new IrBlock([new IrReturn(value)]));
    IrFunction Effect(string name, IrLocal[] parameters, IrExpr value) => new(name, true, IrType.Void, parameters, [], new IrBlock([new IrExprStmt(value), new IrReturn(null)]));
    var read = Op(IrIntrinsicOp.StreamRead, IrType.I64, R(reader), View(data));
    return new IrModule("Streams", [
      Value("Read", IrType.I64, [reader, data], read),
      Effect("ReadExact", [reader, data], Op(IrIntrinsicOp.StreamReadExact, IrType.Void, R(reader), View(data))),
      Effect("Write", [writer, data], Op(IrIntrinsicOp.StreamWrite, IrType.Void, R(writer), View(data))),
      Effect("Seek", [seeker, position], Op(IrIntrinsicOp.StreamSeek, IrType.Void, R(seeker), R(position))),
      Value("Position", IrType.U64, [seeker], Op(IrIntrinsicOp.StreamPos, IrType.U64, R(seeker))),
      Value("Length", IrType.U64, [sized], Op(IrIntrinsicOp.StreamLen, IrType.U64, R(sized))),
      Effect("Flush", [closer], Op(IrIntrinsicOp.StreamFlush, IrType.Void, R(closer))),
      Effect("Close", [closer], Op(IrIntrinsicOp.StreamClose, IrType.Void, R(closer))),
      Value("Open", IrHostFiles.ReadStreamType, [path], IrHost.Of(IrHostOp.StreamOpen, R(path))),
      Value("Create", IrHostFiles.WriteStreamType, [path], IrHost.Of(IrHostOp.StreamCreate, R(path))),
      Value("Narrow", reader.Type, [all], Op(IrIntrinsicOp.StreamRestrict, reader.Type, R(all))),
      new("Kind", true, IrType.I32, [reader, data], [error], new IrBlock([
        new IrTry(new IrBlock([new IrExprStmt(read), new IrReturn(new IrConst(IrType.I32, 0))]), [
          new IrCatch(IrExceptionClass.InvalidOperationException, null, null, new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))])),
          new IrCatch(IrExceptionClass.IoError, error, null, new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, new IrFieldLoad(R(error), IrExceptionClass.Kind), new IrConst(IrType.I32, 100)))]))
        ], null)])),
      new("Path", true, IrType.String, [reader, data], [error], new IrBlock([
        new IrTry(new IrBlock([new IrExprStmt(read), new IrReturn(S(""))]), [new IrCatch(IrExceptionClass.IoError, error, null, new IrBlock([new IrReturn(new IrFieldLoad(R(error), IrExceptionClass.Path))]))], null)]))
    ]);
  }

  /// <summary>What the program below does, one line for each step, and what the IR says of it.</summary>
  private static readonly string[] _steps = [
    // A reader that gives one byte at a time, one that gives nothing twice before each byte, one whose data comes with its end.
    "one 1 2 3 0 0", "lazy 1 2 3 0 0", "end 3 1 2 3 0 0", "exact 1 2 3 4", "exact of nothing", "exact short: stream ended", "exact empty: stream ended",
    // A broken reader fails with the kind of its error, one without a path as well.
    "broken: broken", "kind 100 without a path true", "kind 102 of x", "kind of a closed file 1",
    // Seeking: behind the end is a position, in front of the start is none.
    "position 0 length 3", "position 9 length 3", "behind the end 0 0 0 0", "seek -1: argument out of range",
    // A buffered writer keeps what it has until the flush.
    "buffered 0", "flushed 2", "close of a buffer",
    "file 2 5 6 0 position 2 length 2", "closed twice", "read: file closed", "read of nothing: file closed", "exact: file closed", "exact of nothing", "write: file closed", "write of nothing: file closed", "seek: file closed", "seek -1: file closed", "position: file closed", "length: file closed", "flush: file closed",
    "open file"
  ];

  private const string Main = """
    package main

    import (
    	"bufio"
    	"bytes"
    	"errors"
    	"fmt"
    	"io"
    	"io/fs"
    	"os"
    	"strings"
    	"testing/iotest"

    	gen "polytest/gen"
    )

    type lazy struct {
    	r     io.Reader
    	calls int
    }

    func (l *lazy) Read(p []byte) (int, error) {
    	l.calls++
    	if l.calls%3 != 0 {
    		return 0, nil
    	}
    	return l.r.Read(p[:1])
    }

    func try(name string, f func()) {
    	defer func() {
    		if r := recover(); r != nil {
    			fmt.Printf("%s: %v\n", name, r)
    		}
    	}()
    	f()
    	fmt.Println(name)
    }

    func all(name string, r io.Reader, size int) {
    	fmt.Print(name)
    	for i := 0; i < 5; {
    		p := make([]byte, size)
    		n := gen.Read(r, p)
    		if size > 1 {
    			fmt.Print(" ", n)
    		}
    		for _, b := range p[:n] {
    			fmt.Print(" ", b)
    			i++
    		}
    		if n == 0 {
    			fmt.Print(" ", gen.Read(r, p))
    			if size == 1 {
    				fmt.Print(" ", gen.Read(r, nil))
    			}
    			break
    		}
    	}
    	fmt.Println()
    }

    func main() {
    	data := []byte{1, 2, 3}
    	all("one", iotest.OneByteReader(bytes.NewReader(data)), 1)
    	all("lazy", &lazy{r: bytes.NewReader(data)}, 1)
    	all("end", iotest.DataErrReader(bytes.NewReader(data)), 4)
    	p := make([]byte, 4)
    	gen.ReadExact(iotest.OneByteReader(strings.NewReader("\x01\x02\x03\x04")), p)
    	fmt.Println("exact", p[0], p[1], p[2], p[3])
    	try("exact of nothing", func() { gen.ReadExact(bytes.NewReader(nil), nil) })
    	try("exact short", func() { gen.ReadExact(bytes.NewReader(data), p) })
    	try("exact empty", func() { gen.ReadExact(bytes.NewReader(nil), p) })
    	broken := iotest.ErrReader(errors.New("broken"))
    	try("broken", func() { gen.Read(broken, p) })
    	fmt.Println("kind", gen.Kind(broken, p), "without a path", gen.Path(broken, p) == nil)
    	denied := iotest.ErrReader(&fs.PathError{Op: "read", Path: "x", Err: fs.ErrPermission})
    	fmt.Println("kind", gen.Kind(denied, p), "of", *gen.Path(denied, p))
    	shut, _ := os.Open(".")
    	shut.Close()
    	fmt.Println("kind of a closed file", gen.Kind(shut, p))

    	s := bytes.NewReader(data)
    	fmt.Println("position", gen.Position(s), "length", gen.Length(s))
    	gen.Seek(s, 9)
    	fmt.Println("position", gen.Position(s), "length", gen.Length(s))
    	fmt.Println("behind the end", gen.Read(s, p), gen.Read(s, p), gen.Read(s, nil), gen.Read(s, p))
    	try("seek -1", func() { gen.Seek(s, -1) })

    	var out bytes.Buffer
    	w := bufio.NewWriter(&out)
    	gen.Write(w, data[:2])
    	fmt.Println("buffered", out.Len())
    	gen.Flush(w)
    	fmt.Println("flushed", out.Len())
    	try("close of a buffer", func() { gen.Close(w); gen.Flush(&out) })

    	f := gen.Create("f")
    	gen.Write(f, []byte{5, 6})
    	gen.Write(f, nil)
    	gen.Flush(f)
    	gen.Close(f)
    	r := gen.Open("f")
    	n := gen.Read(r, p)
    	fmt.Println("file", n, p[0], p[1], gen.Read(r, p), "position", gen.Position(r), "length", gen.Length(r))
    	gen.Close(r)
    	try("closed twice", func() { gen.Close(r) })
    	try("read", func() { gen.Read(r, p) })
    	try("read of nothing", func() { gen.Read(r, nil) })
    	try("exact", func() { gen.ReadExact(r, p) })
    	try("exact of nothing", func() { gen.ReadExact(r, nil) })
    	try("write", func() { gen.Write(f, p) })
    	try("write of nothing", func() { gen.Write(f, nil) })
    	try("seek", func() { gen.Seek(r, 0) })
    	try("seek -1", func() { gen.Seek(r, -1) })
    	try("position", func() { gen.Position(r) })
    	try("length", func() { gen.Length(r) })
    	try("flush", func() { gen.Flush(f) })
    	open := gen.Create("g")
    	try("open file", func() { gen.Flush(open); gen.Close(open) })
    }
    """;

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void EveryOperation_OnReadersAndWritersOfGo(string profile)
    => Assert.That(Lines(Translated(Operations(), profile), Main), Is.EqualTo(_steps));

}
