@EndToEnd @Layer.go
Feature: Go backend: loops over strings
  A Go string is UTF-8, where a code unit is found by walking from the start, and every append copies the text. A loop
  over a string reads its units from one array, asks for no index it has tested, and appends to a builder. Node gave the
  values.

  Scenario Outline: Loops over units and loops that append give what node gives
    Given the JavaScript functions that walk and build strings
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A loop over the chars of a C# string gives what .NET gives
    Given the C# source "public static class Texts { public static int F(string s) { int t = 0; for (int i = 0; i < s.Length; i++) { char c = s[i]; t = t * 31 + c; } foreach (char c in s) if (c > 'a') t++; return t; } public static int G(string s) { int t = 0; for (int i = 0; i <= s.Length; i++) t += s[i]; return t; } }"
    When it is translated to Go for "<profile>"
    Then the package contains "units := utf16.Encode([]rune(s))"
    And F and G give what .NET gives for texts of one, two, three and four bytes a character

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: The units of a string are taken once and not tested again
    Given the JavaScript source "/** @param {string} s @returns {number} */ export function f(s) { let t = 0; for (let i = 0; i < s.length; i++) t = (t * 31 + s.charCodeAt(i)) | 0; return t; }"
    When it is translated to Go for "go1.27"
    Then the package contains "units := utf16.Encode([]rune(s))"
    And the package contains " := range units {"
    And the package does not contain "i >= 0"

  Scenario: A loop that stops at the first unit it does not look for takes no units
    Given the JavaScript source "/** @param {string} s @returns {number} */ export function f(s) { let i = 0; while (i < s.length && s.charCodeAt(i) === 32) i++; return i; }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "utf16.Encode([]rune(s))"

  Scenario: A string a loop appends to is written to a builder
    Given the JavaScript source "/** @param {Uint8Array} d @returns {string} */ export function f(d) { let r = 'x'; for (let i = 0; i < d.length; i++) r += String.fromCharCode(65 + (d[i] & 15)); return r + '!'; }"
    When it is translated to Go for "go1.27"
    Then the package contains "var sb strings.Builder"
    And the package contains "sb.WriteString("
    And the package contains "return sb.String() + "

  Scenario: A string the loop reads as well stays a string
    Given the JavaScript source "/** @param {number} n @returns {string} */ export function f(n) { let r = ''; for (let i = 0; i < n; i++) { r += 'ab'; if (r.length > 9) break; } return r; }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "strings.Builder"
