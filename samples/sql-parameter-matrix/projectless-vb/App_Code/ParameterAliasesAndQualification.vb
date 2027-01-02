Imports System.Data
Imports CmdAlias = System.Data.SqlClient.SqlCommand
Imports ParamAlias = System.Data.SqlClient.SqlParameter
Imports MsSql = Microsoft.Data.SqlClient

' Public synthetic projectless VB alias & qualification fixture (PM22).
Public Class ParameterAliasesAndQualification
    Public Sub PM22_TypeAlias()
        Dim ctorParam = New ParamAlias("@PmAliasParam", SqlDbType.Int)
        Dim cmd As New CmdAlias("dbo.PmAliasProc")
        cmd.Parameters.Add("@PmAliasAdd", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM22_NamespaceAlias()
        Dim cmd As New MsSql.SqlCommand("dbo.PmNsAliasProc")
        cmd.Parameters.Add("@PmNsAliasAdd", SqlDbType.NVarChar, 16)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM22_RelativeQualification()
        Dim cmd As SqlClient.SqlCommand = New SqlClient.SqlCommand("dbo.PmRelativeProc")
        cmd.Parameters.Add("@PmRelativeAdd", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM22_GlobalQualification()
        Dim ctorParam = New Global.System.Data.SqlClient.SqlParameter("@PmGlobalParam", Global.System.Data.SqlDbType.Int)
        Dim cmd As New Global.System.Data.SqlClient.SqlCommand("dbo.PmGlobalProc")
        cmd.Parameters.Add("@PmGlobalAdd", Global.System.Data.SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub
End Class
