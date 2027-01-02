Option Strict Off
Imports System.Data

Public Class ParameterLateBinding
    Public Sub PM33f_LateBinding(lateCmd As Object)
        lateCmd.Parameters.Add("@PmLateBind", SqlDbType.Int)
        lateCmd.ExecuteNonQuery()
    End Sub
End Class
