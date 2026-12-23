using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The constants VBScript knows in every scope (#1866), as Microsoft's reference <i>VBScript
/// Constants</i> lists them: the strings, the comparisons, the colors, the days and weeks, the date
/// formats, the buttons and answers of a message box, the tristate, the kinds <c>VarType</c> gives and
/// <c>vbObjectError</c>. Each has the kind cscript gives it: a <c>String</c>, an <c>Integer</c>, or a
/// <c>Long</c> for the colors and <c>vbObjectError</c>. A name the program declares itself comes first.
/// </summary>
internal static class VbaIntrinsicConstants {

  private static readonly Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase) {
    ["vbCr"] = "\r", ["vbCrLf"] = "\r\n", ["vbFormFeed"] = "\f", ["vbLf"] = "\n", ["vbNewLine"] = "\r\n",
    ["vbNullChar"] = "\0", ["vbNullString"] = "", ["vbTab"] = "\t", ["vbVerticalTab"] = "\v"
  };

  private static readonly Dictionary<string, int> _longs = new(StringComparer.OrdinalIgnoreCase) {
    ["vbBlack"] = 0x000000, ["vbRed"] = 0x0000FF, ["vbGreen"] = 0x00FF00, ["vbYellow"] = 0x00FFFF,
    ["vbBlue"] = 0xFF0000, ["vbMagenta"] = 0xFF00FF, ["vbCyan"] = 0xFFFF00, ["vbWhite"] = 0xFFFFFF,
    ["vbObjectError"] = -2147221504
  };

  private static readonly Dictionary<string, short> _integers = new(StringComparer.OrdinalIgnoreCase) {
    ["vbBinaryCompare"] = 0, ["vbTextCompare"] = 1,
    ["vbSunday"] = 1, ["vbMonday"] = 2, ["vbTuesday"] = 3, ["vbWednesday"] = 4, ["vbThursday"] = 5, ["vbFriday"] = 6, ["vbSaturday"] = 7,
    ["vbUseSystemDayOfWeek"] = 0, ["vbUseSystem"] = 0, ["vbFirstJan1"] = 1, ["vbFirstFourDays"] = 2, ["vbFirstFullWeek"] = 3,
    ["vbGeneralDate"] = 0, ["vbLongDate"] = 1, ["vbShortDate"] = 2, ["vbLongTime"] = 3, ["vbShortTime"] = 4,
    ["vbOKOnly"] = 0, ["vbOKCancel"] = 1, ["vbAbortRetryIgnore"] = 2, ["vbYesNoCancel"] = 3, ["vbYesNo"] = 4, ["vbRetryCancel"] = 5,
    ["vbCritical"] = 16, ["vbQuestion"] = 32, ["vbExclamation"] = 48, ["vbInformation"] = 64,
    ["vbDefaultButton1"] = 0, ["vbDefaultButton2"] = 256, ["vbDefaultButton3"] = 512, ["vbDefaultButton4"] = 768,
    ["vbApplicationModal"] = 0, ["vbSystemModal"] = 4096,
    ["vbOK"] = 1, ["vbCancel"] = 2, ["vbAbort"] = 3, ["vbRetry"] = 4, ["vbIgnore"] = 5, ["vbYes"] = 6, ["vbNo"] = 7,
    ["vbUseDefault"] = -2, ["vbTrue"] = -1, ["vbFalse"] = 0,
    ["vbEmpty"] = 0, ["vbNull"] = 1, ["vbInteger"] = 2, ["vbLong"] = 3, ["vbSingle"] = 4, ["vbDouble"] = 5, ["vbCurrency"] = 6,
    ["vbDate"] = 7, ["vbString"] = 8, ["vbObject"] = 9, ["vbError"] = 10, ["vbBoolean"] = 11, ["vbVariant"] = 12,
    ["vbDataObject"] = 13, ["vbDecimal"] = 14, ["vbByte"] = 17, ["vbArray"] = 8192
  };

  /// <summary>Whether <paramref name="name"/> is one of the constants, in any letter case.</summary>
  internal static bool IsConstant(string name) => _strings.ContainsKey(name) || _longs.ContainsKey(name) || _integers.ContainsKey(name);

  /// <summary>The value of the constant <paramref name="name"/>; <see langword="null"/> for a name that is none.</summary>
  internal static VbaValue? Of(string name) {
    if (_strings.TryGetValue(name, out var text))
      return new(new IrStrConst(text), VbaType.String);
    if (_longs.TryGetValue(name, out var number))
      return new(new IrConst(IrType.I32, number), VbaType.Long);
    return _integers.TryGetValue(name, out var small) ? new(new IrConst(IrType.I16, small), VbaType.Integer) : null;
  }

}
