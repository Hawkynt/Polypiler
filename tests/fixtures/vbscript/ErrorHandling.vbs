Function SafeDivide(a, b)
  On Error Resume Next
  Dim q
  q = a \ b
  If Err.Number <> 0 Then
    SafeDivide = -1
    Err.Clear
  Else
    SafeDivide = q
  End If
  On Error GoTo 0
End Function

Function CatchCustomRaise()
  On Error Resume Next
  Err.Raise 513, "Test", "boom"
  CatchCustomRaise = CStr(Err.Number) & ":" & Err.Description
End Function

Sub UncaughtRaise()
  Err.Raise 42
End Sub
