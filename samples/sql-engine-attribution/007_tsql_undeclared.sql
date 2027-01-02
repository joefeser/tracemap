-- T-SQL shapes with no engine evidence. The unquoted table keeps its structure
-- as engine-unknown evidence; dialect markers record the observed syntax.
CREATE TABLE dbo.lines (Id int IDENTITY(1,1), Name nvarchar(80));
SELECT TOP 10 [Id], [Name] FROM [dbo].[Lines] WITH (NOLOCK);
GO
