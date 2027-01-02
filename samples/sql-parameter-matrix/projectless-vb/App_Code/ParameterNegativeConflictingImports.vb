Imports System.Data
Imports System.Data.SqlClient
Imports Microsoft.Data.SqlClient

' Public synthetic projectless negative control: conflicting provider imports (PM33c).
Public Class ParameterNegativeConflictingImports
    Public Sub PM33c_ConflictingImportsProviders()
        Dim p = New SqlParameter("@PmConflictCtor", SqlDbType.Int)
        Dim cmd As New SqlCommand("dbo.PmConflictProc")
        cmd.Parameters.Add("@PmConflictAdd", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub
End Class
