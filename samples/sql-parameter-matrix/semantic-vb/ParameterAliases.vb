Imports System.Data
Imports CmdAlias = System.Data.SqlClient.SqlCommand
Imports ParamAlias = System.Data.SqlClient.SqlParameter
Imports MsSql = Microsoft.Data.SqlClient

Public Class ParameterAliases
    Public Sub PM22_TypeAlias()
        Dim ctorParam = New ParamAlias("@PmAliasParam", SqlDbType.Int)
        Dim cmd As New CmdAlias("dbo.Pm22AliasProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmAliasAdd", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM22_NamespaceAlias()
        Dim cmd As New MsSql.SqlCommand("dbo.Pm22NsAliasProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmNsAliasAdd", SqlDbType.NVarChar, 16)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM22_RelativeQualification()
        Dim cmd As SqlClient.SqlCommand = New SqlClient.SqlCommand("dbo.Pm22RelativeProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmRelativeAdd", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM22_GlobalQualification()
        Dim cmd As New Global.System.Data.SqlClient.SqlCommand("dbo.Pm22GlobalProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmGlobalAdd", Global.System.Data.SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub
End Class
