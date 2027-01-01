using System.Collections.Generic;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of the streams of bytes (#4594, <c>docs/reference/streams.md</c>), which are the interfaces of
/// <c>io</c>: a file of the host, or whatever a caller hands over. What the IR asks and <c>io</c> leaves open is
/// theirs: a read gives 0 at the end alone, an error is an I/O error with its kind, a closed file has a panic of its own.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The text of the panic of an exact read of more than a stream still has.</summary>
  public const string StreamEnded = "stream ended";

  /// <summary>The name of the helper that opens a file to read as a stream.</summary>
  public const string OpenStream = "plyOpenStream";

  /// <summary>The name of the helper that creates or empties a file to write as a stream.</summary>
  public const string CreateStream = "plyCreateStream";

  /// <summary>The name of the helper of one read: how many bytes it gave, 0 at the end or into nothing alone.</summary>
  public const string ReadStream = "plyReadStream";

  /// <summary>The name of the helper of a read until the bytes are full.</summary>
  public const string ReadStreamFully = "plyReadStreamFully";

  /// <summary>The name of the helper of a write.</summary>
  public const string WriteStream = "plyWriteStream";

  /// <summary>The name of the helper that sets the position.</summary>
  public const string SeekStream = "plySeekStream";

  /// <summary>The name of the helper of the position.</summary>
  public const string StreamPosition = "plyStreamPosition";

  /// <summary>The name of the helper of the length.</summary>
  public const string StreamLength = "plyStreamLength";

  /// <summary>The name of the helper that hands on what was written.</summary>
  public const string FlushStream = "plyFlushStream";

  /// <summary>The name of the helper that closes, once more as well.</summary>
  public const string CloseStream = "plyCloseStream";

  /// <summary>The name of the helper that panics with what an error of a stream is in the IR.</summary>
  private const string StreamFailed = "plyStreamFailed";

  private static readonly string[] _streamFailures = [StreamFailed, .. _failures];

  /// <summary>The helpers a helper of the streams calls.</summary>
  private static readonly Dictionary<string, string[]> _streamParts = new() {
    [OpenStream] = [OpenAny, OpenFile, .. _failures],
    [CreateStream] = [OpenAny, OpenFile, .. _failures],
    [ReadStream] = _streamFailures,
    [ReadStreamFully] = _streamFailures,
    [WriteStream] = _streamFailures,
    [SeekStream] = _streamFailures,
    [StreamPosition] = _streamFailures,
    [StreamLength] = _streamFailures,
    [FlushStream] = _streamFailures,
    [CloseStream] = _streamFailures
  };

  /// <summary>The text of a helper of the streams, or <see langword="null"/> for another name.</summary>
  private static string? StreamText(string name) => _streams.GetValueOrDefault(name);

  private static readonly Dictionary<string, string> _streams = new() {
    [StreamFailed] = $$"""
      func plyStreamFailed(err error) {
      	if err == nil {
      		return
      	}
      	if errors.Is(err, fs.ErrClosed) {
      		panic("{{FileClosed}}")
      	}
      	if at, ok := err.(*fs.PathError); ok {
      		plyFailed(at.Path, err)
      	}
      	panic(&plyFileError{kind: plyFailureKind("", err), err: err})
      }
      """,
    [OpenStream] = """
      func plyOpenStream(path string) io.ReadSeeker {
      	return plyOpenFile(path, os.O_RDONLY).file
      }
      """,
    [CreateStream] = """
      func plyCreateStream(path string) io.Writer {
      	return plyOpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_TRUNC).file
      }
      """,
    [ReadStream] = """
      func plyReadStream(r io.Reader, p []uint8) int64 {
      	for {
      		n, err := r.Read(p)
      		if n > 0 || err == io.EOF {
      			return int64(n)
      		}
      		plyStreamFailed(err)
      		// A reader may give nothing before the end.
      		if len(p) == 0 {
      			return 0
      		}
      	}
      }
      """,
    [ReadStreamFully] = $$"""
      func plyReadStreamFully(r io.Reader, p []uint8) {
      	_, err := io.ReadFull(r, p)
      	if err == io.EOF || err == io.ErrUnexpectedEOF {
      		panic("{{StreamEnded}}")
      	}
      	plyStreamFailed(err)
      }
      """,
    [WriteStream] = """
      func plyWriteStream(w io.Writer, p []uint8) {
      	_, err := w.Write(p)
      	plyStreamFailed(err)
      }
      """,
    [SeekStream] = $$"""
      func plySeekStream(s io.Seeker, position int64) {
      	_, err := s.Seek(position, io.SeekStart)
      	if position < 0 && !errors.Is(err, fs.ErrClosed) {
      		panic("{{ArgumentOutOfRange}}")
      	}
      	plyStreamFailed(err)
      }
      """,
    [StreamPosition] = """
      func plyStreamPosition(s io.Seeker) uint64 {
      	position, err := s.Seek(0, io.SeekCurrent)
      	plyStreamFailed(err)
      	return uint64(position)
      }
      """,
    [StreamLength] = """
      func plyStreamLength(s io.Seeker) uint64 {
      	position, err := s.Seek(0, io.SeekCurrent)
      	plyStreamFailed(err)
      	length, err := s.Seek(0, io.SeekEnd)
      	plyStreamFailed(err)
      	_, err = s.Seek(position, io.SeekStart)
      	plyStreamFailed(err)
      	return uint64(length)
      }
      """,
    [FlushStream] = """
      func plyFlushStream(s any) {
      	if buffered, ok := s.(interface{ Flush() error }); ok {
      		plyStreamFailed(buffered.Flush())
      	} else if file, ok := s.(*os.File); ok {
      		// A file has nothing to hand on, but may be closed.
      		if _, err := file.Seek(0, io.SeekCurrent); errors.Is(err, fs.ErrClosed) {
      			plyStreamFailed(err)
      		}
      	}
      }
      """,
    [CloseStream] = """
      func plyCloseStream(s any) {
      	if closer, ok := s.(io.Closer); ok {
      		if err := closer.Close(); !errors.Is(err, fs.ErrClosed) {
      			plyStreamFailed(err)
      		}
      	}
      }
      """
  };

}
