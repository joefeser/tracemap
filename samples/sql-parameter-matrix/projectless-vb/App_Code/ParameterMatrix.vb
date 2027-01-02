Imports System
Imports System.Collections.Generic
Imports System.Data
Imports System.Data.Common
Imports System.Data.Odbc
Imports System.Data.OleDb
Imports System.Data.SqlClient

' Public synthetic projectless VB App_Code fixture (#865).
' Static extraction only; never execute or open a database connection.
Public Class ParameterMatrixBase
    Protected _baseCmd As SqlCommand
End Class

Public Class ParameterMatrix
    Inherits ParameterMatrixBase

    Private _fieldCmd As SqlCommand

    ' --- Category 1: SqlParameter Constructors (PM01-PM06) ---
    Public Sub PM01_CtorEmpty()
        Dim p As New SqlParameter()
        Dim ignored = p
    End Sub

    Public Sub PM02_CtorNameValue(value As Object)
        Dim p = New SqlParameter("@PmPrivateSentinel", value)
        Dim ignored = p
    End Sub

    Public Sub PM03_CtorNameSqlDbType()
        Dim p = New SqlParameter("@PmNameType", SqlDbType.Int)
        Dim ignored = p
    End Sub

    Public Sub PM04_CtorNameSqlDbTypeSize()
        Dim p = New SqlParameter("@PmNameSize", SqlDbType.NVarChar, 50)
        Dim ignored = p
    End Sub

    Public Sub PM05_CtorObjectInitializer(value As Object)
        Dim p = New SqlParameter("@PmInit", SqlDbType.NVarChar) With {
            .Size = 40,
            .Direction = ParameterDirection.Output,
            .Value = value
        }
        Dim ignored = p
    End Sub

    Public Sub PM06_CtorLaterPropertyAssignments(value As Object)
        Dim p As New SqlParameter()
        p.ParameterName = "@PmLate"
        p.SqlDbType = SqlDbType.Int
        p.Size = 4
        p.Direction = ParameterDirection.Output
        p.Value = value
    End Sub

    ' --- Category 2: Parameters.Add (PM07-PM11) ---
    Public Sub PM07_AddTypedOverload()
        Dim cmd As New SqlCommand("SELECT PmPrivateCol FROM PmPrivateRows WHERE Id = @PmPrivateSentinel")
        cmd.Parameters.Add("@PmPrivateSentinel", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM08_AddTypedWithSize()
        Dim cmd As New SqlCommand("dbo.PmPrivateProc")
        cmd.Parameters.Add("@PmSized", SqlDbType.NVarChar, 64)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM09_AddExistingParameterObject()
        Dim p = New SqlParameter("@PmObj", SqlDbType.Int)
        Dim cmd As New SqlCommand("dbo.PmObjProc")
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM10_AddReturnVarDirection()
        Dim cmd As New SqlCommand("dbo.PmOutProc")
        Dim p = cmd.Parameters.Add("@PmOut", SqlDbType.Int)
        p.Direction = ParameterDirection.Output
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM11_AddReturnVarDirectionAndValue(value As Object)
        Dim cmd As New SqlCommand("dbo.PmInOutProc")
        Dim p = cmd.Parameters.Add("@PmInOut", SqlDbType.Int)
        p.Direction = ParameterDirection.InputOutput
        p.Value = value
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 3: AddWithValue, AddRange, Arrays & Collections (PM12-PM15) ---
    Public Sub PM12_AddWithValue(value As Object)
        Dim cmd As New SqlCommand("dbo.PmWithValProc")
        cmd.Parameters.AddWithValue("@PmKey", value)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM13_AddRangeArrayLiteral()
        Dim cmd As New SqlCommand("dbo.PmRangeLitProc")
        cmd.Parameters.AddRange(New SqlParameter() {
            New SqlParameter("@PmArrA", SqlDbType.Int),
            New SqlParameter("@PmArrB", SqlDbType.VarChar)
        })
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM14_AddRangeArrayVariable()
        Dim arr As SqlParameter() = {New SqlParameter("@PmVarA", SqlDbType.Int)}
        Dim cmd As New SqlCommand("dbo.PmRangeVarProc")
        cmd.Parameters.AddRange(arr)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM15_AddRangeCollectionVariable()
        Dim list As New List(Of SqlParameter)()
        list.Add(New SqlParameter("@PmColA", SqlDbType.Int))
        Dim cmd As New SqlCommand("dbo.PmRangeColProc")
        cmd.Parameters.AddRange(list.ToArray())
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 4: Receiver, Declaration & Block Shapes (PM16-PM21) ---
    Public Sub PM16_ReceiverExplicitLocal()
        Dim cmd As SqlCommand = New SqlCommand("dbo.PmExplicitProc")
        cmd.Parameters.Add("@PmExplicit", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM16_ReceiverAsNew()
        Dim cmd As New SqlCommand("dbo.PmAsNewProc")
        cmd.Parameters.Add("@PmAsNew", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM17_ReceiverInlineCreation(wrapper As Object)
        wrapper.Accept(New SqlParameter("@PmInlineParam", SqlDbType.Int))
        Dim ignored = (New SqlCommand("dbo.PmInlineCmd")).Parameters.Add("@PmInlineCmdParam", SqlDbType.Int)
    End Sub

    Public Sub PM18_ReceiverField()
        _fieldCmd.Parameters.Add("@PmField", SqlDbType.Int)
        _fieldCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM19_ReceiverMethodParameter(cmd As SqlCommand)
        cmd.Parameters.Add("@PmArg", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM20_ReceiverMeAndMyBase()
        Me._fieldCmd.Parameters.Add("@PmMe", SqlDbType.Int)
        Me._fieldCmd.ExecuteNonQuery()
        MyBase._baseCmd.Parameters.Add("@PmMyBase", SqlDbType.Int)
        MyBase._baseCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM21_ReceiverWithBlock()
        Dim cmd As New SqlCommand("dbo.PmWithProc")
        With cmd
            .Parameters.Add("@PmWith", SqlDbType.Int)
            .ExecuteNonQuery()
        End With
    End Sub

    ' --- Category 5: DbCommand/DbParameter & Scoped Provider Families (PM23-PM25) ---
    Public Sub PM23_DbCommandAndDbParameter(cmd As DbCommand)
        Dim p As DbParameter = cmd.CreateParameter()
        p.ParameterName = "@PmDb"
        p.DbType = DbType.Int32
        p.Direction = ParameterDirection.Output
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM24_MicrosoftDataSqlClient()
        Dim standalone = New Global.Microsoft.Data.SqlClient.SqlParameter("@PmMsCtor", SqlDbType.NVarChar, 32)
        Dim cmd As New Global.Microsoft.Data.SqlClient.SqlCommand("dbo.PmMsProc")
        cmd.Parameters.Add("@PmMsAdd", SqlDbType.NVarChar, 32)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM25_ScopedOdbcAndOleDbProviders()
        Dim odbcParam = New OdbcParameter("@PmOdbc", OdbcType.Int)
        Dim odbcCmd As New OdbcCommand("CALL PmOdbcProc(?)")
        odbcCmd.Parameters.Add(odbcParam)
        odbcCmd.ExecuteNonQuery()

        Dim oleParam = New OleDbParameter("@PmOleDb", OleDbType.Integer)
        Dim oleCmd As New OleDbCommand("dbo.PmOleDbProc")
        oleCmd.Parameters.Add(oleParam)
        oleCmd.ExecuteNonQuery()
    End Sub

    ' --- Category 6: Parameter Metadata vs Runtime Values (PM26-PM28) ---
    Public Sub PM26_DirectionsAndEnumTypes()
        Dim cmd As New SqlCommand("dbo.PmDirProc")
        Dim p1 = cmd.Parameters.Add("@PmDirIn", SqlDbType.Int)
        p1.Direction = ParameterDirection.Input
        Dim p2 = cmd.Parameters.Add("@PmDirOut", SqlDbType.Int)
        p2.Direction = ParameterDirection.Output
        Dim p3 = cmd.Parameters.Add("@PmDirInOut", SqlDbType.Int)
        p3.Direction = ParameterDirection.InputOutput
        Dim p4 = cmd.Parameters.Add("@PmDirRet", SqlDbType.Int)
        p4.Direction = ParameterDirection.ReturnValue
        p4.DbType = DbType.Int32
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM27_SizePrecisionScale()
        Dim cmd As New SqlCommand("dbo.PmScaleProc")
        cmd.Parameters.Add("@PmNVar", SqlDbType.NVarChar, 20)
        cmd.Parameters.Add("@PmVar", SqlDbType.VarChar, 20)
        Dim p = cmd.Parameters.Add("@PmDec", SqlDbType.Decimal)
        p.Precision = 10
        p.Scale = 2
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM28_DynamicName(dynamicName As String)
        Dim cmd As New SqlCommand("dbo.PmDynProc")
        cmd.Parameters.Add(dynamicName, SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM28_NullDbNullAndDynamicValue(dynamicVal As Object)
        Dim cmd As New SqlCommand("dbo.PmValProc")
        cmd.Parameters.Add("@PmVal", SqlDbType.NVarChar, 40)
        cmd.Parameters("@PmVal").Value = DBNull.Value
        cmd.Parameters("@PmVal").Value = Nothing
        cmd.Parameters("@PmVal").Value = "PmPrivateValueSentinel"
        cmd.Parameters("@PmVal").Value = dynamicVal
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 7: Wrapper Overloads & Collection Forwarding (PM29) ---
    Public Sub PM29_WrapperOverloadsAndForwarding(wrapper As Object, val As Object)
        Dim arr = New SqlParameter() {New SqlParameter("@PmWrapA", SqlDbType.Int)}
        wrapper.RunWithParameters("dbo.PmWrapProc", arr)
        wrapper.RunWithParameters("SELECT PmPrivateCol FROM PmPrivateRows", arr, CommandType.Text)
        Dim cmd As New SqlCommand("dbo.PmForwardProc")
        wrapper.AppendParameters(cmd.Parameters, "@PmWrapB", val)
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 8: Mutation & Reset Controls (PM30-PM31) ---
    Public Sub PM30_Clear()
        Dim cmd As New SqlCommand("dbo.PmClearProc")
        cmd.Parameters.Add("@PmClear", SqlDbType.Int)
        cmd.Parameters.Clear()
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM30_Remove(p As SqlParameter)
        Dim cmd As New SqlCommand("dbo.PmRemoveProc")
        cmd.Parameters.Add("@PmRemove", SqlDbType.Int)
        cmd.Parameters.Remove(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM30_RemoveAt()
        Dim cmd As New SqlCommand("dbo.PmRemoveAtProc")
        cmd.Parameters.Add("@PmRemoveAt", SqlDbType.Int)
        cmd.Parameters.RemoveAt(0)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM30_ReplaceValue()
        Dim cmd As New SqlCommand("dbo.PmReplaceProc")
        cmd.Parameters.Add("@PmReplace", SqlDbType.Int)
        cmd.Parameters("@PmReplace").Value = 1
        cmd.Parameters("@PmReplace").Value = 2
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_CommandReassign()
        Dim cmd As New SqlCommand("dbo.PmReassignProc")
        cmd.Parameters.Add("@PmReassign", SqlDbType.Int)
        cmd = New SqlCommand("dbo.PmOtherProc")
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_AliasEscape()
        Dim cmd As New SqlCommand("dbo.PmAliasProc")
        Dim escaped = cmd
        cmd.Parameters.Add("@PmAlias", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_Branch(flag As Boolean)
        Dim cmd As New SqlCommand("dbo.PmBranchProc")
        If flag Then
            cmd.Parameters.Add("@PmBranch", SqlDbType.Int)
        End If
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_Loop(count As Integer)
        Dim cmd As New SqlCommand("dbo.PmLoopProc")
        For i As Integer = 0 To count
            cmd.Parameters.Add("@PmLoop", SqlDbType.Int)
        Next
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_UnknownCall()
        Dim cmd As New SqlCommand("dbo.PmUnknownProc")
        cmd.Parameters.Add("@PmUnknown", SqlDbType.Int)
        UnknownHelper(cmd)
        cmd.ExecuteNonQuery()
    End Sub

    Private Sub UnknownHelper(target As Object)
    End Sub

    ' --- Category 9: Repeated Calls & Shared Procedure Roots (PM32) ---
    Public Sub PM32_RootAlpha()
        Dim cmd As New SqlCommand("dbo.PmSharedProc")
        cmd.Parameters.Add("@PmAlpha", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM32_RootBeta()
        Dim cmd As New SqlCommand("dbo.PmSharedProc")
        cmd.Parameters.Add("@PmBeta", SqlDbType.NVarChar, 30)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM32_TwoSequentialCommands()
        Dim firstCmd As New SqlCommand("dbo.PmSeqProc")
        firstCmd.Parameters.Add("@PmFirst", SqlDbType.Int)
        firstCmd.ExecuteNonQuery()

        Dim secondCmd As New SqlCommand("dbo.PmSeqProc")
        secondCmd.Parameters.Add("@PmSecond", SqlDbType.NVarChar, 25)
        secondCmd.ExecuteNonQuery()
    End Sub

    ' --- Category 10: Negative Controls (PM33d-PM33g; PM33a-c in dedicated files) ---
    Public Sub PM33d_UnresolvedFactory(factory As DbProviderFactory)
        Dim cmd = factory.CreateCommand()
        cmd.Parameters.Add("@PmFactory", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM33e_NamedReorderedArguments()
        Dim ctorParam = New SqlParameter(dbType:=SqlDbType.Int, parameterName:="@PmNamedCtor")
        Dim cmd As New SqlCommand("dbo.PmNamedProc")
        cmd.Parameters.Add(sqlDbType:=SqlDbType.Int, parameterName:="@PmNamedAdd")
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM33f_LateBinding(lateCmd As Object)
        lateCmd.Parameters.Add("@PmLateBind", SqlDbType.Int)
        lateCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM33g_InaccessibleWrapperBody(externalWrapper As Object)
        Dim p = New SqlParameter("@PmOpaqueParam", SqlDbType.Int)
        externalWrapper.ExecuteOpaque(New SqlParameter() {p})
    End Sub
End Class
