using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Data.Odbc;
using System.Data.OleDb;
using System.Data.SqlClient;
using SqlParamMatrix.Wrapper;

// Compile and scan only. Never execute or open a database connection.
namespace SqlParamMatrix.CSharp;

public class ParameterMatrixBase
{
    protected SqlCommand _baseCmd = null;
}

public class ParameterMatrix : ParameterMatrixBase
{
    private SqlCommand _fieldCmd = null;

    // --- Category 1: SqlParameter Constructors (PM01-PM06) ---
    public SqlParameter PM01_CtorEmpty_Standalone()
    {
        return new SqlParameter();
    }

    public void PM01_CtorEmpty_Attached()
    {
        var cmd = new SqlCommand("dbo.Pm01Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = new SqlParameter();
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM02_CtorNameValue(object value)
    {
        var cmd = new SqlCommand("dbo.Pm02Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = new SqlParameter("@PmPrivateSentinel", value);
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM03_CtorNameSqlDbType()
    {
        var cmd = new SqlCommand("dbo.Pm03Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = new SqlParameter("@PmNameType", SqlDbType.Int);
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM04_CtorNameSqlDbTypeSize()
    {
        var cmd = new SqlCommand("dbo.Pm04Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = new SqlParameter("@PmNameSize", SqlDbType.NVarChar, 50);
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM05_CtorObjectInitializer(object value)
    {
        var cmd = new SqlCommand("dbo.Pm05Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = new SqlParameter("@PmInit", SqlDbType.NVarChar)
        {
            Size = 40,
            Direction = ParameterDirection.Output,
            Value = value
        };
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM06_CtorLaterPropertyAssignments(object value)
    {
        var cmd = new SqlCommand("dbo.Pm06Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = new SqlParameter();
        p.ParameterName = "@PmLate";
        p.SqlDbType = SqlDbType.Int;
        p.Size = 4;
        p.Direction = ParameterDirection.Output;
        p.Value = value;
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    // --- Category 2: Parameters.Add (PM07-PM11) ---
    public void PM07_AddTypedOverload()
    {
        var cmd = new SqlCommand("dbo.Pm07Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmTyped", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM08_AddTypedWithSize()
    {
        var cmd = new SqlCommand("dbo.Pm08Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmSized", SqlDbType.NVarChar, 64);
        cmd.ExecuteNonQuery();
    }

    public void PM09_AddExistingParameterObject()
    {
        var p = new SqlParameter("@PmObj", SqlDbType.Int);
        var cmd = new SqlCommand("dbo.Pm09Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM10_AddReturnVarDirection()
    {
        var cmd = new SqlCommand("dbo.Pm10Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = cmd.Parameters.Add("@PmOut", SqlDbType.Int);
        p.Direction = ParameterDirection.Output;
        cmd.ExecuteNonQuery();
    }

    public void PM11_AddReturnVarDirectionAndValue(object value)
    {
        var cmd = new SqlCommand("dbo.Pm11Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = cmd.Parameters.Add("@PmInOut", SqlDbType.Int);
        p.Direction = ParameterDirection.InputOutput;
        p.Value = value;
        cmd.ExecuteNonQuery();
    }

    // --- Category 3: AddWithValue, AddRange, Arrays & Collections (PM12-PM15) ---
    public void PM12_AddWithValue(object value)
    {
        var cmd = new SqlCommand("dbo.Pm12Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.AddWithValue("@PmKey", value);
        cmd.ExecuteNonQuery();
    }

    public void PM13_AddRangeArrayLiteral()
    {
        var cmd = new SqlCommand("dbo.Pm13Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.AddRange(new SqlParameter[]
        {
            new SqlParameter("@PmArrA", SqlDbType.Int),
            new SqlParameter("@PmArrB", SqlDbType.VarChar)
        });
        cmd.ExecuteNonQuery();
    }

    public void PM14_AddRangeArrayVariable()
    {
        SqlParameter[] arr = { new SqlParameter("@PmVarA", SqlDbType.Int) };
        var cmd = new SqlCommand("dbo.Pm14Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.AddRange(arr);
        cmd.ExecuteNonQuery();
    }

    public void PM15_AddRangeCollectionVariable()
    {
        var list = new List<SqlParameter>();
        list.Add(new SqlParameter("@PmColA", SqlDbType.Int));
        var cmd = new SqlCommand("dbo.Pm15Proc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.AddRange(list.ToArray());
        cmd.ExecuteNonQuery();
    }

    // --- Category 4: Receiver, Declaration & Qualification Shapes (PM16-PM20; PM21 N/A in C#) ---
    public void PM16_ReceiverExplicitLocal()
    {
        SqlCommand cmd = new SqlCommand("dbo.Pm16ExplicitProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmExplicit", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM16_ReceiverTargetTypedNew()
    {
        SqlCommand cmd = new("dbo.Pm16AsNewProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmAsNew", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM17_ReceiverInlineCreation()
    {
        _ = new SqlCommand("dbo.Pm17InlineCmd").Parameters.Add("@PmInlineCmdParam", SqlDbType.Int);
        _ = new SqlCommand("dbo.Pm17InlineExec").ExecuteNonQuery();
    }

    public void PM18_ReceiverField()
    {
        _fieldCmd.Parameters.Add("@PmField", SqlDbType.Int);
        _fieldCmd.ExecuteNonQuery();
    }

    public void PM19_ReceiverMethodParameter(SqlCommand cmd)
    {
        cmd.Parameters.Add("@PmArg", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM20_ReceiverThis()
    {
        this._fieldCmd.Parameters.Add("@PmMe", SqlDbType.Int);
        this._fieldCmd.ExecuteNonQuery();
    }

    public void PM20_ReceiverBase()
    {
        base._baseCmd.Parameters.Add("@PmMyBase", SqlDbType.Int);
        base._baseCmd.ExecuteNonQuery();
    }

    // --- Category 5: DbCommand/DbParameter & Scoped Provider Families (PM23-PM25) ---
    public void PM23_DbCommandAndDbParameter(DbCommand cmd)
    {
        DbParameter p = cmd.CreateParameter();
        p.ParameterName = "@PmDb";
        p.DbType = DbType.Int32;
        p.Direction = ParameterDirection.Output;
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM24_MicrosoftDataSqlClient()
    {
        var cmd = new global::Microsoft.Data.SqlClient.SqlCommand("dbo.Pm24MsProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmMsAdd", SqlDbType.NVarChar, 32);
        cmd.ExecuteNonQuery();
    }

    public void PM25_ScopedOdbcProvider()
    {
        var odbcParam = new OdbcParameter("@PmOdbc", OdbcType.Int);
        var odbcCmd = new OdbcCommand("CALL PmOdbcProc(?)");
        odbcCmd.Parameters.Add(odbcParam);
        odbcCmd.ExecuteNonQuery();
    }

    public void PM25_ScopedOleDbProvider()
    {
        var oleParam = new OleDbParameter("@PmOleDb", OleDbType.Integer);
        var oleCmd = new OleDbCommand("dbo.PmOleDbProc");
        oleCmd.Parameters.Add(oleParam);
        oleCmd.ExecuteNonQuery();
    }

    // --- Category 6: Parameter Metadata vs Runtime Values (PM26-PM28) ---
    public void PM26_DirectionsAllFour()
    {
        var cmd = new SqlCommand("dbo.Pm26DirProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p1 = cmd.Parameters.Add("@PmDirIn", SqlDbType.Int);
        p1.Direction = ParameterDirection.Input;
        var p2 = cmd.Parameters.Add("@PmDirOut", SqlDbType.Int);
        p2.Direction = ParameterDirection.Output;
        var p3 = cmd.Parameters.Add("@PmDirInOut", SqlDbType.Int);
        p3.Direction = ParameterDirection.InputOutput;
        var p4 = cmd.Parameters.Add("@PmDirRet", SqlDbType.Int);
        p4.Direction = ParameterDirection.ReturnValue;
        cmd.ExecuteNonQuery();
    }

    public void PM26_DbTypePropertyAssignment()
    {
        var cmd = new SqlCommand("dbo.Pm26DbTypeProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = cmd.Parameters.Add("@PmDbType", SqlDbType.Int);
        p.DbType = DbType.Int64;
        cmd.ExecuteNonQuery();
    }

    public void PM27_SizeNVarCharAndVarChar()
    {
        var cmd = new SqlCommand("dbo.Pm27SizeProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmNVar", SqlDbType.NVarChar, 20);
        cmd.Parameters.Add("@PmVar", SqlDbType.VarChar, 20);
        cmd.ExecuteNonQuery();
    }

    public void PM27_PrecisionAndScale()
    {
        var cmd = new SqlCommand("dbo.Pm27ScaleProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = cmd.Parameters.Add("@PmDec", SqlDbType.Decimal);
        p.Precision = 10;
        p.Scale = 2;
        cmd.ExecuteNonQuery();
    }

    public void PM28_DynamicName(string dynamicName)
    {
        var cmd = new SqlCommand("dbo.Pm28DynNameProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add(dynamicName, SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM28_NullDbNullAndDynamicValue(object dynamicVal)
    {
        var cmd = new SqlCommand("dbo.Pm28ValProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p1 = cmd.Parameters.Add("@PmDbNull", SqlDbType.NVarChar, 40);
        p1.Direction = ParameterDirection.Input;
        p1.Value = DBNull.Value;
        var p2 = cmd.Parameters.Add("@PmNull", SqlDbType.NVarChar, 40);
        p2.Value = null;
        var p3 = cmd.Parameters.Add("@PmDynVal", SqlDbType.NVarChar, 40);
        p3.Value = dynamicVal;
        cmd.ExecuteNonQuery();
    }

    // --- Category 7: Wrapper Overloads & Collection Forwarding (PM29) ---
    public void PM29_WrapperOverloadsAndForwarding(ParameterWrapper wrapper, object val)
    {
        var arr = new SqlParameter[] { new SqlParameter("@PmWrapA", SqlDbType.Int) };
        wrapper.RunWithParameters("dbo.PmWrapProc", arr);
        wrapper.RunWithParameters("SELECT 1", arr, CommandType.Text);
        var cmd = new SqlCommand("dbo.PmForwardProc");
        cmd.CommandType = CommandType.StoredProcedure;
        wrapper.AppendParameters(cmd.Parameters, "@PmWrapB", val);
        cmd.ExecuteNonQuery();
    }

    // --- Category 8: Mutation & Reset Controls (PM30-PM31) ---
    public void PM30_Clear()
    {
        var cmd = new SqlCommand("dbo.Pm30ClearProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmClear", SqlDbType.Int);
        cmd.Parameters.Clear();
        cmd.ExecuteNonQuery();
    }

    public void PM30_Remove(SqlParameter p)
    {
        var cmd = new SqlCommand("dbo.Pm30RemoveProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmRemove", SqlDbType.Int);
        cmd.Parameters.Remove(p);
        cmd.ExecuteNonQuery();
    }

    public void PM30_RemoveAt()
    {
        var cmd = new SqlCommand("dbo.Pm30RemoveAtProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmRemoveAt", SqlDbType.Int);
        cmd.Parameters.RemoveAt(0);
        cmd.ExecuteNonQuery();
    }

    public void PM30_ReplaceIndexedValue()
    {
        var cmd = new SqlCommand("dbo.Pm30ReplaceProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmReplace", SqlDbType.Int);
        cmd.Parameters["@PmReplace"].Value = 1;
        cmd.Parameters["@PmReplace"].Value = 2;
        cmd.ExecuteNonQuery();
    }

    public void PM31_CommandReassign()
    {
        var cmd = new SqlCommand("dbo.Pm31ReassignProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmReassign", SqlDbType.Int);
        cmd = new SqlCommand("dbo.Pm31OtherProc");
        cmd.ExecuteNonQuery();
    }

    public void PM31_ParameterReassign()
    {
        var cmd = new SqlCommand("dbo.Pm31ParamReassignProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var p = cmd.Parameters.Add("@PmParamReassign", SqlDbType.Int);
        p = new SqlParameter();
        cmd.ExecuteNonQuery();
    }

    public void PM31_CommandAliasEscape()
    {
        var cmd = new SqlCommand("dbo.Pm31AliasProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var escaped = cmd;
        cmd.Parameters.Add("@PmAlias", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM31_CollectionAliasEscape()
    {
        var cmd = new SqlCommand("dbo.Pm31ColAliasProc");
        cmd.CommandType = CommandType.StoredProcedure;
        var col = cmd.Parameters;
        cmd.Parameters.Add("@PmColAlias", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM31_Branch(bool flag)
    {
        var cmd = new SqlCommand("dbo.Pm31BranchProc");
        cmd.CommandType = CommandType.StoredProcedure;
        if (flag)
        {
            cmd.Parameters.Add("@PmBranch", SqlDbType.Int);
        }
        cmd.ExecuteNonQuery();
    }

    public void PM31_Loop(int count)
    {
        var cmd = new SqlCommand("dbo.Pm31LoopProc");
        cmd.CommandType = CommandType.StoredProcedure;
        for (var i = 0; i < count; i++)
        {
            cmd.Parameters.Add("@PmLoop", SqlDbType.Int);
        }
        cmd.ExecuteNonQuery();
    }

    public void PM31_UnknownCall()
    {
        var cmd = new SqlCommand("dbo.Pm31UnknownProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmUnknown", SqlDbType.Int);
        UnknownHelper(cmd);
        cmd.ExecuteNonQuery();
    }

    private static void UnknownHelper(object target) { }

    // --- Category 9: Repeated Calls & Shared Procedure Roots (PM32) ---
    public void PM32_RootAlpha()
    {
        var cmd = new SqlCommand("dbo.PmSharedProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmAlpha", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM32_RootBeta()
    {
        var cmd = new SqlCommand("dbo.PmSharedProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmBeta", SqlDbType.NVarChar, 30);
        cmd.ExecuteNonQuery();
    }

    public void PM32_TwoSequentialCommands()
    {
        var firstCmd = new SqlCommand("dbo.PmSeqProc");
        firstCmd.CommandType = CommandType.StoredProcedure;
        firstCmd.Parameters.Add("@PmFirst", SqlDbType.Int);
        firstCmd.ExecuteNonQuery();

        var secondCmd = new SqlCommand("dbo.PmSeqProc");
        secondCmd.CommandType = CommandType.StoredProcedure;
        secondCmd.Parameters.Add("@PmSecond", SqlDbType.NVarChar, 25);
        secondCmd.ExecuteNonQuery();
    }

    // --- Category 10: Negative Controls (PM33a, PM33d, PM33e, PM33f, PM33g) ---
    public void PM33a_UnrelatedSameNamedApi()
    {
        var p = new FakeSql.SqlParameter("@PmFake", 1);
        var cmd = new FakeSql.SqlCommand("dbo.PmFakeProc");
        cmd.Parameters.Add("@PmFakeAdd", 1);
        cmd.ExecuteNonQuery();
    }

    public void PM33d_UnresolvedFactory(DbProviderFactory factory)
    {
        var cmd = factory.CreateCommand();
        var p = cmd.CreateParameter();
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }

    public void PM33e_NamedReorderedArguments()
    {
        var cmd = new SqlCommand("dbo.Pm33eNamedProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add(sqlDbType: SqlDbType.Int, parameterName: "@PmNamedAdd");
        cmd.ExecuteNonQuery();
    }

    public void PM33f_LateBinding(dynamic lateCmd)
    {
        lateCmd.Parameters.Add("@PmLateBind", SqlDbType.Int);
        lateCmd.ExecuteNonQuery();
    }

    public void PM33g_InaccessibleWrapperBody(ParameterWrapper wrapper)
    {
        var p = new SqlParameter("@PmOpaqueParam", SqlDbType.Int);
        wrapper.ExecuteOpaque(new[] { p });
    }
}
