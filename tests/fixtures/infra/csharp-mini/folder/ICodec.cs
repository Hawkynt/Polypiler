namespace Mini.Corpus.Folder;

public interface ICodec {

  byte[] Encode(ReadOnlySpan<byte> data);

  byte[] Decode(ReadOnlySpan<byte> data);

}
