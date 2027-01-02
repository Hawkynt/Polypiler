# ADR 0010 — The IR host layer: the process and its files as intrinsics with a capability per target profile

Area: foundation

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-03 |
| Issue | [#1739](https://github.com/Hawkynt/Polypiler/issues/1739) (the process), [#1760](https://github.com/Hawkynt/Polypiler/issues/1760) (files), [#3977](https://github.com/Hawkynt/Polypiler/issues/3977) (standard streams of a byte per character) |
| Requirements | [PRD §3.2](../prd/01-product-and-targets.md#s3-2) ("idiomatic module/public API") |

## Question

The IR can write a line to standard output (`IrWriteLine`) and nothing else of the world a program runs
in. It has no command-line arguments, standard error, exit status, environment, platform name or files.
Every frontend refuses what needs them:
- Python refuses `import sys` (the first refusal in 50 of the 160 refused files of CPython 3.14's
  `Lib/*.py`), `open()` and `with open(…)` (95 of the items of the 65 files that use `with`), and
  `except OSError` (55 files).
- Perl refuses `@ARGV`, `%ENV`, `STDERR`, `exit`, `open` and `$!`.
- Batch returns its exit status as the script's result.

How does the IR express the host, how does a backend that has no host say so, and how do the errors of
the host reach each language's own exceptions?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Library calls per frontend | each frontend maps `sys.argv`, `open` … onto calls of a helper module per target | Every frontend writes every backend's form again; the IR cannot interpret, verify or optimise the calls; a target without a host fails only when the output is compiled. |
| B. Intrinsics in the IR, a capability per target profile | the IR has host operations as nodes; the interpreter runs them against a host the caller supplies; each backend profile states which host it has, and a profile without one refuses at the node | One form for every frontend and backend; interpretable and testable with a fixed host; a refusal is located and names the profile. |
| C. A virtual host in every target | the output carries its own argument list and in-memory file system | Works in a browser, but is not what a user of a command-line tool wants, and is a large runtime to write and keep correct per target. |

## Decision

**B.**

1. **Intrinsics.** The IR gains host operations (`Polypiler.Core.IR/Host`). As `IrAsync` and `IrCollection` do,
   they are one node, `IrHost`, with an operation and its operands; a write and the exit stand in an
   expression statement:
   - The process (#1739):
     - `HostArguments`: the command-line arguments after the program, a `list<string>`.
     - `HostWrite(stream, text)`: writes text without a line terminator to standard output or standard
       error. `IrWriteLine` stays as it is.
     - `HostExit(status)`: ends the process with an `i32` status; it never completes.
     - `HostEnvironment(name)`: an environment variable as a string, null when it is not set (the IR has
       no optional of a reference type).
     - `HostPlatform`: the platform as a string of a fixed set: `linux`, `windows`, `darwin`, `other`.
   - Files (#1760):
     - `HostOpen(path, mode, encoding, newline)`: a value of a new opaque type `host_file`. The mode
       is read, write, append or exclusive creation, in text or in binary.
     - `HostRead(file)`: all of the rest, a string or bytes.
     - `HostReadLine(file)`: a line with its terminator; empty at the end.
     - `HostWrite(file, value)`: a string or bytes.
     - `HostClose(file)`.
     - `HostExists(path)` and `HostRemove(path)`.
   - Standard input (#1844):
     - `HostInput`: standard input as a `host_file` of text, read as UTF-8 with its line ends
       untranslated. `HostReadLine`, `HostRead` and `HostClose` apply to it. In C# it is
       `Console.OpenStandardInput`, on node file descriptor 0, read whole at the first read.
   - The program (#1874):
     - `HostProgram`: the full path of the program that runs, a string, an operation of the process. In
       C# it is `Path.GetFullPath(Environment.GetCommandLineArgs()[0])`, on node `process.argv[1]`.
   - The clock (#2067), one set for every frontend (Python's `time`, VBScript's `Timer` and `Now`):
     - `HostWallClock`: an `i64` count of nanoseconds since 1970-01-01T00:00Z. Nanoseconds rather than
       `f64` seconds, which resolve only about 0.24 µs near the present and would make Python's
       `time_ns` wrong by construction; a frontend that wants seconds divides.
     - `HostLocalOffset(instant)`: the whole seconds east of UTC that the host's zone has at an `i64`
       instant of `HostWallClock`, daylight saving included. It takes the instant: local time is
       `w + HostLocalOffset(w) * 1e9` of one reading `w`, which cannot straddle a change of the offset
       as two readings, the instant and the offset now, could.
     - `HostMonotonicClock`: an `i64` count of nanoseconds from an origin of the host's choosing that
       never decreases.
     - `HostSleep(nanoseconds)`: waits at least that long; a count below zero waits for none.
     - `HostLocalIsDst(instant)` and `HostLocalAbbreviation(instant)` (#2077): the `bool` DST flag and
       the string abbreviation of the type of the host's zone in force at an `i64` instant, as the
       zone file records them. Offsets cannot tell the flag: Europe/Dublin keeps daylight time in
       winter at the lower offset. Like every host operation each returns a scalar. Under ADR 0012
       they read the `Environment`, as the offset does. JavaScript refuses them: neither `Date` nor
       `Intl` gives the zone file's flag.

     Each reads the clock, so no pass merges, hoists or folds one. Under ADR 0012 the three reads are a
     `Read` of the `Clock` resource and the sleep a `ReadWrite`. The fixed host gives a wall clock, a
     monotonic clock and a zone as a list of transitions, and a sleep advances both clocks. C# has the
     row `host clock` in every profile; JavaScript has the clock on every host and level, a sleep by
     `Atomics.wait` where the thread may block and a busy wait elsewhere (#2068).
   - Directories (#1942):
     - `HostMakeDirectory(path)`: the parent must exist.
     - `HostRemoveDirectory(path)`: the directory must be empty.
     - `HostList(path)`: the names of the entries, files and directories alike, as a `list<string>` in
       ordinal order.
     - `HostSize(path)`: the length of a file in bytes, an `f64`, exact up to 2^53. A directory is
       `IsADirectory`.
   - The status of a path (#2720), for Java's `java.io.File`:
     - `HostIsDirectory(path)`: a `bool`, whether a directory is there; false for a file and for nothing.
     - `HostModified(path)`: the time of the last write of a file or a directory, an `i64` count of
       nanoseconds since 1970-01-01T00:00Z as `HostWallClock` counts; nothing there is `NotFound`.
     - `HostRename(from, to)`: moves a file or a directory as POSIX's `rename` does: a file replaces a
       file, a directory replaces an empty directory; a directory onto a file is `NotADirectory`, onto a
       directory with entries `DirectoryNotEmpty`, a file onto a directory `IsADirectory`.
     - `HostWorkingDirectory`: the process's working directory, a string, against which a relative path
       is made absolute. The fixed host's is `/fixed`, and its paths under it are its relative ones.

     In C# they are `Directory.Exists`, `File.GetLastWriteTimeUtc` or `Directory.GetLastWriteTimeUtc`,
     `File.Move` or `Directory.Move` and `Directory.GetCurrentDirectory`, on every profile with the row
     `host files`. JavaScript refuses each once: "host operation '<name>' is not written by the
     JavaScript backend: the status of a path (#2720)".
   - Files as streams (#2745), for Java's `FileInputStream` and `FileOutputStream`:
     - `HostStreamOpen(path)`: opens a file for reading as a [stream](../reference/streams.md)
       `stream<u8, rsl>`, which reads, seeks and knows its length; a missing file is `NotFound`, a
       directory `IsADirectory`.
     - `HostStreamCreate(path)`: creates or truncates a file for writing as a `stream<u8, w>`.

     The stream's operations are the IR's own; `StreamClose` closes the file. In C# they are a
     `FileStream` opened as `HostOpen` opens one, with its failures mapped the same way, on every profile
     with the row `host files`. Every other backend refuses them with the streams they return.
   - Digests (#2993), for Java's `java.security.MessageDigest`:
     - `HostDigestNew(algorithm)`: a new digest, an object of the opaque class `Digest`, of a constant
       name among `MD5` (RFC 1321) and `SHA-1`, `SHA-256`, `SHA-384`, `SHA-512` (FIPS 180-4); the
       verifier refuses any other name and a name that is no constant.
     - `HostDigestUpdate(digest, bytes, offset, length)`: the bytes of a range of a `u8[]` hashed; a
       range outside the array traps with `IndexOutOfRange`.
     - `HostDigestFinish(digest)`: the hash of what was hashed since the digest was made or last
       finished, a new `u8[]`, and the digest reset.

     They need no host: the interpreter hashes with .NET's `IncrementalHash`, and so does C# from
     .NET Framework 4.8 and .NET Standard 2.0 on (the row `IncrementalHash`); net2.0, net3.5 and net4.6
     refuse each: "host operation '<name>' cannot be expressed in profile '<profile>': it has no
     digest". Go writes them as the `hash.Hash` of its library on every profile (#4865). Every other
     backend refuses a module that hashes, naming each function that does.

   The verifier checks their operand types. The interpreter runs them against an `IIrHost` the caller
   supplies. The tests give it a fixed host: fixed arguments, environment, platform and clock, and an
   in-memory directory. The interpreter has no default host: an interpreted module that reaches a host
   operation without one fails with a stable message.

2. **A capability row per target profile.** Each backend's capability table gains two rows, `host
   process` and `host files`, as `target-profiles` states the other features of a profile.
   - **C#** has both on every profile, .NET Framework 2.0 to .NET 10: `Environment`, `Console.Error`,
     `System.IO`. The encodings are written out where a profile lacks a shorthand: `new UTF8Encoding(false)`.
   - **JavaScript** gains a host axis, `--js-host node|browser`. Its default is `node` for `esm` and
     `cjs` and `browser` for `iife`.
     - On `node` it has both: `process.argv.slice(2)`, `process.stderr.write`, `process.exitCode` with
       `process.exit`, `process.env`, `process.platform`, and `node:fs` synchronous calls. An
       `IrWriteLine` there is its text and then `\n`, each written to `process.stdout` as
       `WriteOutput` writes it (#1900).
     - On `browser` it has neither, and there is no virtual file system.
   - **JVM bytecode** has the process, the clock and random numbers on every profile (#2937), and neither
     the files nor `HostArguments`, `HostProgram`, `HostLocalIsDst` and `HostLocalAbbreviation`:
     - `System.out` and `System.err`, `System.exit`, `System.getenv`, the property `os.name`, `Math.random`,
       `SecureRandom.nextBytes`, `Instant.now`, `System.nanoTime` and `TimeZone.getOffset`. A write or a
       variable name that may be null is checked first, since `print` writes "null" and `getenv` throws.
     - `HostSleep` is `Thread.sleep` of the milliseconds rounded up: its form with nanoseconds rounds to the
       nearest millisecond on Java 8, which would wake too early.
     - Each other operation is refused with `PLY3150`: "host operation '<name>' is not supported by the JVM
       backend".
   - **Go** has the process, the clock, the zone's type record and random numbers (#3059) and the files
     (#4583), also as streams (#4594), on every profile:
     - `os.Stdout`, `os.Stderr`, `os.Exit`, `os.Args`, `os.LookupEnv`, `os.Executable`, `runtime.GOOS`,
       `time.Now`, `time.Since`, `time.Sleep`, `Zone` and `IsDST` of a `time.Time`, `crypto/rand`, and
       `math/rand/v2` from Go 1.22 on; before, a random number is 53 bits of `crypto/rand`.
     - `os.OpenFile`, `os.ReadDir`, `os.Mkdir`, `os.Remove`, `os.Rename`, `os.Stat` and `os.Getwd` behind
       helpers that ask for what Go does not tell: a directory opened to read, removed as a file or in
       the way of a renaming.
     - a file as a stream is the `*os.File` as an `io.ReadSeeker` or an `io.Writer`.
   - **Every other backend** has neither until an issue fills its row. A profile without the
     capability refuses each host operation with the backend's own diagnostic for an operation it
     cannot express (its `InexpressibleDescriptor`): "host
     operation '<name>' cannot be expressed in profile '<profile>': it has no <process|file system>".
     The refusal is located at the source of the node through the source map, once per operation and
     file.

3. **Errors are host-neutral.** A host operation that fails raises the library exception class
   `IrExceptionClass.IoError`. Its fields are:
   - a `Kind` of `IrIoErrorKind`: `NotFound`, `PermissionDenied`, `AlreadyExists`, `IsADirectory`,
     `NotADirectory`, `InvalidData` (a byte that does not decode), `ValueTooLarge` (POSIX's
     `EOVERFLOW`), `InvalidArgument` (POSIX's `EINVAL`), `DirectoryNotEmpty` (#1942) and `Other`;
   - the `Path` it concerns, or none;
   - the platform's message.

   The backends map their errors onto it:
   - C#: `FileNotFoundException` and `DirectoryNotFoundException` are `NotFound`,
     `UnauthorizedAccessException` is `PermissionDenied`, and `IOException` is decided by its
     `HResult`.
   - node: `ENOENT`, `EACCES`/`EPERM`, `EEXIST`, `EISDIR`, `ENOTDIR`, `ENOTEMPTY`.
   - Go: `errors.Is` with `fs.ErrNotExist`, `fs.ErrPermission`, `fs.ErrExist` and the numbers of
     `syscall`; on Windows, which reports a file in the path as a missing one, the path is asked.

   Each language's semantics table maps the kind onto its own classes:
   - Python: `FileNotFoundError`, `PermissionError`, `FileExistsError`, `IsADirectoryError`,
     `NotADirectoryError`, `UnicodeDecodeError` and `OSError`, with `errno` and `strerror`.
   - Perl and VBScript later: `$!` and `die`; `Err.Number` 53, 70, 58, 75.

   The IR knows no language's names.

4. **Text is explicit.** `HostOpen` takes the encoding and the newline handling as parameters, following
   Python's `open()`. The encoding is one of `utf-8`, `utf-8-sig`, `latin-1`, `ascii` and `utf-16`, with
   `strict` errors. The default every frontend passes is `utf-8`, never the locale's code page: the rule
   of the VBScript locale fix. The newline handling follows `open(newline=…)`:
   - `universal`: on reading, `\r\n` and `\r` are read as `\n`; on writing, `\n` is written as the
     platform's separator;
   - `untranslated` (`''`);
   - `lf`, `crlf` and `cr`.

5. **No sandboxing** beyond what the target does: a translated program touches the files its source
   touches.

### Amendment: standard streams of a byte per character (#3977)

UTF-8 stays the encoding of standard output, standard error and standard input for every language. A
module may ask for another one, opt-in, as `IrModule.StandardStreams`:

- `utf-8`, the default, which a module that says nothing keeps; its bytes in the module format and
  its printed IR are those it always had.
- `latin-1`, a byte per character, for a source language whose strings are bytes. The PowerBASIC
  frontend sets it: `PRINT CHR$(201)` writes the byte `C9`, as the DOS program does, and `LINE INPUT`
  of the bytes `C9 CD` reads the characters 201 and 205.

The module format carries a module's encoding other than UTF-8 last (`0xF3`), and the printed IR
names it as `streams Latin1`.

A backend writes the streams in the encoding the module asks for, or refuses the module where it
writes standard output or standard error or reads standard input, with `PLY0104`, which names the
encoding and the backend; a module that uses no standard stream is written as it was. The C# backend
writes the streams of a byte per character itself: each character is the byte of its code, flushed
with every write, and a character above 255 is the `IoError` of invalid data; standard input is the
text file of `latin-1`. JavaScript does the same on node. Python, Perl, Go, Rust, the JVM and Visual
Basic .NET write the bytes through a helper that ends in an error of the language's own on a
character above 255: `UnicodeEncodeError`, `die`, a panic, a panic, `IllegalArgumentException` and
`EncoderFallbackException`. Of these only Go reads standard input, as a text file of `latin-1`; the
others refuse it as before. A C++ string holds a byte for each character already, so its streams are
written as they were; where the strings of the module are UTF-16 (#4078), a helper writes their
bytes and throws `std::runtime_error` above 255. The backends that write no standard stream
(PowerBASIC, Kotlin, VBScript, Batch, MSIL and ELF) refuse them.

The interpreter honours the encoding too (#3997): it hands the host the text with its bytes in the
module's encoding (`IIrHost.Write(stream, text, bytes)`, `FixedHost.OutputBytes`), raises the same
`IoError` on a character the encoding cannot hold, and reads standard input in it, so that it stays the
oracle of the compiled program byte for byte.

## Evidence

- The `with` survey of #1758 found the managers of the 65 files of `Lib/*.py` that use `with`: files
  and the OS 95 items, locks 78, code of the module 63, other libraries 25.
- 55 files catch `OSError` or one of its subclasses.
- `sys` is the first refusal of 50 files (#1740).
- .NET's `File`, `Environment` and `Console.Error` exist from .NET Framework 2.0 on.
- node's `fs.readFileSync`, `openSync` and `writeSync`, `process.argv`, `process.env` and
  `process.exitCode` are in every node release the JavaScript layer runs.

## Consequences

- #1739 implements item 1's process operations, item 2 for C# and node, and the interpreter's host.
  #1760 implements the files and item 3's error class. The frontends map their names after them:
  Python's `sys` (#1740), Python's `open()` and `except OSError` (#1761), Perl and Batch in issues of
  their own.
- A browser translation of a program that uses the host is refused, never silently half-translated.
- Locks and threads (`threading.Lock`, the 78 lock managers) are not part of the host layer.
- Standard input, signals, directories (listing and creating them) and sockets are later rows of the
  same table.
