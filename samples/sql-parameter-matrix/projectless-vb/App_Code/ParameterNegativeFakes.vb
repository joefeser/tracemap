' Public synthetic projectless negative control: unrelated same-named APIs (PM33a).
Namespace FakeSql
    Public Class SqlParameter
        Public Sub New(name As String, kind As Integer)
        End Sub
    End Class

    Public Class FakeParameterCollection
        Public Sub Add(name As String, kind As Integer)
        End Sub
    End Class

    Public Class SqlCommand
        Public ReadOnly Parameters As New FakeParameterCollection()
        Public Sub New(text As String)
        End Sub
        Public Sub ExecuteNonQuery()
        End Sub
    End Class
End Namespace

Public Class ParameterNegativeFakes
    Public Sub PM33a_UnrelatedSameNamedApi()
        Dim p = New FakeSql.SqlParameter("@PmFake", 1)
        Dim cmd As New FakeSql.SqlCommand("dbo.PmFakeProc")
        cmd.Parameters.Add("@PmFakeAdd", 1)
        cmd.ExecuteNonQuery()
    End Sub
End Class
