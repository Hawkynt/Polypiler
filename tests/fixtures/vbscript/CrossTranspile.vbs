Option Explicit

Public Function Factorial(ByVal n)
  Dim acc, i
  acc = 1
  For i = 2 To n
    acc = acc * i
  Next
  Factorial = acc
End Function

Public Function Greet(ByVal name)
  '@param name: str
  '@return: str
  Greet = "Hello, " & UCase(Trim(name)) & "!"
End Function
