# Streams

A codec written against a stream needs none of its input in memory at once: a Brotli window of 16 MiB does
not fit a C64, a callback pair or a device channel does. The IR has the minimal sequential contract a C#
`Stream`, Rust's `Read` and `Write`, a C callback pair or a Perl file handle share - partial reads, the end
of the data, optional seeking - with what a stream can do stated in its type (#378).
Related: [repository README](../../README.md) · [views](views.md) · [pointers](pointers.md) ·
[sequences](sequences.md).

## The type

`stream<T, caps>` (`IrType.Stream`, kind `IrTypeKind.Stream`) is a stream of values of the number type `T`,
`u8` for a byte stream, whose capabilities (`IrStreamCapabilities`) are a set of four letters:

| Letter | Capability | Needed by |
| --- | --- | --- |
| `r` | `Read` | `StreamRead`, `StreamReadExact` |
| `w` | `Write` | `StreamWrite` |
| `s` | `Seek` | `StreamSeek`, `StreamPos` |
| `l` | `Length` | `StreamLen` |

`StreamFlush`, `StreamClose`, `StreamOver` and `StreamRestrict` need none (`IrStreams.Requires`). The
capabilities are part of the type's identity: `stream<u8, rs>` and `stream<u8, r>` are two types, and
`StreamRestrict` turns a stream into the type of a subset of its capabilities. A stream is a reference that
is never `null`.

## The operations

Each is an operation of the IR (`IrIntrinsicOp`), listed in `IrStreams.Operations`:

- `StreamOver(view)` makes a stream over the elements of a view from its first on: over a `span<T>` it can
  have every capability, `rwsl`, and a write changes the view's elements; over a `readonly span<T>` all but
  `w`. Its length is the view's and stays so: the view cannot grow.
- `StreamRead(s, dst) → i64` reads at most as many values as the `span<T>` `dst` has into it and gives how
  many. It gives 0 only at the end of the data or for an empty `dst`, which consumes nothing; while data
  remains it may give fewer than asked, so a caller loops.
- `StreamReadExact(s, dst)` loops over short reads until `dst` is full and traps with `InvalidOperation`
  when the data ends first, keeping what it read.
- `StreamWrite(s, src)` writes every value of a `span<T>` or `readonly span<T>`, or traps having written
  none.
- `StreamSeek(s, i64)`, `StreamPos(s) → u64` and `StreamLen(s) → u64` set and read the position and read the
  length, counted in values.
- `StreamFlush(s)` hands on what was written; `StreamClose(s)` closes the stream. Any operation after a
  close traps with `InvalidOperation`; closing again does nothing, as disposing a .NET stream again does.

The operations on one stream are totally ordered. An operation on a stream is never free of effects
(`IrPurity`), and a function that uses one is the worst case of the effect summary (`IrEffects`), as a
cursor is: the stream's state, and for a stream over a view its elements, lie outside what the analysis
tells apart.

## The verifier

- `PLY0170`: an operation needs a capability the stream's type lacks, one diagnostic per letter:
  "'StreamSeek' needs capability 's', stream type is stream<u8, r>". The same code refuses a `StreamRestrict`
  to a capability its stream lacks and a `StreamOver` that states `w` over a read-only view.
- `PLY0171`: an operation moves values of another type than the stream's, "'StreamRead' transfers u16
  elements through a stream of u8"; so does a `StreamOver` of a view of another type and a `StreamRestrict`
  that changes it.
- `PLY4024`: a stream over or into a volatile view, whose accesses are single (#146).
- A call of another shape - a destination that is no writable view, a position that is no `i64`, a result of
  another type - is ill-typed IR (`PLY0100`).

## The interpreter

A stream is an `IrStreamModel`; a host passes one as the argument of a parameter of a stream type whose
capabilities it has, and a returned stream is its model. Models carry values as the interpreter does: an
integer as a `long`, `f32` as a `float`, `f64` as a `double`, every bit kept.

- `MemoryStreamModel` reads and writes a fixed run of values as `System.IO.MemoryStream` over an array that
  cannot grow does; `StreamOver` makes one over its view. A write that would reach past the end traps with
  `IndexOutOfRange` having written nothing (`MemoryStream` throws `NotSupportedException`). A position past
  the end may be set on a writable stream, where the next read gives 0; on a read-only stream it traps with
  `ArgumentOutOfRange`, as a negative position does on either.
- `ChunkedStreamModel(inner, chunk)` reads at most `chunk` values at a time from another stream, as a pipe or
  a socket does, to exercise short reads.

`Polypiler.Tests/IR/StreamTests.cs` holds the interpreter against `MemoryStream` and a wrapper of it that
reads at most k bytes at a time: random programs of reads, writes, seeks, positions, lengths and flushes,
and chunks of 1, 3, 8 and 9 over 8 bytes. It also checks every cell of the capability × operation matrix
against `IrStreams.Requires`; the matrix lives there and in this table rather than in a `spec/ir/` document,
which has no schema for it.

## Module format and backends

A stream type is written as its kind, its element type and its capabilities; a module without streams is
unchanged.

The C# backend writes a byte stream, `stream<u8, …>` of any capabilities, as `System.IO.Stream` on every
profile (#2745): `StreamRead` is `Stream.Read`, `StreamWrite` `Stream.Write`, `StreamSeek` a store of
`Position`, `StreamPos` and `StreamLen` `Position` and `Length` as `ulong`, `StreamFlush` and `StreamClose`
`Flush` and `Close`, `StreamRestrict` the stream itself. `StreamReadExact` is a helper that loops over
short reads and throws `InvalidOperationException` when the data ends first. A view is a span where the
profile has spans and an `ArraySegment<byte>` where it has none, with helpers for the segment forms. The
streams it reaches are the host's: `HostStreamOpen(path)` opens a file for reading as a
`stream<u8, rsl>`, `HostStreamCreate(path)` creates or truncates one for writing as a `stream<u8, w>`
([ADR 0010](../adr/0010-ir-host-layer.md)). It still refuses a stream of another element type and
`StreamOver`, which no frontend makes yet, naming the function.

The Go backend writes a byte stream as the interface of `io` its capabilities name, `io.Reader`, `io.Writer`,
`io.ReadSeeker`, and each operation as a helper (#4594,
[Go backend](../architecture/GO-BACKEND.md#streams)); it refuses the same two. Every other backend refuses a
function that uses a stream, naming it: none has a target form yet (Rust `Read`/`Write`, a callback pair in
C, a file handle in Perl), which the backends' runtime mapping adds.

## Streams of a C# source

The C# frontend does not use the type: only the C# and the Go backend have a form for it, and a codec has to run in
every target. A source that names `Stream`, or does more with a `MemoryStream` than collect output in it
([collections](collections.md)), is imported with both as classes of the module (#3950): one array of
bytes, a length and a position, declared in C# in `Streams/StreamClasses.cs` and lowered like any class of
the source, without a virtual member. The members are

- `new MemoryStream()`, `(int capacity)`, `(byte[])`, `(byte[], bool writable)`: an array is the stream's
  own, which does not grow;
- `ReadByte`, `Read` and `ReadExactly` of a span and of a part of an array, `ReadAtLeast`, `WriteByte`,
  `Write` of a span and of a part of an array;
- `Position`, `Length`, `Seek`, `SetLength`, `CopyTo`, `WriteTo`, `ToArray`, `CanRead`, `CanSeek`,
  `CanWrite`; `Flush`, `Close`, `Dispose` and the end of a `using`, which are nothing.

The module holds those its source uses, and always `MemoryStream()`, `Write` of a span, `Position` and
`ToArray`, with which a caller makes a stream, fills it and takes its bytes. A capacity is checked and not
kept: many targets tell constructors apart by their number of parameters. The caveat `cs-memory-stream` says that every stream
is one in memory, that a closed one goes on working, and that `NotSupportedException` stands for .NET's
`IOException` (a seek in front of the beginning, a stream too long). A source that uses anything else - a
class derived from `Stream`, an asynchronous member, a `BinaryReader`, a file - is refused with
`System.IO.Stream`.
