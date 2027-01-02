Imports System.Data
Imports System.Data.SqlClient

' Compile and scan only. Never execute or open a database connection.
Public Class ParameterWrapper
    Public Sub RunWithParameters(procedureName As String, parameters As SqlParameter())
        RunWithParameters(procedureName, parameters, CommandType.StoredProcedure)
    End Sub

    Public Sub RunWithParameters(commandText As String, parameters As SqlParameter(), commandType As CommandType)
        Dim command As New SqlCommand(commandText)
        command.CommandType = commandType
        command.Parameters.AddRange(parameters)
        command.ExecuteNonQuery()
    End Sub

    Public Sub AppendParameters(collection As SqlParameterCollection, name As String, value As Object)
        collection.AddWithValue(name, value)
    End Sub

    Public Sub ExecuteOpaque(parameters As SqlParameter())
        Dim command As New SqlCommand("dbo.PmOpaqueWrapperProc")
        command.CommandType = CommandType.StoredProcedure
        command.Parameters.AddRange(parameters)
        command.ExecuteNonQuery()
    End Sub
End Class
