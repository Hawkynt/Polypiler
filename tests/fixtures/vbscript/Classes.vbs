Option Explicit

Class Counter
  Private m_count
  Public Label
  Private m_items(1)

  Private Sub Class_Initialize()
    m_count = 10
    Label = "init"
    m_items(0) = 1
    m_items(1) = 2
  End Sub

  Public Property Get Value()
    Value = m_count
  End Property

  Public Property Let Value(ByVal v)
    If v < 0 Then Exit Property
    m_count = v
  End Property

  Public Sub Add(ByVal delta)
    m_count = m_count + delta
  End Sub

  Public Function Describe()
    Describe = Me.Label & ":" & CStr(Value + m_items(0) + m_items(1))
  End Function
End Class

Function RunCounter()
  Dim c, c2
  Set c = New Counter
  c.Add 5
  c.Value = 20
  c.Value = -10
  c.Label = "ok"
  Set c2 = c
  Dim same, isNotNull
  same = (c Is c2)
  Set c2 = Nothing
  isNotNull = (Not (c Is Nothing)) And (Nothing Is c2)
  If same And isNotNull Then
    RunCounter = c.Describe() & "=" & CStr(c.Value)
  Else
    RunCounter = "fail"
  End If
End Function
