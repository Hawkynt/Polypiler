Option Explicit

Function NumericReDim()
  Dim a(), i, sum
  ReDim a(2)
  a(0) = 10 : a(1) = 20 : a(2) = 30
  ReDim Preserve a(4)
  a(3) = 40 : a(4) = 50
  ReDim Preserve a(3)
  sum = 0
  For i = LBound(a) To UBound(a)
    sum = sum + a(i)
  Next
  ReDim a(1)
  a(0) = 1 : a(1) = 2
  NumericReDim = sum + a(0) + a(1) + UBound(a)
End Function

Function StringArrayReDim()
  Dim s()
  ReDim s(1)
  s(0) = "hello"
  s(1) = "world"
  ReDim Preserve s(2)
  s(2) = "!"
  StringArrayReDim = Join(s, "-")
End Function

Function DynamicEmptyArray()
  Dim d()
  ReDim d(2)
  d(0) = 5 : d(1) = 6 : d(2) = 7
  DynamicEmptyArray = d(0) + d(1) + d(2) + UBound(Array())
End Function
