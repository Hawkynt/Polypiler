using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR;

/// <summary>
/// A stream as the interpreter runs it (#378): the value of a <c>stream&lt;T, caps&gt;</c>. A host passes one
/// as the argument of a parameter of a stream type whose capabilities it has. The values it reads and writes
/// are those the interpreter carries: an integer as a <see cref="long"/>, <c>f32</c> as a <see cref="float"/>,
/// <c>f64</c> as a <see cref="double"/>. Once closed, every operation but another close traps with
/// <see cref="IrTrap.InvalidOperation"/>; an operation the stream does not support traps with
/// <see cref="IrTrap.UnsupportedOperation"/>.
/// </summary>
/// <param name="element">The type of the values, a number type.</param>
/// <param name="capabilities">What the stream supports.</param>
public abstract class IrStreamModel(IrType element, IrStreamCapabilities capabilities) {

  /// <summary>The type of the values.</summary>
  public IrType Element { get; } = element ?? throw new ArgumentNullException(nameof(element));

  /// <summary>What the stream supports.</summary>
  public IrStreamCapabilities Capabilities { get; } = capabilities;

  /// <summary>Whether the stream was closed.</summary>
  public bool IsClosed { get; private set; }

  /// <summary>Reads at most as many values as the buffer holds; an empty buffer reads none and consumes nothing.</summary>
  /// <param name="buffer">Where the values go, from its first element on.</param>
  /// <returns>How many were read: 0 only at the end of the data or for an empty buffer.</returns>
  public int Read(object[] buffer) {
    ArgumentNullException.ThrowIfNull(buffer);
    this.Open();
    return buffer.Length == 0 ? 0 : this.ReadCore(buffer);
  }

  /// <summary>Writes every value, or none.</summary>
  /// <param name="values">The values.</param>
  public void Write(IReadOnlyList<object> values) {
    ArgumentNullException.ThrowIfNull(values);
    this.Open();
    this.WriteCore(values);
  }

  /// <summary>Moves the position.</summary>
  /// <param name="position">The new position, in values from the start.</param>
  public void Seek(long position) {
    this.Open();
    this.SeekCore(position);
  }

  /// <summary>The position, in values from the start.</summary>
  public long Position {
    get {
      this.Open();
      return this.PositionCore;
    }
  }

  /// <summary>How many values the stream holds.</summary>
  public long Length {
    get {
      this.Open();
      return this.LengthCore;
    }
  }

  /// <summary>Hands what was written on.</summary>
  public void Flush() {
    this.Open();
    this.FlushCore();
  }

  /// <summary>Closes the stream; closing it again does nothing, as disposing a .NET stream again does.</summary>
  public void Close() {
    if (this.IsClosed)
      return;

    this.CloseCore();
    this.IsClosed = true;
  }

  /// <summary>Reads into a buffer of at least one element.</summary>
  /// <param name="buffer">Where the values go.</param>
  /// <returns>How many were read, 0 only at the end of the data.</returns>
  protected abstract int ReadCore(object[] buffer);

  /// <summary>Writes every value or none; unsupported unless overridden.</summary>
  /// <param name="values">The values.</param>
  protected virtual void WriteCore(IReadOnlyList<object> values) => throw new IrTrapException(IrTrap.UnsupportedOperation);

  /// <summary>Moves the position; unsupported unless overridden.</summary>
  /// <param name="position">The new position.</param>
  protected virtual void SeekCore(long position) => throw new IrTrapException(IrTrap.UnsupportedOperation);

  /// <summary>The position; unsupported unless overridden.</summary>
  protected virtual long PositionCore => throw new IrTrapException(IrTrap.UnsupportedOperation);

  /// <summary>The length; unsupported unless overridden.</summary>
  protected virtual long LengthCore => throw new IrTrapException(IrTrap.UnsupportedOperation);

  /// <summary>Hands what was written on; nothing unless overridden.</summary>
  protected virtual void FlushCore() { }

  /// <summary>Releases what the stream holds; nothing unless overridden.</summary>
  protected virtual void CloseCore() { }

  private void Open() {
    if (this.IsClosed)
      throw new IrTrapException(IrTrap.InvalidOperation);
  }

}

/// <summary>
/// A stream over a fixed run of values, as <c>System.IO.MemoryStream</c> over an array that cannot grow: it
/// reads the run from its position on, writes over it, and its length is that of the run. A write that would
/// reach past the end traps with <see cref="IrTrap.IndexOutOfRange"/> having written nothing; a position past
/// the end may be set on a writable stream, where the next read gives 0, and traps with
/// <see cref="IrTrap.ArgumentOutOfRange"/> on a read-only one, as does a negative position.
/// </summary>
public sealed class MemoryStreamModel : IrStreamModel {

  private readonly Func<int, object> _get;
  private readonly Action<int, object> _set;
  private readonly int _length;
  private long _position;

  /// <summary>A stream over the elements of an array of the host.</summary>
  /// <param name="backing">The array, whose elements are values of <paramref name="element"/>.</param>
  /// <param name="element">The type of the values, a number type.</param>
  /// <param name="writable">Whether the stream writes over the array, with every capability; otherwise it only reads, seeks and knows its length.</param>
  /// <exception cref="ArgumentException">The array does not hold values of the type.</exception>
  public MemoryStreamModel(Array backing, IrType element, bool writable)
    : this(IrInterpreter.ElementsOf(backing ?? throw new ArgumentNullException(nameof(backing)), element), element, writable) { }

  private MemoryStreamModel((Func<int, object> Get, Action<int, object> Set, int Length) elements, IrType element, bool writable)
    : this(elements.Get, elements.Set, elements.Length, element, writable) { }

  /// <summary>A stream over elements the interpreter reads and writes through two functions, as over a view.</summary>
  internal MemoryStreamModel(Func<int, object> get, Action<int, object> set, int length, IrType element, bool writable)
    : base(element, writable ? IrStreamCapabilities.All : IrStreamCapabilities.All & ~IrStreamCapabilities.Write)
    => (this._get, this._set, this._length) = (get, set, length);

  /// <inheritdoc/>
  protected override int ReadCore(object[] buffer) {
    var count = (int)Math.Clamp(this._length - this._position, 0, buffer.Length);
    for (var index = 0; index < count; ++index)
      buffer[index] = this._get((int)this._position + index);

    this._position += count;
    return count;
  }

  /// <inheritdoc/>
  protected override void WriteCore(IReadOnlyList<object> values) {
    if (!this.Capabilities.HasFlag(IrStreamCapabilities.Write))
      throw new IrTrapException(IrTrap.UnsupportedOperation);

    if (this._position + values.Count > this._length)
      throw new IrTrapException(IrTrap.IndexOutOfRange);

    for (var index = 0; index < values.Count; ++index)
      this._set((int)this._position + index, values[index]);

    this._position += values.Count;
  }

  /// <inheritdoc/>
  protected override void SeekCore(long position) {
    if (position < 0 || position > this._length && !this.Capabilities.HasFlag(IrStreamCapabilities.Write))
      throw new IrTrapException(IrTrap.ArgumentOutOfRange);

    this._position = position;
  }

  /// <inheritdoc/>
  protected override long PositionCore => this._position;

  /// <inheritdoc/>
  protected override long LengthCore => this._length;

}

/// <summary>
/// A stream that reads at most a number of values at a time from another, as a pipe or a socket does: a short
/// read that is not the end of the data. Everything else is the other stream's.
/// </summary>
public sealed class ChunkedStreamModel : IrStreamModel {

  private readonly IrStreamModel _inner;
  private readonly int _chunk;

  /// <summary>A stream that reads from another at most <paramref name="chunk"/> values at a time.</summary>
  /// <param name="inner">The stream read from.</param>
  /// <param name="chunk">The most values one read gives, at least 1.</param>
  /// <exception cref="ArgumentOutOfRangeException">The chunk is below 1.</exception>
  public ChunkedStreamModel(IrStreamModel inner, int chunk) : base(Inner(inner).Element, inner.Capabilities) {
    ArgumentOutOfRangeException.ThrowIfLessThan(chunk, 1);
    (this._inner, this._chunk) = (inner, chunk);
  }

  private static IrStreamModel Inner(IrStreamModel inner) => inner ?? throw new ArgumentNullException(nameof(inner));

  /// <inheritdoc/>
  protected override int ReadCore(object[] buffer) {
    if (buffer.Length <= this._chunk)
      return this._inner.Read(buffer);

    var part = new object[this._chunk];
    var count = this._inner.Read(part);
    Array.Copy(part, buffer, count);
    return count;
  }

  /// <inheritdoc/>
  protected override void WriteCore(IReadOnlyList<object> values) => this._inner.Write(values);

  /// <inheritdoc/>
  protected override void SeekCore(long position) => this._inner.Seek(position);

  /// <inheritdoc/>
  protected override long PositionCore => this._inner.Position;

  /// <inheritdoc/>
  protected override long LengthCore => this._inner.Length;

  /// <inheritdoc/>
  protected override void FlushCore() => this._inner.Flush();

  /// <inheritdoc/>
  protected override void CloseCore() => this._inner.Close();

}

/// <summary>
/// A file of the host opened to read as a stream of bytes (#2745, <see cref="IrHostOp.StreamOpen"/>): it reads
/// the file, sets and reads its position and knows its length, as a <c>FileStream</c> opened to read does; a
/// position past the end reads nothing, a negative one traps with <see cref="IrTrap.ArgumentOutOfRange"/>.
/// The bytes are taken from the host at the first operation that needs them.
/// </summary>
/// <param name="file">The file the host opened.</param>
internal sealed class HostReadStreamModel(IIrHostFile file) : IrStreamModel(IrType.U8, IrHostFiles.ReadStreamType.Capabilities) {

  private byte[]? _content;
  private long _position;

  private byte[] Content => this._content ??= file.Read();

  /// <inheritdoc/>
  protected override int ReadCore(object[] buffer) {
    var count = (int)Math.Clamp(this.Content.Length - this._position, 0, buffer.Length);
    for (var index = 0; index < count; ++index)
      buffer[index] = (long)this.Content[this._position + index];

    this._position += count;
    return count;
  }

  /// <inheritdoc/>
  protected override void SeekCore(long position)
    => this._position = position >= 0 ? position : throw new IrTrapException(IrTrap.ArgumentOutOfRange);

  /// <inheritdoc/>
  protected override long PositionCore => this._position;

  /// <inheritdoc/>
  protected override long LengthCore => this.Content.Length;

  /// <inheritdoc/>
  protected override void CloseCore() => file.Close();

}

/// <summary>
/// A file of the host created to write as a stream of bytes (#2745, <see cref="IrHostOp.StreamCreate"/>): what
/// is written goes to the end of what was written, in order.
/// </summary>
/// <param name="file">The file the host created or emptied.</param>
internal sealed class HostWriteStreamModel(IIrHostFile file) : IrStreamModel(IrType.U8, IrHostFiles.WriteStreamType.Capabilities) {

  /// <inheritdoc/>
  protected override int ReadCore(object[] buffer) => throw new IrTrapException(IrTrap.UnsupportedOperation);

  /// <inheritdoc/>
  protected override void WriteCore(IReadOnlyList<object> values) {
    var bytes = new byte[values.Count];
    for (var index = 0; index < bytes.Length; ++index)
      bytes[index] = unchecked((byte)(long)values[index]);

    file.Write(bytes);
  }

  /// <inheritdoc/>
  protected override void CloseCore() => file.Close();

}
