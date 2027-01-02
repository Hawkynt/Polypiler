using System;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>What a host operation says when the run has no host to run it against.</summary>
  public const string NoHost = "This invocation has no host; instantiate the module with InstantiateHosted to run host operations.";

  /// <summary>A new <see cref="IrExceptionClass.IoError"/> of a failure a host reported.</summary>
  /// <param name="failure">The failure.</param>
  /// <returns>The exception to throw.</returns>
  internal static IrException IoError(IrIoException failure) {
    var created = (Instance)NewException(IrExceptionClass.IoError, failure.Message);
    created.Fields[2] = (long)failure.Kind;
    created.Fields[3] = failure.Path ?? (object)NullReference.Value;
    return IrException.Thrown(created, IrExceptionClass.IoError, failure.Message);
  }

  /// <summary>
  /// A file a host operation opened, as the interpreter carries it: the host's file, how it was opened,
  /// whether it is closed, whether a mark of its encoding is due, and what is left to read.
  /// </summary>
  private sealed class OpenFile(IIrHostFile file, IrFileOpen how) {

    public IIrHostFile File { get; } = file;

    public IrFileOpen How { get; } = how;

    public bool Closed { get; set; }

    public bool AtStart { get; set; } = how.Mode != IrHostMode.Append || file.WasEmpty;

    /// <summary>The text of a text file, decoded and translated at its first read.</summary>
    public string? Text { get; set; }

    /// <summary>The bytes of a binary file, read at its first read.</summary>
    public byte[]? Bytes { get; set; }

    /// <summary>Where the next read starts in <see cref="Text"/> or <see cref="Bytes"/>.</summary>
    public int Position { get; set; }

  }

  private sealed partial class Machine {

    /// <summary>The host the host operations run against; <see langword="null"/> when the caller gave none.</summary>
    public IIrHost? Host { get; init; }

    /// <summary>Whether the process is ending: no finally block runs any more.</summary>
    private bool Exiting { get; set; }

    /// <summary>A host operation (ADR 0010), run against the host; a null string written writes nothing.</summary>
    private object HostOperation(IrHost operation, Frame frame) {
      var operands = new object[operation.Arguments.Count];
      for (var index = 0; index < operands.Length; ++index)
        operands[index] = this.Evaluate(operation.Arguments[index], frame);

      // A digest hashes in the interpreter itself (#2993): it needs no host.
      if (IrHostDigests.IsDigest(operation.Op))
        return DigestOperation(operation.Op, operands);

      var host = this.Host ?? throw new InvalidOperationException(NoHost);
      if (IrHostOperations.IsFile(operation.Op))
        return FileOperation(operation, operands, host, program.Streams);

      switch (operation.Op) {
        case IrHostOp.Arguments:
          var list = new ListValue();
          list.Items.AddRange(host.Arguments);
          return list;
        case IrHostOp.WriteOutput or IrHostOp.WriteError:
          if (operands[0] is string text)
            Write(host, operation.Op == IrHostOp.WriteOutput ? IrHostStream.Output : IrHostStream.Error, text, program.Streams);

          return NullReference.Value;
        case IrHostOp.Exit:
          this.Exiting = true;
          throw new IrExitException((int)System.Convert.ToInt64(operands[0], System.Globalization.CultureInfo.InvariantCulture));
        case IrHostOp.Environment:
          return operands[0] is string name && host.Environment(name) is { } value ? value : NullReference.Value;
        case IrHostOp.Program:
          return host.Program;
        case IrHostOp.WallClock:
          return host.WallClock;
        case IrHostOp.LocalOffset:
          return host.LocalOffset((long)operands[0]);
        case IrHostOp.LocalIsDst:
          return host.LocalIsDst((long)operands[0]);
        case IrHostOp.LocalAbbreviation:
          return host.LocalAbbreviation((long)operands[0]);
        case IrHostOp.MonotonicClock:
          return host.MonotonicClock;
        case IrHostOp.Random:
          return host.Random();
        case IrHostOp.SecureRandomBytes:
          var count = System.Convert.ToInt64(operands[0], System.Globalization.CultureInfo.InvariantCulture);
          if (count < 0)
            throw new IrTrapException(IrTrap.IntegerOverflow);

          return host.SecureRandomBytes((int)count);
        case IrHostOp.Sleep:
          host.Sleep((long)operands[0]);
          return NullReference.Value;
        case IrHostOp.Platform:
          return host.Platform;
        default:
          // An operation without an arm is a defect of this switch, never the platform (#2978).
          throw new System.ArgumentException($"The host operation '{IrHostOperations.Name(operation.Op)}' has no meaning in the interpreter.", nameof(operation));
      }
    }

    /// <summary>
    /// An operation of a digest (#2993) over .NET's <see cref="System.Security.Cryptography.IncrementalHash"/>:
    /// a new one of the algorithm, the bytes of a range appended - a range outside the array traps - and the
    /// hash taken and the digest reset.
    /// </summary>
    private static object DigestOperation(IrHostOp op, object[] operands) {
      if (op == IrHostOp.DigestNew) {
        var name = (string)operands[0] switch {
          "MD5" => System.Security.Cryptography.HashAlgorithmName.MD5,
          "SHA-1" => System.Security.Cryptography.HashAlgorithmName.SHA1,
          "SHA-256" => System.Security.Cryptography.HashAlgorithmName.SHA256,
          "SHA-384" => System.Security.Cryptography.HashAlgorithmName.SHA384,
          _ => System.Security.Cryptography.HashAlgorithmName.SHA512
        };
        return System.Security.Cryptography.IncrementalHash.CreateHash(name);
      }

      var digest = (System.Security.Cryptography.IncrementalHash)operands[0];
      if (op == IrHostOp.DigestUpdate) {
        var bytes = (byte[])operands[1];
        var offset = System.Convert.ToInt64(operands[2], System.Globalization.CultureInfo.InvariantCulture);
        var length = System.Convert.ToInt64(operands[3], System.Globalization.CultureInfo.InvariantCulture);
        if (offset < 0 || length < 0 || offset > bytes.Length - length)
          throw new IrTrapException(IrTrap.IndexOutOfRange);

        digest.AppendData(bytes, (int)offset, (int)length);
        return NullReference.Value;
      }

      return digest.GetHashAndReset();
    }

    /// <summary>
    /// Text written to standard output or standard error: as text where the module's streams are UTF-8, and
    /// with its bytes in the module's encoding otherwise (#3997), where a character the encoding cannot hold
    /// writes nothing and is the <see cref="IrExceptionClass.IoError"/> of invalid data.
    /// </summary>
    private static void Write(IIrHost host, IrHostStream stream, string text, IrTextEncoding streams) {
      if (streams == IrTextEncoding.Utf8) {
        host.Write(stream, text);
        return;
      }

      byte[] bytes;
      try {
        bytes = IrFileText.Encode(text, streams, false);
      } catch (IrIoException failure) {
        throw IoError(failure);
      }

      host.Write(stream, text, bytes);
    }

    /// <summary>
    /// An operation on a file (#1760): the host opens, reads, writes, tests and removes bytes, and the
    /// interpreter decodes, encodes and translates the text of a text file (<see cref="IrFileText"/>).
    /// A failure of the host is an <see cref="IrExceptionClass.IoError"/>; a read or write of a closed
    /// file and a read or write the mode does not allow trap.
    /// </summary>
    private static object FileOperation(IrHost operation, object[] operands, IIrHost host, IrTextEncoding streams) {
      try {
        switch (operation.Op) {
          case IrHostOp.Open:
            return new OpenFile(host.Open((string)NotNull(operands[0]), operation.File!.Mode), operation.File);
          case IrHostOp.Exists:
            return host.Exists((string)NotNull(operands[0]));
          case IrHostOp.Remove:
            host.Remove((string)NotNull(operands[0]));
            return NullReference.Value;
          case IrHostOp.Input:
            return new OpenFile(host.Input(), IrHostOperations.InputFile with { Encoding = streams });
          case IrHostOp.MakeDirectory:
            host.MakeDirectory((string)NotNull(operands[0]));
            return NullReference.Value;
          case IrHostOp.RemoveDirectory:
            host.RemoveDirectory((string)NotNull(operands[0]));
            return NullReference.Value;
          case IrHostOp.List:
            var names = new ListValue();
            names.Items.AddRange(host.List((string)NotNull(operands[0])));
            return names;
          case IrHostOp.Size:
            return (double)host.Size((string)NotNull(operands[0]));
          case IrHostOp.IsDirectory:
            return host.IsDirectory((string)NotNull(operands[0]));
          case IrHostOp.Modified:
            return host.Modified((string)NotNull(operands[0]));
          case IrHostOp.Rename:
            host.Rename((string)NotNull(operands[0]), (string)NotNull(operands[1]));
            return NullReference.Value;
          case IrHostOp.WorkingDirectory:
            return host.WorkingDirectory;
          case IrHostOp.StreamOpen:
            return new HostReadStreamModel(host.Open((string)NotNull(operands[0]), IrHostMode.Read));
          case IrHostOp.StreamCreate:
            return new HostWriteStreamModel(host.Open((string)NotNull(operands[0]), IrHostMode.Write));
        }

        var file = (OpenFile)NotNull(operands[0]);
        if (operation.Op == IrHostOp.Close) {
          if (!file.Closed)
            file.File.Close();

          file.Closed = true;
          return NullReference.Value;
        }

        if (file.Closed)
          throw new IrTrapException(IrTrap.FileClosed);

        if ((operation.Op == IrHostOp.WriteFile) == (file.How.Mode == IrHostMode.Read))
          throw new IrTrapException(IrTrap.UnsupportedOperation);

        return operation.Op == IrHostOp.WriteFile ? Write(file, NotNull(operands[1]), host) : Read(file, operation.Op == IrHostOp.ReadLine);
      } catch (IrIoException failure) {
        throw IoError(failure);
      }
    }

    /// <summary>The rest of a file, or its next line.</summary>
    private static object Read(OpenFile file, bool line) {
      if (file.How.Binary) {
        var bytes = file.Bytes ??= file.File.Read();
        var stop = line ? IrFileText.LineEnd(bytes, file.Position) : bytes.Length;
        var read = bytes[file.Position..stop];
        file.Position = stop;
        return read;
      }

      var text = file.Text ??= IrFileText.Read(IrFileText.Decode(file.File.Read(), file.How.Encoding!.Value), file.How.Newline!.Value);
      var end = line ? IrFileText.LineEnd(text, file.Position, file.How.Newline!.Value) : text.Length;
      var result = text[file.Position..end];
      file.Position = end;
      return result;
    }

    /// <summary>Writes a string to a text file, its newlines translated and encoded, or bytes to a binary file.</summary>
    private static object Write(OpenFile file, object value, IIrHost host) {
      if (file.How.Binary) {
        file.File.Write((byte[])value);
        return NullReference.Value;
      }

      var separator = host.Platform == "windows" ? "\r\n" : "\n";
      file.File.Write(IrFileText.Encode(IrFileText.Written((string)value, file.How.Newline!.Value, separator), file.How.Encoding!.Value, file.AtStart));
      file.AtStart = false;
      return NullReference.Value;
    }

  }

}
