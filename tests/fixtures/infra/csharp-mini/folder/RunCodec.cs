namespace Mini.Corpus.Folder;

/// <summary>A count and a byte for every run of equal bytes; how long a run may be stands in the file beside this one.</summary>
public sealed class RunCodec : ICodec {

  public byte[] Encode(ReadOnlySpan<byte> data) {
    var output = new List<byte>();
    for (var start = 0; start < data.Length;) {
      var count = 1;
      while (count < RunLimits.Longest && start + count < data.Length && data[start + count] == data[start])
        ++count;
      output.Add((byte)count);
      output.Add(data[start]);
      start += count;
    }

    return output.ToArray();
  }

  public byte[] Decode(ReadOnlySpan<byte> data) {
    if (data.Length % 2 != 0)
      throw new InvalidDataException("a count without its byte");

    var output = new List<byte>();
    for (var pair = 0; pair < data.Length; pair += 2)
      for (var count = 0; count < data[pair]; ++count)
        output.Add(data[pair + 1]);
    return output.ToArray();
  }

}
