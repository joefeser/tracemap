using System.Data;
using System.Data.SqlClient;

namespace SqlParamMatrix.CSharp.ShadowScope;

public class SqlParameter
{
    public SqlParameter(string name, SqlDbType kind) { }
}

public class ShadowCollection
{
    public void Add(string name, SqlDbType kind) { }
}

public class SqlCommand
{
    public ShadowCollection Parameters { get; } = new ShadowCollection();
    public SqlCommand(string text) { }
    public void ExecuteNonQuery() { }
}

public class ParameterShadows
{
    public void PM33b_LocalShadows()
    {
        var p = new SqlParameter("@PmShadowCtor", SqlDbType.Int);
        var cmd = new SqlCommand("dbo.PmShadowProc");
        cmd.Parameters.Add("@PmShadowAdd", SqlDbType.Int);
        cmd.ExecuteNonQuery();
    }
}
