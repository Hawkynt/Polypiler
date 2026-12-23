using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Core.Backends.PowerBasic;

/// <summary>
/// The names of PowerBASIC 3.5: a letter, then letters, digits and underscores, compared without
/// regard to case in one flat name space, none a keyword or a built-in. Names that start with
/// <c>Ply</c> are the helpers'. A module's file has a DOS 8.3 name.
/// </summary>
public static class PowerBasicNaming {

  /// <summary>The longest name the backend writes.</summary>
  public const int MaximumLength = 40;

  /// <summary>The prefix of every helper's name, which no other name takes.</summary>
  public const string HelperPrefix = "Ply";

  /// <summary>
  /// The statements, functions, operators and type names of PowerBASIC 3.5, and the words PB-Compiler's pb36 dialect adds
  /// (<c>NOTHING</c>, <c>QWORD</c>, <c>TRY</c> and the rest), which no name of a module may take: one set, so a module
  /// keeps its names whichever dialect it is written for.
  /// </summary>
  public static IReadOnlySet<string> Reserved { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
    "ABS", "ABSOLUTE", "ACCESS", "ALIAS", "AND", "ANY", "APPEND", "ARRAY", "AS", "ASC", "ASCEND", "ASCIIZ", "AT", "ATN", "ATTRIB",
    "BASE", "BEEP", "BIN", "BINARY", "BIT", "BITS", "BLOAD", "BSAVE", "BYTE", "BYVAL", "CALL", "CASE", "CBCD", "CDBL", "CDECL",
    "CEIL", "CEXT", "CFIX", "CHAIN", "CHDIR", "CHDRIVE", "CHR", "CINT", "CIRCLE", "CLEAR", "CLNG", "CLOSE", "CLS", "CODEPTR32",
    "COLLATE", "COLOR", "COM", "COMMAND", "COMMON", "COS", "CQUD", "CSNG", "CSRLIN", "CURDIR", "CVB", "CVD", "CVE", "CVF", "CVI",
    "CVL", "CVMD", "CVMS", "CVQ", "CVS", "DATA", "DATE", "DECLARE", "DECR", "DEF", "DEFBCD", "DEFDBL", "DEFEXT", "DEFFIX", "DEFFLX",
    "DEFINT", "DEFLNG", "DEFQUD", "DEFSNG", "DEFSTR", "DELAY", "DELETE", "DESCEND", "DIM", "DIR", "DO", "DOUBLE", "DRAW", "DWORD",
    "DYNAMIC", "ELSE", "ELSEIF", "END", "ENDMEM", "ENVIRON", "EOF", "EQV", "ERADR", "ERASE", "ERDEV", "ERL", "ERR", "ERRCLEAR",
    "ERROR", "ERRTEST", "EXE", "EXECUTE", "EXIT", "EXP", "EXP10", "EXP2", "EXT", "EXTENDED", "EXTRACT", "FAR", "FIELD", "FILEATTR",
    "FILES", "FIX", "FIXDIGITS", "FLEXCHR", "FLUSH", "FN", "FOR", "FRAC", "FRE", "FREEFILE", "FUNCTION", "GET", "GETSTRALLOC",
    "GETSTRLOC", "GOSUB", "GOTO", "HEX", "HUGE", "IF", "IMP", "INCR", "INKEY", "INLINE", "INP", "INPUT", "INSERT", "INSTAT", "INSTR",
    "INT", "INTEGER", "INTERRUPT", "IOCTL", "IS", "ISFALSE", "ISTRUE", "ITERATE", "KEY", "KILL", "LBOUND", "LCASE", "LEFT", "LEN",
    "LET", "LINE", "LIST", "LOC", "LOCAL", "LOCATE", "LOCK", "LOF", "LOG", "LOG10", "LOG2", "LONG", "LOOP", "LPOS", "LPRINT", "LSET",
    "LTRIM", "MAP", "MAX", "MEMSET", "MID", "MIN", "MKB", "MKD", "MKDIR", "MKE", "MKF", "MKI", "MKL", "MKMD", "MKMS", "MKQ", "MKS",
    "MOD", "MOUSE", "MTIMER", "NAME", "NEXT", "NOT", "OCT", "OFF", "ON", "OPEN", "OPTION", "OR", "OUT", "OUTPUT", "PAINT", "PALETTE",
    "PEEK", "PEN", "PLAY", "PMAP", "POINT", "POKE", "POPUP", "POS", "PRESET", "PRINT", "PSET", "PTR", "PUBLIC", "PUT", "QUAD",
    "RANDOM", "RANDOMIZE", "READ", "REDIM", "REG", "REM", "REMOVE", "REPEAT", "REPLACE", "RESET", "RESTORE", "RESUME", "RETURN",
    "RIGHT", "RMDIR", "RND", "ROTATE", "ROUND", "RSET", "RTRIM", "RUN", "SCAN", "SCREEN", "SEEK", "SEG", "SELECT", "SERVICE", "SETMEM",
    "SGN", "SHARED", "SHELL", "SHIFT", "SIN", "SINGLE", "SIZEOF", "SORT", "SOUND", "SPACE", "SPC", "SQR", "STATIC", "STEP", "STICK",
    "STOP", "STR", "STRIG", "STRING", "STRPTR", "STRSEG", "SUB", "SWAP", "SYSTEM", "TAB", "TALLY", "TAN", "THEN", "TIME", "TIMER",
    "TO", "TROFF", "TRON", "TYPE", "UBOUND", "UCASE", "UEVENT", "UNION", "UNTIL", "USING", "VAL", "VARPTR", "VARPTR32", "VARSEG",
    "VERIFY", "VIEW", "WAIT", "WEND", "WHILE", "WIDTH", "WINDOW", "WORD", "WRITE", "XOR",
    "CATCH", "DEFER", "ENUM", "EVENT", "FINALLY", "NOTHING", "QWORD", "SBYTE", "SETEOF", "STDIN", "STDOUT", "THIS", "TRY", "WITH"
  };

  /// <summary>The name of a module: the last segment of the IR's name, made a valid name.</summary>
  /// <param name="name">The IR's name, which may be dotted.</param>
  /// <returns>The module name.</returns>
  public static string Module(string name) => Valid(name, "Module");

  /// <summary>The DOS 8.3 file name of a module: the first eight letters, digits and underscores of its name, upper case, and <c>.BAS</c>.</summary>
  /// <param name="name">The IR's name of the module.</param>
  /// <returns>The file name.</returns>
  public static string FileName(string name) {
    var valid = Module(name).ToUpperInvariant();
    return (valid.Length > 8 ? valid[..8] : valid) + ".BAS";
  }

  /// <summary>
  /// A valid name for an IR name: every character PowerBASIC does not allow replaced by an underscore,
  /// a letter in front of one that does not start with a letter, a keyword or a helper's prefix given a
  /// trailing underscore, and the whole cut to the longest length.
  /// </summary>
  /// <param name="name">The IR's name; only its last dotted segment counts.</param>
  /// <param name="fallback">The name when nothing of the given one is left.</param>
  /// <returns>The name.</returns>
  public static string Valid(string name, string fallback) {
    ArgumentNullException.ThrowIfNull(name);
    var segment = name.Contains('.', StringComparison.Ordinal) ? name[(name.LastIndexOf('.') + 1)..] : name;
    var text = new StringBuilder();
    foreach (var c in segment)
      text.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');

    var result = text.ToString().Trim('_');
    if (result.Length == 0)
      result = fallback;
    if (!char.IsAsciiLetter(result[0]))
      result = "x" + result;
    if (result.Length > MaximumLength)
      result = result[..MaximumLength];
    if (Reserved.Contains(result) || result.StartsWith(HelperPrefix, StringComparison.OrdinalIgnoreCase))
      result += "_";

    return result;
  }

  /// <summary>The first name of <c>wanted</c>, <c>wanted2</c>, <c>wanted3</c>, … that <paramref name="taken"/> does not hold.</summary>
  /// <param name="wanted">The name wanted, valid already.</param>
  /// <param name="taken">Whether a name is taken.</param>
  /// <returns>The name.</returns>
  public static string Free(string wanted, Func<string, bool> taken) {
    ArgumentNullException.ThrowIfNull(wanted);
    ArgumentNullException.ThrowIfNull(taken);
    if (!taken(wanted))
      return wanted;

    return Enumerable.Range(2, int.MaxValue - 2).Select(index => wanted + index.ToString(CultureInfo.InvariantCulture)).First(candidate => !taken(candidate));
  }

}
