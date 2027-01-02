namespace Polypiler.Core.IR;

public static partial class IrModuleFormat {

  private sealed partial class Writer {

    /// <summary>The encoding of the standard streams (#3977), only when it is not UTF-8.</summary>
    private void Streams(IrModule module) {
      if (module.StandardStreams == IrTextEncoding.Utf8)
        return;

      writer.Write(StreamsTable);
      this.Count((int)module.StandardStreams);
    }

  }

  private sealed partial class Reader {

    /// <summary>The encoding of the standard streams, when the bytes go on with it; UTF-8 otherwise.</summary>
    private IrTextEncoding Streams() => this.Next(StreamsTable) ? (IrTextEncoding)this.Count() : IrTextEncoding.Utf8;

  }

}
