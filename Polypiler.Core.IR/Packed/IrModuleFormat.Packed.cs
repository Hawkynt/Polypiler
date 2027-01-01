using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrModuleFormat {

  private sealed partial class Writer {

    /// <summary>The table of packed records (#377), only when the module declares any.</summary>
    private void PackedRecords(IrModule module) {
      var records = module.Types.OfType<IrStructType>().Where(type => type.Packing is not null).ToList();
      if (records.Count == 0)
        return;

      writer.Write(PackedTable);
      this.Count(records.Count);
      foreach (var record in records) {
        var packing = record.Packing!;
        this.Count(this._declarations[record]);
        this.Type(packing.Unit);
        this.Count((int)packing.Order);
        this.Count(packing.Placements.Count);
        foreach (var placement in packing.Placements) {
          this.Count(placement.Unit);
          this.Count(placement.Offset);
          this.Count(placement.Width);
        }
      }
    }

  }

  private sealed partial class Reader {

    /// <summary>The table of packed records, applied to their declarations, when the bytes go on with it; any other byte is left for the check of the end.</summary>
    private void PackedRecords() {
      var stream = reader.BaseStream;
      if (stream.Position == stream.Length)
        return;

      if (reader.ReadByte() != PackedTable) {
        --stream.Position;
        return;
      }

      for (var records = this.Count(); records > 0; --records) {
        var record = (IrStructType)this._declarations[this.Count()];
        var unit = this.Type();
        var order = (IrBitOrder)this.Count();
        record.Packed(new IrPacking(unit, order, this.List(() => new IrBitPlacement(this.Count(), this.Count(), this.Count()))));
      }
    }

  }

}
