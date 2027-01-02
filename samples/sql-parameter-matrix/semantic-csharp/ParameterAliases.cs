using System.Data;
using CmdAlias = System.Data.SqlClient.SqlCommand;
using ParamAlias = System.Data.SqlClient.SqlParameter;
using MsCmdAlias = Microsoft.Data.SqlClient.SqlCommand;

namespace SqlParamMatrix.CSharp;

public class ParameterAliases
{
    public void PM22_TypeAlias()
    {
        var ctorParam = new ParamAlias("@PmAliasParam", SqlDbType.Int);
        var cmd = new CmdAlias("dbo.Pm22AliasProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmAliasAdd", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }

    public void PM22_MicrosoftAlias()
    {
        var cmd = new MsCmdAlias("dbo.Pm22NsAliasProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmNsAliasAdd", SqlDbType.NVarChar, 16);
        cmd.ExecuteNonQuery();
    }

    public void PM22_GlobalQualification()
    {
        var cmd = new global::System.Data.SqlClient.SqlCommand("dbo.Pm22GlobalProc");
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.Parameters.Add("@PmGlobalAdd", global::System.Data.SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }
}
