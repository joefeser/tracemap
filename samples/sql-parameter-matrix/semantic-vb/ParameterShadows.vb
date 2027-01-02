Imports System.Data
Imports System.Data.SqlClient

Namespace ShadowScope
    Public Class SqlParameter
        Public Sub New(name As String, kind As SqlDbType)
        End Sub
    End Class

    Public Class ShadowCollection
        Public Sub Add(name As String, kind As SqlDbType)
        End Sub
    End Class

    Public Class SqlCommand
        Public ReadOnly Parameters As New ShadowCollection()
        Public Sub New(text As String)
        End Sub
        Public Sub ExecuteNonQuery()
        End Sub
    End Class

    Public Class ParameterShadows
        Public Sub PM33b_LocalShadows()
            Dim p = New SqlParameter("@PmShadowCtor", SqlDbType.Int)
            Dim cmd As New SqlCommand("dbo.PmShadowProc")
            cmd.Parameters.Add("@PmShadowAdd", SqlDbType.Int)
            cmd.ExecuteNonQuery()
        End Sub
    End Class
End Namespace
