Imports System
Imports System.Collections.Generic
Imports System.Data
Imports System.Data.Common
Imports System.Data.Odbc
Imports System.Data.OleDb
Imports System.Data.SqlClient
Imports SqlParamMatrix.Wrapper

' Compile and scan only. Never execute or open a database connection.
Public Class ParameterMatrixBase
    Protected _baseCmd As SqlCommand
End Class

Public Class ParameterMatrix
    Inherits ParameterMatrixBase

    Private _fieldCmd As SqlCommand

    ' --- Category 1: SqlParameter Constructors (PM01-PM06) ---
    Public Function PM01_CtorEmpty_Standalone() As SqlParameter
        Return New SqlParameter()
    End Function

    Public Sub PM01_CtorEmpty_Attached()
        Dim cmd As New SqlCommand("dbo.Pm01Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p As New SqlParameter()
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM02_CtorNameValue(value As Object)
        Dim cmd As New SqlCommand("dbo.Pm02Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = New SqlParameter("@PmPrivateSentinel", value)
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM03_CtorNameSqlDbType()
        Dim cmd As New SqlCommand("dbo.Pm03Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = New SqlParameter("@PmNameType", SqlDbType.Int)
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM04_CtorNameSqlDbTypeSize()
        Dim cmd As New SqlCommand("dbo.Pm04Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = New SqlParameter("@PmNameSize", SqlDbType.NVarChar, 50)
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM05_CtorObjectInitializer(value As Object)
        Dim cmd As New SqlCommand("dbo.Pm05Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = New SqlParameter("@PmInit", SqlDbType.NVarChar) With {
            .Size = 40,
            .Direction = ParameterDirection.Output,
            .Value = value
        }
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM06_CtorLaterPropertyAssignments(value As Object)
        Dim cmd As New SqlCommand("dbo.Pm06Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p As New SqlParameter()
        p.ParameterName = "@PmLate"
        p.SqlDbType = SqlDbType.Int
        p.Size = 4
        p.Direction = ParameterDirection.Output
        p.Value = value
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 2: Parameters.Add (PM07-PM11) ---
    Public Sub PM07_AddTypedOverload()
        Dim cmd As New SqlCommand("dbo.Pm07Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmTyped", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM08_AddTypedWithSize()
        Dim cmd As New SqlCommand("dbo.Pm08Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmSized", SqlDbType.NVarChar, 64)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM09_AddExistingParameterObject()
        Dim p = New SqlParameter("@PmObj", SqlDbType.Int)
        Dim cmd As New SqlCommand("dbo.Pm09Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM10_AddReturnVarDirection()
        Dim cmd As New SqlCommand("dbo.Pm10Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = cmd.Parameters.Add("@PmOut", SqlDbType.Int)
        p.Direction = ParameterDirection.Output
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM11_AddReturnVarDirectionAndValue(value As Object)
        Dim cmd As New SqlCommand("dbo.Pm11Proc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = cmd.Parameters.Add("@PmInOut", SqlDbType.Int)
        p.Direction = ParameterDirection.InputOutput
        p.Value = value
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 3: AddWithValue, AddRange, Arrays & Collections (PM12-PM15) ---
    Public Sub PM12_AddWithValue(value As Object)
        Dim cmd As New SqlCommand("dbo.Pm12Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.AddWithValue("@PmKey", value)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM13_AddRangeArrayLiteral()
        Dim cmd As New SqlCommand("dbo.Pm13Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.AddRange(New SqlParameter() {
            New SqlParameter("@PmArrA", SqlDbType.Int),
            New SqlParameter("@PmArrB", SqlDbType.VarChar)
        })
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM14_AddRangeArrayVariable()
        Dim arr As SqlParameter() = {New SqlParameter("@PmVarA", SqlDbType.Int)}
        Dim cmd As New SqlCommand("dbo.Pm14Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.AddRange(arr)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM15_AddRangeCollectionVariable()
        Dim list As New List(Of SqlParameter)()
        list.Add(New SqlParameter("@PmColA", SqlDbType.Int))
        Dim cmd As New SqlCommand("dbo.Pm15Proc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.AddRange(list.ToArray())
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 4: Receiver, Declaration & Block Shapes (PM16-PM21) ---
    Public Sub PM16_ReceiverExplicitLocal()
        Dim cmd As SqlCommand = New SqlCommand("dbo.Pm16ExplicitProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmExplicit", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM16_ReceiverAsNew()
        Dim cmd As New SqlCommand("dbo.Pm16AsNewProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmAsNew", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM17_ReceiverInlineCreation()
        Dim ignored = (New SqlCommand("dbo.Pm17InlineCmd")).Parameters.Add("@PmInlineCmdParam", SqlDbType.Int)
        Dim inlineExec = (New SqlCommand("dbo.Pm17InlineExec")).ExecuteNonQuery()
    End Sub

    Public Sub PM18_ReceiverField()
        _fieldCmd.Parameters.Add("@PmField", SqlDbType.Int)
        _fieldCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM19_ReceiverMethodParameter(cmd As SqlCommand)
        cmd.Parameters.Add("@PmArg", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM20_ReceiverMe()
        Me._fieldCmd.Parameters.Add("@PmMe", SqlDbType.Int)
        Me._fieldCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM20_ReceiverMyBase()
        MyBase._baseCmd.Parameters.Add("@PmMyBase", SqlDbType.Int)
        MyBase._baseCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM21_ReceiverWithBlock()
        Dim cmd As New SqlCommand("dbo.Pm21Proc")
        cmd.CommandType = CommandType.StoredProcedure
        With cmd
            .Parameters.Add("@PmWith", SqlDbType.Int)
        End With
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM21_ReceiverWithParameterBlock()
        Dim cmd As New SqlCommand("dbo.Pm21ParamProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = cmd.Parameters.Add("@PmWithParam", SqlDbType.Int)
        With p
            .Direction = ParameterDirection.Output
        End With
        cmd.ExecuteNonQuery()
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
        Dim cmd As New Global.Microsoft.Data.SqlClient.SqlCommand("dbo.Pm24MsProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmMsAdd", SqlDbType.NVarChar, 32)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM25_ScopedOdbcProvider()
        Dim odbcParam = New OdbcParameter("@PmOdbc", OdbcType.Int)
        Dim odbcCmd As New OdbcCommand("CALL PmOdbcProc(?)")
        odbcCmd.Parameters.Add(odbcParam)
        odbcCmd.ExecuteNonQuery()
    End Sub

    Public Sub PM25_ScopedOleDbProvider()
        Dim oleParam = New OleDbParameter("@PmOleDb", OleDbType.Integer)
        Dim oleCmd As New OleDbCommand("dbo.PmOleDbProc")
        oleCmd.Parameters.Add(oleParam)
        oleCmd.ExecuteNonQuery()
    End Sub

    ' --- Category 6: Parameter Metadata vs Runtime Values (PM26-PM28) ---
    Public Sub PM26_DirectionsAllFour()
        Dim cmd As New SqlCommand("dbo.Pm26DirProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p1 = cmd.Parameters.Add("@PmDirIn", SqlDbType.Int)
        p1.Direction = ParameterDirection.Input
        Dim p2 = cmd.Parameters.Add("@PmDirOut", SqlDbType.Int)
        p2.Direction = ParameterDirection.Output
        Dim p3 = cmd.Parameters.Add("@PmDirInOut", SqlDbType.Int)
        p3.Direction = ParameterDirection.InputOutput
        Dim p4 = cmd.Parameters.Add("@PmDirRet", SqlDbType.Int)
        p4.Direction = ParameterDirection.ReturnValue
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM26_DbTypePropertyAssignment()
        Dim cmd As New SqlCommand("dbo.Pm26DbTypeProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = cmd.Parameters.Add("@PmDbType", SqlDbType.Int)
        p.DbType = DbType.Int64
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM27_SizeNVarCharAndVarChar()
        Dim cmd As New SqlCommand("dbo.Pm27SizeProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmNVar", SqlDbType.NVarChar, 20)
        cmd.Parameters.Add("@PmVar", SqlDbType.VarChar, 20)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM27_PrecisionAndScale()
        Dim cmd As New SqlCommand("dbo.Pm27ScaleProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = cmd.Parameters.Add("@PmDec", SqlDbType.Decimal)
        p.Precision = 10
        p.Scale = 2
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM28_DynamicName(dynamicName As String)
        Dim cmd As New SqlCommand("dbo.Pm28DynNameProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add(dynamicName, SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM28_NullDbNullAndDynamicValue(dynamicVal As Object)
        Dim cmd As New SqlCommand("dbo.Pm28ValProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p1 = cmd.Parameters.Add("@PmDbNull", SqlDbType.NVarChar, 40)
        p1.Direction = ParameterDirection.Input
        p1.Value = DBNull.Value
        Dim p2 = cmd.Parameters.Add("@PmNull", SqlDbType.NVarChar, 40)
        p2.Value = Nothing
        Dim p3 = cmd.Parameters.Add("@PmDynVal", SqlDbType.NVarChar, 40)
        p3.Value = dynamicVal
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 7: Wrapper Overloads & Collection Forwarding (PM29) ---
    Public Sub PM29_WrapperOverloadsAndForwarding(wrapper As ParameterWrapper, val As Object)
        Dim arr = New SqlParameter() {New SqlParameter("@PmWrapA", SqlDbType.Int)}
        wrapper.RunWithParameters("dbo.PmWrapProc", arr)
        wrapper.RunWithParameters("SELECT 1", arr, CommandType.Text)
        Dim cmd As New SqlCommand("dbo.PmForwardProc")
        cmd.CommandType = CommandType.StoredProcedure
        wrapper.AppendParameters(cmd.Parameters, "@PmWrapB", val)
        cmd.ExecuteNonQuery()
    End Sub

    ' --- Category 8: Mutation & Reset Controls (PM30-PM31) ---
    Public Sub PM30_Clear()
        Dim cmd As New SqlCommand("dbo.Pm30ClearProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmClear", SqlDbType.Int)
        cmd.Parameters.Clear()
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM30_Remove(p As SqlParameter)
        Dim cmd As New SqlCommand("dbo.Pm30RemoveProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmRemove", SqlDbType.Int)
        cmd.Parameters.Remove(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM30_RemoveAt()
        Dim cmd As New SqlCommand("dbo.Pm30RemoveAtProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmRemoveAt", SqlDbType.Int)
        cmd.Parameters.RemoveAt(0)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM30_ReplaceIndexedValue()
        Dim cmd As New SqlCommand("dbo.Pm30ReplaceProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmReplace", SqlDbType.Int)
        cmd.Parameters("@PmReplace").Value = 1
        cmd.Parameters("@PmReplace").Value = 2
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_CommandReassign()
        Dim cmd As New SqlCommand("dbo.Pm31ReassignProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmReassign", SqlDbType.Int)
        cmd = New SqlCommand("dbo.Pm31OtherProc")
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_ParameterReassign()
        Dim cmd As New SqlCommand("dbo.Pm31ParamReassignProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim p = cmd.Parameters.Add("@PmParamReassign", SqlDbType.Int)
        p = New SqlParameter()
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_CommandAliasEscape()
        Dim cmd As New SqlCommand("dbo.Pm31AliasProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim escaped = cmd
        cmd.Parameters.Add("@PmAlias", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_CollectionAliasEscape()
        Dim cmd As New SqlCommand("dbo.Pm31ColAliasProc")
        cmd.CommandType = CommandType.StoredProcedure
        Dim col = cmd.Parameters
        cmd.Parameters.Add("@PmColAlias", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_Branch(flag As Boolean)
        Dim cmd As New SqlCommand("dbo.Pm31BranchProc")
        cmd.CommandType = CommandType.StoredProcedure
        If flag Then
            cmd.Parameters.Add("@PmBranch", SqlDbType.Int)
        End If
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_Loop(count As Integer)
        Dim cmd As New SqlCommand("dbo.Pm31LoopProc")
        cmd.CommandType = CommandType.StoredProcedure
        For i As Integer = 0 To count
            cmd.Parameters.Add("@PmLoop", SqlDbType.Int)
        Next
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM31_UnknownCall()
        Dim cmd As New SqlCommand("dbo.Pm31UnknownProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmUnknown", SqlDbType.Int)
        UnknownHelper(cmd)
        cmd.ExecuteNonQuery()
    End Sub

    Private Sub UnknownHelper(target As Object)
    End Sub

    ' --- Category 9: Repeated Calls & Shared Procedure Roots (PM32) ---
    Public Sub PM32_RootAlpha()
        Dim cmd As New SqlCommand("dbo.PmSharedProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmAlpha", SqlDbType.Int)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM32_RootBeta()
        Dim cmd As New SqlCommand("dbo.PmSharedProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add("@PmBeta", SqlDbType.NVarChar, 30)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM32_TwoSequentialCommands()
        Dim firstCmd As New SqlCommand("dbo.PmSeqProc")
        firstCmd.CommandType = CommandType.StoredProcedure
        firstCmd.Parameters.Add("@PmFirst", SqlDbType.Int)
        firstCmd.ExecuteNonQuery()

        Dim secondCmd As New SqlCommand("dbo.PmSeqProc")
        secondCmd.CommandType = CommandType.StoredProcedure
        secondCmd.Parameters.Add("@PmSecond", SqlDbType.NVarChar, 25)
        secondCmd.ExecuteNonQuery()
    End Sub

    ' --- Category 10: Negative Controls (PM33a, PM33d, PM33e, PM33g) ---
    Public Sub PM33a_UnrelatedSameNamedApi()
        Dim p = New FakeSql.SqlParameter("@PmFake", 1)
        Dim cmd As New FakeSql.SqlCommand("dbo.PmFakeProc")
        cmd.Parameters.Add("@PmFakeAdd", 1)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM33d_UnresolvedFactory(factory As DbProviderFactory)
        Dim cmd = factory.CreateCommand()
        Dim p = cmd.CreateParameter()
        cmd.Parameters.Add(p)
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM33e_NamedReorderedArguments()
        Dim cmd As New SqlCommand("dbo.Pm33eNamedProc")
        cmd.CommandType = CommandType.StoredProcedure
        cmd.Parameters.Add(sqlDbType:=SqlDbType.Int, parameterName:="@PmNamedAdd")
        cmd.ExecuteNonQuery()
    End Sub

    Public Sub PM33g_InaccessibleWrapperBody(wrapper As ParameterWrapper)
        Dim p = New SqlParameter("@PmOpaqueParam", SqlDbType.Int)
        wrapper.ExecuteOpaque(New SqlParameter() {p})
    End Sub
End Class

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
