// Literals: integer, floating-point, character, string and text block forms; a Unicode escape.
class Literals {
  int decimal = 2147483647, negative = -2147483648, octal = 0777, zero = 0, hex = 0xCAFE_BABE, binary = 0b1010_1010;
  int hexMax = 0xFFFFFFFF, octalMax = 037777777777, binaryMax = 0b11111111111111111111111111111111;
  long longs = 9_223_372_036_854_775_807L, minLong = -9223372036854775808L, hexLong = 0x7fffffffffffffffL, small = 1l;
  float floats = 1.5f, exp = 1e10F, dot = .5f, trailing = 3.f, hexFloat = 0x1.8p1f;
  double doubles = 1.5, d2 = 1e-10, d3 = 6.02E23d, d4 = 0x1p-3, d5 = 1D, d6 = 0.0, d7 = 4.9e-324, d8 = 1.7976931348623157e308;
  char plain = 'a', quote = '\'', backslash = '\\', newline = '\n', tab = '\t', octalChar = '\101', octal3 = '\377', unicode = 'A', space = '\s';
  char escapes[] = {'\b', '\f', '\r', '\0', '"'};
  String empty = "", text = "say \"hi\"\n", mixed = "été \7 \60";
  String block = """
      Hello,
        "World" \"""
      tab\there \s
      continued \
      line
      """;
  String blockEnd = """
      closing on the content line""";
  String blockEmpty = """
      """;
  boolean yes = true, no = false;
  Object nothing = null;
  int xunicodeName = 1;
}
