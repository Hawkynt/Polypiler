using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrModuleFormat {

  private sealed partial class Writer {

    /// <summary>The table of overlay unions and the aliasing rule (#375), each only when the module has it.</summary>
    private void Overlays(IrModule module) {
      var unions = module.Types.OfType<IrStructType>().Where(type => type.Overlay is not null).ToList();
      if (unions.Count > 0) {
        writer.Write(OverlayTable);
        this.Count(unions.Count);
        foreach (var union in unions) {
          var overlay = union.Overlay!;
          this.Count(this._declarations[union]);
          this.Count((int)overlay.ByteOrder);
          this.Count(overlay.Size);
          this.Count(overlay.Counts.Count);
          foreach (var count in overlay.Counts)
            this.Count(count);
        }
      }

      if (module.Aliasing != IrAliasing.Bytes) {
        writer.Write(AliasingTable);
        this.Count((int)module.Aliasing);
      }
    }

  }

  private sealed partial class Reader {

    /// <summary>The table of overlay unions, applied to their declarations, and the aliasing rule, when the bytes go on with them.</summary>
    private IrAliasing Overlays() {
      if (this.Next(OverlayTable))
        for (var unions = this.Count(); unions > 0; --unions) {
          var union = (IrStructType)this._declarations[this.Count()];
          var order = (IrByteOrder)this.Count();
          var size = this.Count();
          union.Overlaid(new IrOverlay(order, size, this.List(this.Count)));
        }

      return this.Next(AliasingTable) ? (IrAliasing)this.Count() : IrAliasing.Bytes;
    }

    /// <summary>Whether the bytes go on with a table's byte, which is then read; any other byte is left for the check of the end.</summary>
    private bool Next(byte table) {
      var stream = reader.BaseStream;
      if (stream.Position == stream.Length)
        return false;

      if (reader.ReadByte() == table)
        return true;

      --stream.Position;
      return false;
    }

  }

}
