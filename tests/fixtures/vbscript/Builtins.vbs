Function MathBuiltins()
  Dim a, b, c, d, e, f, g
  a = Abs(-7) + Abs(-2.5)
  b = Sqr(9)
  c = Int(-2.7) + Fix(-2.7)
  d = Round(2.5) + Round(3.5) + Round(2.345, 2)
  e = Sgn(-10) + Sgn(0) + Sgn(4.5)
  MathBuiltins = a + b + c + d + e
End Function

Function StringBuiltins()
  Dim s, parts, res
  s = "  Hello World  "
  res = Trim(s) & "|" & LTrim("  hi") & "|" & RTrim("hi  ")
  res = res & "|" & UCase("aBc") & "|" & LCase("aBc")
  res = res & "|" & Left("abcdef", 3) & "|" & Left("ab", 10) & "|" & Left("ab", 0)
  res = res & "|" & Right("abcdef", 3) & "|" & Right("ab", 10) & "|" & Right("ab", 0)
  res = res & "|" & Mid("abcdef", 2, 3) & "|" & Mid("abcdef", 4) & "|" & Mid("ab", 9) & "|" & Mid("ab", 9, 2)
  res = res & "|" & Replace("foo bar foo", "foo", "baz") & "|" & Replace("abc", "", "x")
  res = res & "|" & Chr(65) & "|" & CStr(Asc("A")) & "|" & CStr(Len("abcd"))
  parts = Split("x,y,z", ",")
  res = res & "|" & Join(parts, ";") & "|" & Join(Split("a b"))
  res = res & "|" & CStr(UBound(Split("", ",")))
  StringBuiltins = res
End Function

Function InStrBuiltins()
  InStrBuiltins = InStr("hello world", "world") * 1000 _
    + InStr(3, "banana", "an") * 100 _
    + InStr(1, "Hello", "hello", 1) * 10 _
    + InStr(99, "abc", "a")
End Function

Function ConversionBuiltins()
  Dim a, b, c, d, e, f
  a = CInt(2.5) + CInt(3.5) + CLng("10") + CInt(True) + CInt(False)
  b = CDbl(4) + CDbl("1.5") + CDbl(True)
  c = 0
  If CBool(1) Then c = c + 1
  If Not CBool(0) Then c = c + 2
  If CBool("True") Then c = c + 4
  If Not CBool("False") Then c = c + 8
  If CBool("3") Then c = c + 16
  ConversionBuiltins = a + b + c
End Function

Function PredicateBuiltins()
  Dim unassigned, assigned
  assigned = 5
  Dim c
  c = 0
  If IsEmpty(Empty) Then c = c + 1
  If IsEmpty(unassigned) Then c = c + 2
  If Not IsEmpty(assigned) Then c = c + 4
  If IsNull(Null) Then c = c + 8
  If Not IsNull(assigned) Then c = c + 16
  If IsNumeric(42) Then c = c + 32
  If IsNumeric("12.5") Then c = c + 64
  If Not IsNumeric("abc") Then c = c + 128
  If IsNumeric(Empty) Then c = c + 256
  If Not IsNumeric(Null) Then c = c + 512
  PredicateBuiltins = c
End Function
