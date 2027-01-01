Function Precedence()
  Dim a, b, c, d, e
  a = 2 ^ 3 ^ 2
  b = -2 ^ 2
  c = 2 ^ -2
  d = +5 + 7 \ 2 + (-7 Mod 3)
  e = 7 / 2
  Precedence = a + b + c + d + e
End Function

Function BitwiseOps(ByVal x, ByVal y)
  BitwiseOps = ((x And y) Or (x Xor y)) + (Not x)
End Function

Function LogicalOps(a, b)
  '@param a: bool
  '@param b: bool
  '@return: bool
  LogicalOps = (a And Not b) Or (a Xor b)
End Function

Function Comparisons(x, y)
  Dim c
  c = 0
  If x = y Then c = c + 1
  If x <> y Then c = c + 2
  If x < y Then c = c + 4
  If x <= y Then c = c + 8
  If x > y Then c = c + 16
  If x >= y Then c = c + 32
  Comparisons = c
End Function

Function StringComparisons(a, b)
  '@param a: str
  '@param b: str
  Dim c
  c = 0
  If a = b Then c = c + 1
  If a <> b Then c = c + 2
  If a < b Then c = c + 4
  If a <= b Then c = c + 8
  If a > b Then c = c + 16
  If a >= b Then c = c + 32
  StringComparisons = c
End Function

Function ConcatAndPlus(n)
  ConcatAndPlus = "v=" & n & "," & True & ":" & ("ab" + "cd")
End Function
