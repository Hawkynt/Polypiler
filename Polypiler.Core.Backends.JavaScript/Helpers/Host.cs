// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

/// <summary>
/// The helpers of the host (ADR 0010) on node: the arguments after the script, a write that writes
/// nothing for a null string, an environment variable that is null when it is not set, and the platform
/// in the IR's four names, and the full path of the script (#1874). The files (#1760) are node's synchronous <c>fs</c>, which
/// <c>process.getBuiltinModule</c> gives a script and a module alike: an open file is an object of its
/// descriptor, its mode and the text or bytes left to read; the encodings and newline handlings follow
/// the IR's statement of them (<c>Polypiler.Core.IR.IrFileText</c>), each error of node is an
/// <c>IoError</c> by its <c>code</c>, and a path is checked before it is opened, so that a directory and
/// a file in the place of a directory are told apart on every platform.
/// </summary>
internal static partial class JavaScriptHelpers {

  /// <summary>The names of the helpers of the host, in their order.</summary>
  private static IEnumerable<string> HostOrder => [
    "$hostArgs", "$hostWrite", "$hostWriteBytes", "$hostEnv", "$hostPlatform", "$hostProgram", "$hostSecure",
    "$fileKind", "$fileCheck", "$fileError", "$fileOpen", "$fileUsable", "$fileRest", "$fileLone", "$fileDecode", "$fileEncode",
    "$fileRead", "$fileWrite", "$fileClose", "$fileExists", "$fileRemove", "$fileInput", "$fileInputBytes", "$dirOf", "$dirMake", "$dirRemove", "$dirList", "$fileSize",
    "$clockNumber", "$clockMs", "$clockHalves", "$clockWall", "$clockOffset", "$clockMono", "$clockSleep"
  ];

  /// <summary>The helper that gives standard input as a text file of an encoding, its line ends untranslated.</summary>
  private static string InputSource(string name, IrTextEncoding encoding) => $$"""
    function {{name}}() {
      @const fs = process.getBuiltinModule("fs");
      @const chunks = [];
      @const buffer = Buffer.alloc(65536);
      while (true) {
        @let count;
        try {
          count = fs.readSync(0, buffer, 0, buffer.length, null);
        } catch (error) {
          if (error.code === "EAGAIN") continue;
          if (error.code === "EOF") break;
          throw $fileError(error, null);
        }
        if (count === 0) break;
        chunks.push(Buffer.from(buffer.subarray(0, count)));
      }
      return { fd: 0, reading: true, binary: false, encoding: {{(int)encoding}}, newline: 1, closed: false, atStart: true, text: $fileDecode({{(int)encoding}}, Buffer.concat(chunks)), bytes: null, position: 0 };
    }
    """;

  /// <summary>The text of a helper of the host for the profile; <see langword="null"/> for any other name.</summary>
  private static string? HostSource(string name, System.Func<string, bool> native) => name switch {
    "$hostArgs" => Lines("function $hostArgs() {", "  return process.argv.slice(2);", "}"),
    "$hostWrite" => Lines("function $hostWrite(stream, text) {", "  if (text != null) stream.write(text);", "}"),
    // The write of standard streams of a byte per character (#3977): a character above 255 is the IoError of a latin-1 file.
    "$hostWriteBytes" => Lines("function $hostWriteBytes(stream, text) {", "  if (text != null) stream.write($fileEncode({ encoding: 2 }, text));", "}"),
    "$hostEnv" => Lines(
      "function $hostEnv(name) {",
      "  var value = name == null ? void 0 : process.env[name];",
      "  return value === void 0 ? null : value;",
      "}"),
    "$hostPlatform" => Lines(
      "function $hostPlatform() {",
      "  switch (process.platform) {",
      "    case \"linux\":",
      "      return \"linux\";",
      "    case \"win32\":",
      "      return \"windows\";",
      "    case \"darwin\":",
      "      return \"darwin\";",
      "    default:",
      "      return \"other\";",
      "  }",
      "}"),
    // node gives the script it runs as a full path; a program read from standard input or -e has none.
    "$hostProgram" => Lines("function $hostProgram() {", "  return process.argv.length > 1 ? process.argv[1] : \"\";", "}"),
    // The secure random bytes of node's crypto (#2687), as a Uint8Array where the profile has one; a negative count throws a RangeError.
    "$hostSecure" => Lines(
      "function $hostSecure(count) {",
      "  var bytes = process.getBuiltinModule(\"crypto\").randomBytes(count);",
      native("Uint8Array") ? "  return new Uint8Array(bytes);" : "  return Array.prototype.slice.call(bytes);",
      "}"),
    // 0 for no entry, 1 for a file, 2 for a directory.
    "$fileKind" => """
      function $fileKind(path) {
        try {
          return process.getBuiltinModule("fs").statSync(path).isDirectory() ? 2 : 1;
        } catch (error) {
          return 0;
        }
      }
      """,
    "$fileCheck" => $$"""
      function $fileCheck(path) {
        for (@let index = 1; index < path.length; ++index) {
          if ((path[index] === "/" || path[index] === "\\") && $fileKind(path.substring(0, index)) === 1) throw new IoError("Not a directory", {{(int)IrIoErrorKind.NotADirectory}}, path);
        }
        if ($fileKind(path) === 2) throw new IoError("Is a directory", {{(int)IrIoErrorKind.IsADirectory}}, path);
      }
      """,
    // The kinds are the numbers of IrIoErrorKind, taken from it so that an appended kind cannot shift them.
    "$fileError" => $$"""
      function $fileError(error, path) {
        @const code = error.code;
        @const kind = code === "ENOENT" ? {{(int)IrIoErrorKind.NotFound}} : code === "EACCES" || code === "EPERM" ? {{(int)IrIoErrorKind.PermissionDenied}} : code === "EEXIST" ? {{(int)IrIoErrorKind.AlreadyExists}} : code === "EISDIR" ? {{(int)IrIoErrorKind.IsADirectory}} : code === "ENOTDIR" ? {{(int)IrIoErrorKind.NotADirectory}} : code === "ENOTEMPTY" ? {{(int)IrIoErrorKind.DirectoryNotEmpty}} : {{(int)IrIoErrorKind.Other}};
        return new IoError(error.message, kind, path);
      }
      """,
    "$fileOpen" => """
      function $fileOpen(path, mode, binary, encoding, newline) {
        @const fs = process.getBuiltinModule("fs");
        $fileCheck(path);
        @let fd;
        try {
          fd = fs.openSync(path, ["r", "w", "a", "wx"][mode]);
        } catch (error) {
          throw $fileError(error, path);
        }
        return { fd: fd, reading: mode === 0, binary: binary, encoding: encoding, newline: newline, closed: false, atStart: mode !== 2 || fs.fstatSync(fd).size === 0, text: null, bytes: null, position: 0 };
      }
      """,
    "$fileUsable" => """
      function $fileUsable(file, writing) {
        if (file.closed) throw new InvalidOperationError("file closed");
        if (writing === file.reading) throw new NotSupportedError("unsupported operation");
      }
      """,
    "$fileRest" => """
      function $fileRest(file) {
        @const fs = process.getBuiltinModule("fs");
        @const chunks = [];
        @const buffer = Buffer.alloc(65536);
        @let count;
        while ((count = fs.readSync(file.fd, buffer, 0, buffer.length, null)) > 0) chunks.push(Buffer.from(buffer.subarray(0, count)));
        return Buffer.concat(chunks);
      }
      """,
    "$fileLone" => """
      function $fileLone(text) {
        for (@let index = 0; index < text.length; ++index) {
          @const unit = text.charCodeAt(index);
          if (unit >= 0xD800 && unit <= 0xDBFF && index + 1 < text.length && (text.charCodeAt(index + 1) & 0xFC00) === 0xDC00) ++index;
          else if (unit >= 0xD800 && unit <= 0xDFFF) return true;
        }
        return false;
      }
      """,
    "$fileDecode" => $$"""
      function $fileDecode(encoding, bytes) {
        if (encoding === 2 || encoding === 3) {
          for (@let index = 0; encoding === 3 && index < bytes.length; ++index) {
            if (bytes[index] >= 128) throw new IoError("'ascii' codec can't decode byte in position " + index, {{(int)IrIoErrorKind.InvalidData}}, null);
          }
          return bytes.toString("latin1");
        }
        if (encoding === 4) {
          if (bytes.length % 2 !== 0) throw new IoError("'utf-16' codec can't decode the last byte: truncated data", {{(int)IrIoErrorKind.InvalidData}}, null);
          if (bytes.length === 0) return "";
          @const big = bytes[0] === 0xFE && bytes[1] === 0xFF;
          if (!big && !(bytes[0] === 0xFF && bytes[1] === 0xFE)) throw new IoError("'utf-16' codec can't decode bytes in position 0-1: Stream does not start with BOM", {{(int)IrIoErrorKind.InvalidData}}, null);
          @const body = Buffer.from(bytes.subarray(2));
          @const text = (big ? body.swap16() : body).toString("utf16le");
          if ($fileLone(text)) throw new IoError("'utf-16' codec can't decode: illegal encoding", {{(int)IrIoErrorKind.InvalidData}}, null);
          return text;
        }
        try {
          return new TextDecoder("utf-8", { fatal: true, ignoreBOM: encoding === 0 }).decode(bytes);
        } catch (error) {
          throw new IoError(error.message, {{(int)IrIoErrorKind.InvalidData}}, null);
        }
      }
      """,
    "$fileEncode" => $$"""
      function $fileEncode(file, text) {
        if (file.encoding === 2 || file.encoding === 3) {
          for (@let index = 0; index < text.length; ++index) {
            if (text.charCodeAt(index) > (file.encoding === 2 ? 255 : 127)) throw new IoError("codec can't encode character in position " + index, {{(int)IrIoErrorKind.InvalidData}}, null);
          }
          return Buffer.from(text, "latin1");
        }
        if ($fileLone(text)) throw new IoError("codec can't encode a surrogate", {{(int)IrIoErrorKind.InvalidData}}, null);
        @const mark = !file.atStart || file.encoding === 0 ? [] : file.encoding === 1 ? [0xEF, 0xBB, 0xBF] : [0xFF, 0xFE];
        return Buffer.concat([Buffer.from(mark), Buffer.from(text, file.encoding === 4 ? "utf16le" : "utf8")]);
      }
      """,
    "$fileRead" => Lines(
      "function $fileRead(file, line) {",
      "  $fileUsable(file, false);",
      "  if (file.binary) {",
      "    if (file.bytes === null) file.bytes = $fileRest(file);",
      "    @let end = file.position;",
      "    while (end < file.bytes.length && (!line || end === file.position || file.bytes[end - 1] !== 10)) ++end;",
      "    @const read = file.bytes.subarray(file.position, end);",
      "    file.position = end;",
      native("Uint8Array") ? "    return new Uint8Array(read);" : "    return Array.prototype.slice.call(read);",
      "  }",
      "  if (file.text === null) {",
      "    file.text = $fileDecode(file.encoding, $fileRest(file));",
      "    if (file.newline === 0) file.text = file.text.split(\"\\u000D\\n\").join(\"\\n\").split(\"\\u000D\").join(\"\\n\");",
      "  }",
      "  @let stop = file.position;",
      "  while (stop < file.text.length && line) {",
      "    @const unit = file.text[stop++];",
      "    if (unit === \"\\n\" && file.newline <= 2) break;",
      "    if (unit === \"\\u000D\" && (file.newline === 1 || file.newline === 4)) {",
      "      if (file.newline === 1 && file.text[stop] === \"\\n\") ++stop;",
      "      break;",
      "    }",
      "    if (unit === \"\\u000D\" && file.newline === 3 && file.text[stop] === \"\\n\") {",
      "      ++stop;",
      "      break;",
      "    }",
      "  }",
      "  if (!line) stop = file.text.length;",
      "  @const text = file.text.substring(file.position, stop);",
      "  file.position = stop;",
      "  return text;",
      "}"),
    "$fileWrite" => """
      function $fileWrite(file, value) {
        $fileUsable(file, true);
        @let bytes;
        if (file.binary) {
          bytes = Buffer.from(value);
        } else {
          @const separator = file.newline === 0 ? process.getBuiltinModule("os").EOL : file.newline === 3 ? "\u000D\n" : file.newline === 4 ? "\u000D" : "\n";
          bytes = $fileEncode(file, value.split("\n").join(separator));
          file.atStart = false;
        }
        process.getBuiltinModule("fs").writeSync(file.fd, bytes);
      }
      """,
    "$fileClose" => """
      function $fileClose(file) {
        if (!file.closed) process.getBuiltinModule("fs").closeSync(file.fd);
        file.closed = true;
      }
      """,
    "$fileExists" => Lines("function $fileExists(path) {", "  return $fileKind(path) !== 0;", "}"),
    "$fileRemove" => $$"""
      function $fileRemove(path) {
        $fileCheck(path);
        if ($fileKind(path) === 0) throw new IoError("No such file or directory", {{(int)IrIoErrorKind.NotFound}}, path);
        try {
          process.getBuiltinModule("fs").unlinkSync(path);
        } catch (error) {
          throw $fileError(error, path);
        }
      }
      """,
    // Standard input (#1844), read whole at once as a pipe gives it: node reports the end of a pipe on
    // Windows as the error EOF, and a descriptor that would block as EAGAIN.
    "$fileInput" => InputSource("$fileInput", IrTextEncoding.Utf8),
    // Standard input of a byte per character (#3977).
    "$fileInputBytes" => InputSource("$fileInputBytes", IrTextEncoding.Latin1),
    // The clock (#2068) in every host: nanoseconds as a BigInt, or below ECMAScript 2020 as the pair of
    // halves (hi and lo unsigned), made exactly from JavaScript's milliseconds.
    "$clockNumber" => native("BigInt")
      ? Lines("function $clockNumber(value) {", "  return Number(value);", "}")
      : Lines("function $clockNumber(value) {", "  return (value.hi >= 2147483648 ? value.hi - 4294967296 : value.hi) * 4294967296 + value.lo;", "}"),
    // The whole milliseconds of an instant, rounded down exactly: a BigInt divides as an integer, and
    // the halves take 2^32 apart as 4294 * 10^6 + 967296 so that no sum passes 2^53.
    "$clockMs" => native("BigInt")
      ? Lines("function $clockMs(instant) {", "  @const ms = instant / 1000000n;", "  return Number(ms * 1000000n > instant ? ms - 1n : ms);", "}")
      : Lines(
        "function $clockMs(instant) {",
        "  @const hi = instant.hi >= 2147483648 ? instant.hi - 4294967296 : instant.hi;",
        "  return hi * 4294 + Math.floor((hi * 967296 + instant.lo) / 1000000);",
        "}"),
    "$clockHalves" => """
      function $clockHalves(value) {
        @const hi = Math.floor(value / 4294967296);
        return { hi: hi < 0 ? hi + 4294967296 : hi, lo: value - hi * 4294967296 };
      }
      """,
    // Date.now() * 1e6 passes 2^53: the halves take the milliseconds apart in 16-bit pieces so that
    // every product and sum stays exact.
    "$clockWall" => native("BigInt")
      ? Lines("function $clockWall() {", "  return BigInt(Date.now()) * 1000000n;", "}")
      : """
        function $clockWall() {
          @const ms = Date.now();
          @const high = Math.floor(ms / 65536);
          @const scaled = high * 1000000;
          @const top = Math.floor(scaled / 65536);
          @const low = (scaled - top * 65536) * 65536 + (ms - high * 65536) * 1000000;
          @const carry = Math.floor(low / 4294967296);
          return { hi: top + carry, lo: low - carry * 4294967296 };
        }
        """,
    // The offset of the zone at an instant held to the range of a Date, in whole seconds east of UTC.
    "$clockOffset" => Lines(
      "function $clockOffset(instant) {",
      "  @const ms = Math.max(-8640000000000000, Math.min(8640000000000000, $clockMs(instant)));",
      "  @const seconds = Math.round(-new Date(ms).getTimezoneOffset() * 60);",
      native("BigInt") ? "  return BigInt(seconds);" : "  return $clockHalves(seconds);",
      "}"),
    // node's hrtime, else performance.now(), else Date.now(), never below the last reading.
    "$clockMono" => Lines(
      "function $clockMono() {",
      native("BigInt")
        ? "  @let now = typeof process !== \"undefined\" && process.hrtime && process.hrtime.bigint ? process.hrtime.bigint() : BigInt(Math.round((typeof performance !== \"undefined\" ? performance.now() : Date.now()) * 1000000));"
        : "  @let now = Math.round((typeof performance !== \"undefined\" ? performance.now() : Date.now()) * 1000000);",
      "  if ($clockMono.last !== void 0 && now < $clockMono.last) now = $clockMono.last;",
      "  $clockMono.last = now;",
      native("BigInt") ? "  return now;" : "  return $clockHalves(now);",
      "}"),
    // Atomics.wait where the thread may block (node, a worker); a busy wait on Date.now() otherwise and
    // for what Atomics.wait leaves, so that the sleep lasts at least its length.
    "$clockSleep" => Lines([
      "function $clockSleep(nanoseconds) {",
      "  @const ms = $clockNumber(nanoseconds) / 1000000;",
      "  if (!(ms > 0)) return;",
      "  @const end = Date.now() + ms + 1;",
      .. native("Atomics.wait") ? [
        "  if (typeof SharedArrayBuffer === \"function\" && typeof Atomics === \"object\") {",
        "    try {",
        "      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);",
        "    } catch (error) {",
        "    }",
        "  }"
      ] : (string[])[],
      "  while (Date.now() < end) {",
      "  }",
      "}"]),
    // A directory of the path is a file, or the path names no directory (#1942).
    "$dirOf" => $$"""
      function $dirOf(path) {
        for (@let index = 1; index < path.length; ++index) {
          if ((path[index] === "/" || path[index] === "\\") && $fileKind(path.substring(0, index)) === 1) throw new IoError("Not a directory", {{(int)IrIoErrorKind.NotADirectory}}, path);
        }
        @const kind = $fileKind(path);
        if (kind === 1) throw new IoError("Not a directory", {{(int)IrIoErrorKind.NotADirectory}}, path);
        if (kind === 0) throw new IoError("No such file or directory", {{(int)IrIoErrorKind.NotFound}}, path);
      }
      """,
    // Windows gives ENOENT where a prefix of the path is a file; the IR's kind is NotADirectory on every host.
    "$dirMake" => $$"""
      function $dirMake(path) {
        for (@let index = 1; index < path.length; ++index) {
          if ((path[index] === "/" || path[index] === "\\") && $fileKind(path.substring(0, index)) === 1) throw new IoError("Not a directory", {{(int)IrIoErrorKind.NotADirectory}}, path);
        }
        try {
          process.getBuiltinModule("fs").mkdirSync(path);
        } catch (error) {
          throw $fileError(error, path);
        }
      }
      """,
    "$dirRemove" => """
      function $dirRemove(path) {
        $dirOf(path);
        try {
          process.getBuiltinModule("fs").rmdirSync(path);
        } catch (error) {
          throw $fileError(error, path);
        }
      }
      """,
    "$dirList" => """
      function $dirList(path) {
        $dirOf(path);
        try {
          return process.getBuiltinModule("fs").readdirSync(path).sort();
        } catch (error) {
          throw $fileError(error, path);
        }
      }
      """,
    "$fileSize" => """
      function $fileSize(path) {
        $fileCheck(path);
        try {
          return process.getBuiltinModule("fs").statSync(path).size;
        } catch (error) {
          throw $fileError(error, path);
        }
      }
      """,
    _ => null
  };

}
