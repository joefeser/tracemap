namespace FakeSql;

public class SqlParameter
{
    public SqlParameter(string name, int kind) { }
}

public class FakeParameterCollection
{
    public void Add(string name, int kind) { }
}

public class SqlCommand
{
    public FakeParameterCollection Parameters { get; } = new FakeParameterCollection();
    public SqlCommand(string text) { }
    public void ExecuteNonQuery() { }
}
