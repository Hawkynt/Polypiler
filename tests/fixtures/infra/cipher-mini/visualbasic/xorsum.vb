' A stand-in for the translation of algorithms/checksum/xorsum.js to Visual Basic .NET, written by hand
' in the form the backend gives classes, for the tests of cipher kat (#3238). Take, limit and width are
' not of the algorithm: they take the kinds of value the vectors of the corpus record. level2 is the
' property level and setMark2 the method setMark, which the backend writes with a number after them, as a
' base class has Level and SetMark.

Option Explicit On
Option Strict On
Option Infer On
Option Compare Binary

Public Module xorsum

    Private ReadOnly Tables As Integer() = New Integer() {1, 2, 3}
    Private Algorithms As System.Collections.Generic.List(Of Algorithm) = New System.Collections.Generic.List(Of Algorithm)()

    Sub New()
        Algorithms.Add(New XorSum2("XorSum-0", 0))
        Algorithms.Add(New XorSum2("XorSum-7", 7))
    End Sub

    Public Class Algorithm
        Public name As String

        Public Overridable Function CreateInstance(ByVal isInverse As Boolean) As XorSumInstance
            Throw New System.Exception("CreateInstance() not implemented")
        End Function
    End Class

    Public NotInheritable Class XorSum2
        Inherits Algorithm

        Public seed As Integer

        Public Sub New(ByVal name As String, ByVal seed As Integer)
            Me.name = name
            Me.seed = seed
        End Sub

        Public Overrides Function CreateInstance(ByVal isInverse As Boolean) As XorSumInstance
            Return New XorSumInstance(Me)
        End Function
    End Class

    Public Class Hash
        Public Level As Integer

        Public Sub SetMark(ByVal value As Integer)
            Throw New System.Exception("not this one")
        End Sub
    End Class

    Public NotInheritable Class XorSumInstance
        Inherits Hash

        Public input As System.Collections.Generic.List(Of Byte) = New System.Collections.Generic.List(Of Byte)()
        Public seed As Integer
        Public key As Integer
        Public Property limit As Byte
        Public Property level2 As Integer
        Private _width As Integer

        Public Sub New(ByVal algorithm As XorSum2)
            Me.seed = algorithm.seed
        End Sub

        Public ReadOnly Property width As Integer
            Get
                Return Me._width
            End Get
        End Property

        Public Sub set_width(ByVal value As Double)
            Me._width = CInt(value)
        End Sub

        Public Sub setKey(ByVal key As Integer)
            Me.key = key And 255
        End Sub

        Public Sub Take(ByVal bytes As Byte(), ByVal list As System.Collections.Generic.List(Of Byte), ByVal real As Double, ByVal big As System.Numerics.BigInteger, ByVal text As String)
            Me.key = CInt(bytes(0)) + CInt(list(1)) + CInt(real * 2.0R) + CInt(big Mod 256) + text.Length
        End Sub

        Public Sub setMark2(ByVal value As Integer)
            Me.level2 = value
        End Sub

        Public Sub Explode()
            Throw New System.Exception("boom")
        End Sub

        Public Sub Feed(ByVal data As Byte())
            Me.input.AddRange(data)
        End Sub

        Public Function Result() As Integer()
            Dim sum As Integer = Me.seed Xor Me.key Xor CInt(Me.limit) Xor Me.width Xor Me.level2
            For Each item As Byte In Me.input
                sum = (sum Xor CInt(item)) And 255
            Next
            Return New Integer() {sum}
        End Function
    End Class

End Module
