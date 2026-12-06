// SPDX-License-Identifier: MIT
using System.Collections.Generic;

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
    "$hostArgs", "$hostWrite", "$hostEnv", "$hostPlatform", "$hostProgram",
    "$fileKind", "$fileCheck", "$fileError", "$fileOpen", "$fileUsable", "$fileRest", "$fileLone", "$fileDecode", "$fileEncode",
    "$fileRead", "$fileWrite", "$fileClose", "$fileExists", "$fileRemove", "$fileInput"
  ];

  /// <summary>The text of a helper of the host for the profile; <see langword="null"/> for any other name.</summary>
  private static string? HostSource(string name, System.Func<string, bool> native) => name switch {
    "$hostArgs" => Lines("function $hostArgs() {", "  return process.argv.slice(2);", "}"),
    "$hostWrite" => Lines("function $hostWrite(stream, text) {", "  if (text != null) stream.write(text);", "}"),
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
    "$fileCheck" => """
      function $fileCheck(path) {
        for (@let index = 1; index < path.length; ++index) {
          if ((path[index] === "/" || path[index] === "\\") && $fileKind(path.substring(0, index)) === 1) throw new IoError("Not a directory", 5, path);
        }
        if ($fileKind(path) === 2) throw new IoError("Is a directory", 4, path);
      }
      """,
    "$fileError" => """
      function $fileError(error, path) {
        @const code = error.code;
        @const kind = code === "ENOENT" ? 1 : code === "EACCES" || code === "EPERM" ? 2 : code === "EEXIST" ? 3 : code === "EISDIR" ? 4 : code === "ENOTDIR" ? 5 : 0;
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
    "$fileDecode" => """
      function $fileDecode(encoding, bytes) {
        if (encoding === 2 || encoding === 3) {
          for (@let index = 0; encoding === 3 && index < bytes.length; ++index) {
            if (bytes[index] >= 128) throw new IoError("'ascii' codec can't decode byte in position " + index, 6, null);
          }
          return bytes.toString("latin1");
        }
        if (encoding === 4) {
          if (bytes.length % 2 !== 0) throw new IoError("'utf-16' codec can't decode the last byte: truncated data", 6, null);
          if (bytes.length === 0) return "";
          @const big = bytes[0] === 0xFE && bytes[1] === 0xFF;
          if (!big && !(bytes[0] === 0xFF && bytes[1] === 0xFE)) throw new IoError("'utf-16' codec can't decode bytes in position 0-1: Stream does not start with BOM", 6, null);
          @const body = Buffer.from(bytes.subarray(2));
          @const text = (big ? body.swap16() : body).toString("utf16le");
          if ($fileLone(text)) throw new IoError("'utf-16' codec can't decode: illegal encoding", 6, null);
          return text;
        }
        try {
          return new TextDecoder("utf-8", { fatal: true, ignoreBOM: encoding === 0 }).decode(bytes);
        } catch (error) {
          throw new IoError(error.message, 6, null);
        }
      }
      """,
    "$fileEncode" => """
      function $fileEncode(file, text) {
        if (file.encoding === 2 || file.encoding === 3) {
          for (@let index = 0; index < text.length; ++index) {
            if (text.charCodeAt(index) > (file.encoding === 2 ? 255 : 127)) throw new IoError("codec can't encode character in position " + index, 6, null);
          }
          return Buffer.from(text, "latin1");
        }
        if ($fileLone(text)) throw new IoError("codec can't encode a surrogate", 6, null);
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
    "$fileRemove" => """
      function $fileRemove(path) {
        $fileCheck(path);
        if ($fileKind(path) === 0) throw new IoError("No such file or directory", 1, path);
        try {
          process.getBuiltinModule("fs").unlinkSync(path);
        } catch (error) {
          throw $fileError(error, path);
        }
      }
      """,
    // Standard input (#1844), read whole at once as a pipe gives it: node reports the end of a pipe on
    // Windows as the error EOF, and a descriptor that would block as EAGAIN.
    "$fileInput" => """
      function $fileInput() {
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
        return { fd: 0, reading: true, binary: false, encoding: 0, newline: 1, closed: false, atStart: true, text: $fileDecode(0, Buffer.concat(chunks)), bytes: null, position: 0 };
      }
      """,
    _ => null
  };

}
