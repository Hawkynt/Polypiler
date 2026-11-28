Option Explicit

Function Classify(n)
  If n < 0 Then Classify = -1 Else Classify = 1
  If n = 0 Then
    Classify = 0
  ElseIf n > 100 Then
    Classify = 2
  ElseIf n > 10 Then
    Classify = 1
  Else
    Classify = Classify
  End If
End Function

Function SelectDemo(k)
  Select Case k
    Case 1, 2
      SelectDemo = 10
    Case 3
      SelectDemo = 30
    Case Else
      SelectDemo = -1
  End Select
End Function

Function SelectStr(s)
  '@param s: str
  Select Case s
    Case "a", "b"
      SelectStr = 1
    Case Else
      SelectStr = 0
  End Select
End Function

Function ForLoops()
  Dim i, sum
  sum = 0
  For i = 1 To 5
    sum = sum + i
  Next i
  For i = 10 To 2 Step -2
    If i = 4 Then Exit For
    sum = sum + i
  Next
  ForLoops = sum
End Function

Function ForFloatStep()
  Dim x, total
  total = 0.0
  For x = 0.0 To 1.0 Step 0.5
    total = total + x
  Next
  ForFloatStep = total
End Function

Function ForEachSum()
  Dim arr, x, total
  arr = Array(10, 20, 30)
  total = 0
  For Each x In arr
    total = total + x
  Next x
  ForEachSum = total
End Function

Function DoLoops(limit)
  Dim i, sum
  i = 0 : sum = 0
  Do While i < limit
    i = i + 1
    sum = sum + i
  Loop
  Do Until i <= 0
    i = i - 1
    sum = sum + 1
  Loop
  Do
    i = i + 1
    If i = 3 Then Exit Do
  Loop
  Do
    i = i + 1
  Loop While i < 5
  Do
    i = i + 1
  Loop Until i >= 7
  While i < 9
    i = i + 1
  Wend
  DoLoops = sum + i
End Function

Function EarlyExit(x)
  If x < 0 Then
    EarlyExit = -99
    Exit Function
  End If
  EarlyExit = x * 2
End Function

Dim g_acc
Private Sub AddGlobal(ByVal v)
  If v = 0 Then Exit Sub
  g_acc = g_acc + v
End Sub

Public Function TestSubCall()
  g_acc = 0
  Call AddGlobal(5)
  AddGlobal 7
  Call AddGlobal(0)
  TestSubCall = g_acc
End Function
