using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.Data.Sqlite;
using TraceMap.Cli;
using TraceMap.Core;
using TraceMap.Reporting;
using Xunit.Abstractions;

namespace TraceMap.Tests;

public sealed class SqlParameterMatrixFixture : IDisposable
{
    private readonly TempDirectory temp = new();

    public string RepoRoot { get; }
    public string SampleRoot { get; }
    public string ProjectlessRoot { get; }
    public string WrapperDll { get; }
    public string SemanticVbDll { get; }
    public string SemanticCSharpDll { get; }

    public ScanResult ProjectlessScan { get; }
    public string ProjectlessReport { get; }
    public ScanResult SemanticVbScan { get; }
    public ScanResult SemanticCSharpScan { get; }
    public ScanResult AdmittedIlVbScan { get; }
    public ScanResult AdmittedIlCSharpScan { get; }
    public ScanResult AdmittedIlWrapperScan { get; }

    public SqlParameterMatrixFixture()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
        RepoRoot = dir!.FullName;
        SampleRoot = Path.Combine(RepoRoot, "samples", "sql-parameter-matrix");
        ProjectlessRoot = Path.Combine(SampleRoot, "projectless-vb");

        var config = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        WrapperDll = Path.Combine(SampleRoot, "wrapper-library", "bin", config, "net472", "ParameterWrapperLibrary.dll");
        SemanticVbDll = Path.Combine(SampleRoot, "semantic-vb", "bin", config, "net472", "SqlParamMatrix.Vb.dll");
        SemanticCSharpDll = Path.Combine(SampleRoot, "semantic-csharp", "bin", config, "net472", "SqlParamMatrix.CSharp.dll");

        ProjectlessScan = ScanEngine.Scan(new ScanOptions(ProjectlessRoot, Path.Combine(temp.Path, "projectless-vb")));
        ProjectlessReport = MarkdownReportWriter.Build(ProjectlessScan);

        var semanticVbProj = Path.Combine(SampleRoot, "semantic-vb", "SqlParamMatrix.Vb.vbproj");
        SemanticVbScan = ScanEngine.Scan(new ScanOptions(
            SampleRoot,
            Path.Combine(temp.Path, "semantic-vb"),
            ProjectPaths: [semanticVbProj]));

        var semanticCsProj = Path.Combine(SampleRoot, "semantic-csharp", "SqlParamMatrix.CSharp.csproj");
        SemanticCSharpScan = ScanEngine.Scan(new ScanOptions(
            SampleRoot,
            Path.Combine(temp.Path, "semantic-csharp"),
            ProjectPaths: [semanticCsProj]));

        var emptyRoot = Path.Combine(temp.Path, "compiled-empty");
        Directory.CreateDirectory(emptyRoot);
        File.WriteAllText(Path.Combine(emptyRoot, "README.md"), "Public compiled-only SQL parameter matrix scan root.");
        WebFormsWizardNativeTests.InitGit(emptyRoot);

        AdmittedIlVbScan = ScanEngine.Scan(new ScanOptions(
            emptyRoot,
            Path.Combine(temp.Path, "il-vb"),
            CompiledInputPaths: [SemanticVbDll, WrapperDll],
            IlBodyEvidence: true) { CompiledOnly = true });

        AdmittedIlCSharpScan = ScanEngine.Scan(new ScanOptions(
            emptyRoot,
            Path.Combine(temp.Path, "il-csharp"),
            CompiledInputPaths: [SemanticCSharpDll, WrapperDll],
            IlBodyEvidence: true) { CompiledOnly = true });

        AdmittedIlWrapperScan = ScanEngine.Scan(new ScanOptions(
            emptyRoot,
            Path.Combine(temp.Path, "il-wrapper"),
            CompiledInputPaths: [WrapperDll],
            IlBodyEvidence: true) { CompiledOnly = true });
    }

    public CodeFact[] ProjectlessParams(string methodName) =>
        ProjectlessScan.Facts.Where(f =>
            f.FactType == FactTypes.DatabaseParameterCandidate
            && HasMethod(f.SourceSymbol, methodName)).OrderBy(f => f.Evidence.StartLine).ToArray();

    public CodeFact[] ProjectlessOps(string methodName) =>
        ProjectlessScan.Facts.Where(f =>
            f.FactType == FactTypes.DatabaseOperationCandidate
            && HasMethod(f.SourceSymbol, methodName)).OrderBy(f => f.Evidence.StartLine).ToArray();

    public CodeFact[] ProjectlessCalls(string methodName) =>
        ProjectlessScan.Facts.Where(f =>
            f.FactType == FactTypes.CallEdge
            && HasMethod(f.SourceSymbol, methodName)).OrderBy(f => f.Evidence.StartLine).ToArray();

    public CodeFact[] SemanticOps(ScanResult scan, string methodName) =>
        scan.Facts.Where(f =>
            f.FactType == FactTypes.DatabaseOperationCandidate
            && f.EvidenceTier == EvidenceTiers.Tier1Semantic
            && HasMethod(f.SourceSymbol, methodName)).OrderBy(f => f.Evidence.StartLine).ToArray();

    public CodeFact[] IlCalls(ScanResult scan, string methodName) =>
        scan.Facts.Where(f =>
            f.FactType == FactTypes.ManagedIlCallObserved
            && f.TargetSymbol?.Contains($"method:{methodName.Length}:{methodName}|", StringComparison.Ordinal) == true)
            .OrderBy(f => f.FactId, StringComparer.Ordinal).ToArray();

    public CodeFact[] IlCommandGaps(ScanResult scan, string methodName) =>
        scan.Facts.Where(f =>
            f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DotNetIlCommandBinding
            && f.TargetSymbol?.Contains($"method:{methodName.Length}:{methodName}|", StringComparison.Ordinal) == true).ToArray();

    public CodeFact[] IlCommandBindings(ScanResult scan, string methodName) =>
        scan.Facts.Where(f =>
            f.FactType == FactTypes.ManagedIlDatabaseCommandCandidate
            && f.TargetSymbol?.Contains($"method:{methodName.Length}:{methodName}|", StringComparison.Ordinal) == true).ToArray();

    public static SqlServerCallState ParameterState(CodeFact op) =>
        SqlServerSchemaEvidence.Read<SqlServerCallState>(op.Properties["sqlServerParameterState"]);

    private static bool HasMethod(string? sourceSymbol, string methodName) =>
        sourceSymbol is not null
        && (sourceSymbol.EndsWith("." + methodName, StringComparison.Ordinal)
            || sourceSymbol.Contains("." + methodName + "(", StringComparison.Ordinal)
            || sourceSymbol.Equals(methodName, StringComparison.Ordinal));

    public void Dispose() => temp.Dispose();
}

public sealed class SqlParameterCoverageMatrixTests(SqlParameterMatrixFixture fx, ITestOutputHelper output)
    : IClassFixture<SqlParameterMatrixFixture>
{
    private ScanResult[] SemanticScans => [fx.SemanticVbScan, fx.SemanticCSharpScan];
    private ScanResult[] AdmittedIlScans => [fx.AdmittedIlVbScan, fx.AdmittedIlCSharpScan];

    private void AssertSemanticBuildsSucceeded()
    {
        // Both semantic scans must load and emit Tier1Semantic facts without falling back to syntax-only extraction.
        // Note: semantic-vb intentionally contains ParameterLateBinding.vb (PM33f), which emits honest Tier4 late-binding gaps.
        Assert.DoesNotContain(fx.SemanticVbScan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.Properties.GetValueOrDefault("gapKind") == "SemanticAnalysisUnavailable");
        Assert.Contains(fx.SemanticVbScan.Facts, f => f.FactType == FactTypes.DatabaseOperationCandidate
            && f.EvidenceTier == EvidenceTiers.Tier1Semantic);
        Assert.Contains(fx.SemanticVbScan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.Evidence.FilePath.EndsWith("ParameterLateBinding.vb", StringComparison.Ordinal)
            && f.Properties.GetValueOrDefault("gapKind") == "VisualBasicAdoNetTargetUnavailable");

        Assert.DoesNotContain(fx.SemanticCSharpScan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.Properties.GetValueOrDefault("gapKind") == "SemanticAnalysisUnavailable");
        Assert.Contains(fx.SemanticCSharpScan.Facts, f => f.FactType == FactTypes.DatabaseOperationCandidate
            && f.EvidenceTier == EvidenceTiers.Tier1Semantic);

        Assert.NotEqual("Succeeded", fx.ProjectlessScan.Manifest.BuildStatus);
        Assert.Contains(fx.ProjectlessScan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.Properties.GetValueOrDefault("gapKind") == "SemanticAnalysisUnavailable");
    }

    [Fact]
    public void Constructor_cells_match_declared_four_mode_matrix()
    {
        AssertSemanticBuildsSucceeded();

        // PM01: New SqlParameter()
        var pm01 = Assert.Single(fx.ProjectlessParams("PM01_CtorEmpty"));
        Assert.Equal(RuleIds.VisualBasicSyntaxDatabaseParameter, pm01.RuleId);
        Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, pm01.EvidenceTier);
        Assert.Equal("syntax-constructor-only", pm01.Properties["coverageLabel"]);
        Assert.Equal("unavailable", pm01.Properties["parameterNameEvidence"]);
        Assert.Equal("unavailable", pm01.Properties["parameterTypeEvidence"]);
        Assert.Equal("unknown", pm01.Properties["parameterDirectionEvidence"]);
        Assert.Equal("unresolved", pm01.Properties["commandAssociation"]);
        Assert.Contains(pm01.FactId, fx.ProjectlessReport);

        // PM02: New SqlParameter("@PmPrivateSentinel", value)
        var pm02 = Assert.Single(fx.ProjectlessParams("PM02_CtorNameValue"));
        Assert.Equal("hash-only-literal", pm02.Properties["parameterNameEvidence"]);
        Assert.Equal(FactFactory.Hash("@PmPrivateSentinel", 64), pm02.Properties["parameterNameHash"]);
        Assert.Equal("unavailable", pm02.Properties["parameterTypeEvidence"]);
        Assert.Equal("2", pm02.Properties["argumentCount"]);
        Assert.Equal("unresolved", pm02.Properties["commandAssociation"]);
        Assert.DoesNotContain("PmPrivateSentinel", JsonSerializer.Serialize(pm02));

        // PM03: New SqlParameter("@PmNameType", SqlDbType.Int)
        var pm03 = Assert.Single(fx.ProjectlessParams("PM03_CtorNameSqlDbType"));
        Assert.Equal("hash-only-literal", pm03.Properties["parameterNameEvidence"]);
        Assert.Equal("syntax-enum-candidate", pm03.Properties["parameterTypeEvidence"]);
        Assert.Equal("SqlDbType.Int", pm03.Properties["parameterTypeName"]);
        Assert.Equal("unknown", pm03.Properties["parameterDirectionEvidence"]);
        Assert.Equal("unresolved", pm03.Properties["commandAssociation"]);

        // PM04: New SqlParameter("@PmNameSize", SqlDbType.NVarChar, 50)
        var pm04 = Assert.Single(fx.ProjectlessParams("PM04_CtorNameSqlDbTypeSize"));
        Assert.Equal("hash-only-literal", pm04.Properties["parameterNameEvidence"]);
        Assert.Equal("SqlDbType.NVarChar", pm04.Properties["parameterTypeName"]);
        Assert.Equal("3", pm04.Properties["argumentCount"]);
        Assert.Equal(FactFactory.Hash("50", 64), pm04.Properties["argument2Hash"]);
        Assert.False(pm04.Properties.ContainsKey("parameterSize"));

        // PM05: Object initializer
        var pm05 = Assert.Single(fx.ProjectlessParams("PM05_CtorObjectInitializer"));
        Assert.Equal("SqlDbType.NVarChar", pm05.Properties["parameterTypeName"]);
        Assert.Equal("unknown", pm05.Properties["parameterDirectionEvidence"]);

        // PM06: Later property assignments
        var pm06 = Assert.Single(fx.ProjectlessParams("PM06_CtorLaterPropertyAssignments"));
        Assert.Equal("unavailable", pm06.Properties["parameterNameEvidence"]);
        Assert.Equal("unavailable", pm06.Properties["parameterTypeEvidence"]);
        Assert.Equal("unknown", pm06.Properties["parameterDirectionEvidence"]);

        // Semantic VB & C#: standalone constructor produces no DatabaseOperationCandidate/DatabaseParameterCandidate;
        // attached Add(p) records local-collection-mutation-witness only and fails closed in sqlServerParameterState.
        foreach (var scan in SemanticScans)
        {
            Assert.Empty(fx.SemanticOps(scan, "PM01_CtorEmpty_Standalone"));
            Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.DatabaseParameterCandidate);

            foreach (var (method, expectedGap) in new[]
            {
                ("PM01_CtorEmpty_Attached", "unsupported-add-overload-or-dynamic-parameter"),
                ("PM02_CtorNameValue", "unsupported-add-overload-or-dynamic-parameter"),
                ("PM03_CtorNameSqlDbType", "unsupported-add-overload-or-dynamic-parameter"),
                ("PM04_CtorNameSqlDbTypeSize", "unsupported-add-overload-or-dynamic-parameter"),
                ("PM05_CtorObjectInitializer", "implicit-receiver-mutation"),
                ("PM06_CtorLaterPropertyAssignments", "unsupported-add-overload-or-dynamic-parameter")
            })
            {
                var op = Assert.Single(fx.SemanticOps(scan, method));
                Assert.Equal(RuleIds.DatabaseOperationCallPattern, op.RuleId);
                Assert.Equal("local-collection-mutation-witness", op.Properties["parameterEvidence"]);
                Assert.False(op.Properties.ContainsKey("parameterTypeNames"), $"{method} should not fabricate type names from Add(SqlParameter)");
                var state = SqlParameterMatrixFixture.ParameterState(op);
                Assert.Equal("unknown", state.Coverage);
                Assert.Equal(expectedGap, state.Gap);
            }
        }

        // Admitted IL (compiled VB & C#): exact SqlParameter..ctor MemberRef observed (Tier2Structural) + IlCommandParameterFlowUnavailable
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM01_CtorEmpty_Standalone"), c =>
                c.RuleId == RuleIds.DotNetIlCall && c.EvidenceTier == EvidenceTiers.Tier2Structural
                && c.Properties["targetIdentity"].Contains("SqlParameter)|member:5:.ctor|", StringComparison.Ordinal));

            foreach (var method in new[]
            {
                "PM01_CtorEmpty_Attached", "PM02_CtorNameValue", "PM03_CtorNameSqlDbType",
                "PM04_CtorNameSqlDbTypeSize", "PM05_CtorObjectInitializer", "PM06_CtorLaterPropertyAssignments"
            })
            {
                var calls = fx.IlCalls(ilScan, method);
                Assert.Contains(calls, c => c.Properties["targetIdentity"].Contains("SqlParameter)|member:5:.ctor|", StringComparison.Ordinal));
                Assert.Contains(fx.IlCommandGaps(ilScan, method), g => g.ContractElement == "IlCommandParameterFlowUnavailable");
            }
            Assert.Contains(fx.IlCalls(ilScan, "PM05_CtorObjectInitializer"), c =>
                c.Properties["targetIdentity"].Contains("set_Direction", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM06_CtorLaterPropertyAssignments"), c =>
                c.Properties["targetIdentity"].Contains("set_ParameterName", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Parameters_add_cells_match_declared_four_mode_matrix()
    {
        AssertSemanticBuildsSucceeded();

        // PM07: Typed Parameters.Add
        var pm07 = Assert.Single(fx.ProjectlessParams("PM07_AddTypedOverload"));
        Assert.Equal("syntax-parameter-collection-add", pm07.Properties["coverageLabel"]);
        Assert.Equal(FactFactory.Hash("@PmPrivateSentinel", 64), pm07.Properties["parameterNameHash"]);
        Assert.Equal("SqlDbType.Int", pm07.Properties["parameterTypeName"]);
        Assert.Equal("syntax-local-declaration-candidate", pm07.Properties["commandReceiverAssociation"]);
        Assert.Equal("syntax-local-straight-line-candidate", pm07.Properties["commandAssociation"]);
        Assert.Equal("ExecuteNonQuery", pm07.Properties["commandExecutionMethod"]);
        Assert.Equal("unknown", pm07.Properties["parameterDirectionEvidence"]);

        // PM08: Typed Parameters.Add with size
        var pm08 = Assert.Single(fx.ProjectlessParams("PM08_AddTypedWithSize"));
        Assert.Equal("SqlDbType.NVarChar", pm08.Properties["parameterTypeName"]);
        Assert.Equal("3", pm08.Properties["argumentCount"]);
        Assert.Equal("syntax-local-straight-line-candidate", pm08.Properties["commandAssociation"]);
        Assert.False(pm08.Properties.ContainsKey("parameterSize"));

        // PM09: Existing parameter object passed to Add(p) -> 2 distinct facts (ctor vs Add)
        var pm09 = fx.ProjectlessParams("PM09_AddExistingParameterObject");
        Assert.Equal(2, pm09.Length);
        Assert.Equal("syntax-constructor-only", pm09[0].Properties["coverageLabel"]);
        Assert.Equal("SqlDbType.Int", pm09[0].Properties["parameterTypeName"]);
        Assert.Equal("unresolved", pm09[0].Properties["commandAssociation"]);
        Assert.Equal("syntax-parameter-collection-add", pm09[1].Properties["coverageLabel"]);
        Assert.Equal("unavailable", pm09[1].Properties["parameterNameEvidence"]);
        Assert.Equal("unsupported-parameter-arguments", pm09[1].Properties["commandAssociationReason"]);

        // PM10 & PM11: Return-value variable then Direction / Value assignment
        foreach (var method in new[] { "PM10_AddReturnVarDirection", "PM11_AddReturnVarDirectionAndValue" })
        {
            var p = Assert.Single(fx.ProjectlessParams(method));
            Assert.Equal("SqlDbType.Int", p.Properties["parameterTypeName"]);
            Assert.Equal("unknown", p.Properties["parameterDirectionEvidence"]);
            Assert.Equal("unresolved", p.Properties["commandAssociation"]);
            Assert.Equal("unsupported-add-statement-shape", p.Properties["commandAssociationReason"]);
        }

        // Semantic VB & C#
        foreach (var scan in SemanticScans)
        {
            var op07 = Assert.Single(fx.SemanticOps(scan, "PM07_AddTypedOverload"));
            Assert.Equal("SqlDbType.Int", op07.Properties["parameterTypeNames"]);
            var st07 = SqlParameterMatrixFixture.ParameterState(op07);
            Assert.Equal("bounded", st07.Coverage);
            var p07 = Assert.Single(st07.Parameters);
            Assert.Equal("@PmTyped", p07.Name);
            Assert.Equal("Int", p07.SqlType);
            Assert.Null(p07.Size);
            Assert.Equal("Input", p07.Direction);
            Assert.Null(p07.DirectionLine);

            var op08 = Assert.Single(fx.SemanticOps(scan, "PM08_AddTypedWithSize"));
            var st08 = SqlParameterMatrixFixture.ParameterState(op08);
            Assert.Equal("bounded", st08.Coverage);
            var p08 = Assert.Single(st08.Parameters);
            Assert.Equal("@PmSized", p08.Name);
            Assert.Equal("NVarChar", p08.SqlType);
            Assert.Equal(64, p08.Size);
            Assert.Equal("utf16-code-units", p08.SizeUnits);

            var op09 = Assert.Single(fx.SemanticOps(scan, "PM09_AddExistingParameterObject"));
            Assert.Equal("local-collection-mutation-witness", op09.Properties["parameterEvidence"]);
            var st09 = SqlParameterMatrixFixture.ParameterState(op09);
            Assert.Equal("unknown", st09.Coverage);
            Assert.Equal("unsupported-add-overload-or-dynamic-parameter", st09.Gap);

            var op10 = Assert.Single(fx.SemanticOps(scan, "PM10_AddReturnVarDirection"));
            Assert.Equal("Output", op10.Properties["parameterDirectionKinds"]);
            Assert.Equal("SqlDbType.Int", op10.Properties["parameterTypeNames"]);
            var st10 = SqlParameterMatrixFixture.ParameterState(op10);
            Assert.Equal("bounded", st10.Coverage);
            var p10 = Assert.Single(st10.Parameters);
            Assert.Equal("Output", p10.Direction);
            Assert.NotNull(p10.DirectionLine);

            // PM11: DatabaseCommandState retains Direction & SqlDbType without runtime Value;
            // SqlServerCommandParameters fails closed on p.Value mutation.
            var op11 = Assert.Single(fx.SemanticOps(scan, "PM11_AddReturnVarDirectionAndValue"));
            Assert.Equal("InputOutput", op11.Properties["parameterDirectionKinds"]);
            Assert.Equal("SqlDbType.Int", op11.Properties["parameterTypeNames"]);
            var st11 = SqlParameterMatrixFixture.ParameterState(op11);
            Assert.Equal("unknown", st11.Coverage);
            Assert.Equal("unsupported-parameter-mutation", st11.Gap);
        }

        // Admitted IL
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM07_AddTypedOverload"), c =>
                c.Properties["targetIdentity"].Contains("SqlParameterCollection)|member:3:Add|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM07_AddTypedOverload"), g =>
                g.ContractElement == "IlCommandUnknownCallEffects");

            Assert.Contains(fx.IlCalls(ilScan, "PM08_AddTypedWithSize"), c =>
                c.Properties["targetIdentity"].Contains("SqlParameterCollection)|member:3:Add|", StringComparison.Ordinal)
                && c.Properties["targetIdentity"].Contains("Int32", StringComparison.Ordinal));

            // Add(SqlParameter) is recognized as ParameterMutation -> preserves command binding + emits IlCommandParameterFlowUnavailable
            Assert.NotEmpty(fx.IlCommandBindings(ilScan, "PM09_AddExistingParameterObject"));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM09_AddExistingParameterObject"), g =>
                g.ContractElement == "IlCommandParameterFlowUnavailable");

            Assert.Contains(fx.IlCalls(ilScan, "PM10_AddReturnVarDirection"), c =>
                c.Properties["targetIdentity"].Contains("set_Direction", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM11_AddReturnVarDirectionAndValue"), c =>
                c.Properties["targetIdentity"].Contains("set_Value", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Collection_and_range_cells_match_declared_four_mode_matrix()
    {
        AssertSemanticBuildsSucceeded();

        // PM12: AddWithValue -> unsupported in projectless VB (0 parameter candidates, CallEdge & ExecuteNonQuery retained)
        Assert.Empty(fx.ProjectlessParams("PM12_AddWithValue"));
        Assert.Contains(fx.ProjectlessCalls("PM12_AddWithValue"), c => c.TargetSymbol == "AddWithValue");
        Assert.Single(fx.ProjectlessOps("PM12_AddWithValue"));

        // PM13: AddRange array literal -> 2 standalone ctor candidates, AddRange CallEdge only
        var pm13 = fx.ProjectlessParams("PM13_AddRangeArrayLiteral");
        Assert.Equal(2, pm13.Length);
        Assert.All(pm13, p =>
        {
            Assert.Equal("syntax-constructor-only", p.Properties["coverageLabel"]);
            Assert.Equal("unresolved", p.Properties["commandAssociation"]);
        });
        Assert.Contains(fx.ProjectlessCalls("PM13_AddRangeArrayLiteral"), c => c.TargetSymbol == "AddRange");

        // PM14 & PM15: Array variable & List(Of SqlParameter) -> standalone ctor only
        foreach (var method in new[] { "PM14_AddRangeArrayVariable", "PM15_AddRangeCollectionVariable" })
        {
            var p = Assert.Single(fx.ProjectlessParams(method));
            Assert.Equal("syntax-constructor-only", p.Properties["coverageLabel"]);
            Assert.Equal("unresolved", p.Properties["commandAssociation"]);
            Assert.Contains(fx.ProjectlessCalls(method), c => c.TargetSymbol == "AddRange");
        }

        // Semantic VB & C#
        foreach (var scan in SemanticScans)
        {
            foreach (var method in new[] { "PM12_AddWithValue", "PM13_AddRangeArrayLiteral", "PM14_AddRangeArrayVariable" })
            {
                var op = Assert.Single(fx.SemanticOps(scan, method));
                Assert.Equal("local-collection-mutation-witness", op.Properties["parameterEvidence"]);
                var state = SqlParameterMatrixFixture.ParameterState(op);
                Assert.Equal("unknown", state.Coverage);
                Assert.Equal("helper-or-unsupported-mutation", state.Gap);
            }

            // PM15: list.Add/list.ToArray resets DatabaseCommandState (unknown call before ExecuteNonQuery)
            var op15 = Assert.Single(fx.SemanticOps(scan, "PM15_AddRangeCollectionVariable"));
            Assert.Equal("separate-witness-required", op15.Properties["parameterEvidence"]);
            var st15 = SqlParameterMatrixFixture.ParameterState(op15);
            Assert.Equal("unknown", st15.Coverage);
            Assert.Equal("helper-or-unsupported-mutation", st15.Gap);
        }

        // Admitted IL
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM12_AddWithValue"), c =>
                c.Properties["targetIdentity"].Contains("AddWithValue", StringComparison.Ordinal));
            Assert.NotEmpty(fx.IlCommandBindings(ilScan, "PM12_AddWithValue"));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM12_AddWithValue"), g =>
                g.ContractElement == "IlCommandParameterFlowUnavailable");

            foreach (var method in new[] { "PM13_AddRangeArrayLiteral", "PM14_AddRangeArrayVariable" })
            {
                Assert.Contains(fx.IlCalls(ilScan, method), c =>
                    c.Properties["targetIdentity"].Contains("AddRange", StringComparison.Ordinal));
                Assert.Contains(fx.IlCommandGaps(ilScan, method), g =>
                    g.ContractElement == "IlCommandParameterFlowUnavailable");
            }

            Assert.Contains(fx.IlCalls(ilScan, "PM15_AddRangeCollectionVariable"), c =>
                c.Properties["targetIdentity"].Contains("ToArray", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM15_AddRangeCollectionVariable"), g =>
                g.ContractElement == "IlCommandParameterFlowUnavailable");
        }
    }

    [Fact]
    public void Receiver_and_qualification_cells_match_declared_four_mode_matrix()
    {
        AssertSemanticBuildsSucceeded();

        // PM16: Explicit local and As New
        foreach (var method in new[] { "PM16_ReceiverExplicitLocal", "PM16_ReceiverAsNew" })
        {
            var p = Assert.Single(fx.ProjectlessParams(method));
            Assert.Equal("syntax-local-declaration-candidate", p.Properties["commandReceiverAssociation"]);
            Assert.Equal("syntax-local-straight-line-candidate", p.Properties["commandAssociation"]);
        }

        // PM17: Inline creation -> inline SqlParameter supported, inline (New SqlCommand).Parameters.Add unsupported
        var pm17 = Assert.Single(fx.ProjectlessParams("PM17_ReceiverInlineCreation"));
        Assert.Equal("syntax-constructor-only", pm17.Properties["coverageLabel"]);
        Assert.Equal(FactFactory.Hash("@PmInlineParam", 64), pm17.Properties["parameterNameHash"]);

        // PM18 & PM19: Field & method parameter -> extracted candidate, commandReceiverAssociation unresolved
        foreach (var method in new[] { "PM18_ReceiverField", "PM19_ReceiverMethodParameter" })
        {
            var p = Assert.Single(fx.ProjectlessParams(method));
            Assert.Equal("SqlDbType.Int", p.Properties["parameterTypeName"]);
            Assert.Equal("unresolved", p.Properties["commandReceiverAssociation"]);
            Assert.Equal("fresh-local-not-established", p.Properties["commandAssociationReason"]);
        }

        // PM20 & PM21: Me/MyBase and With blocks -> unsupported for projectless parameter extraction; CallEdge retained
        Assert.Empty(fx.ProjectlessParams("PM20_ReceiverMeAndMyBase"));
        Assert.Equal(2, fx.ProjectlessOps("PM20_ReceiverMeAndMyBase").Length);
        Assert.Empty(fx.ProjectlessParams("PM21_ReceiverWithBlock"));
        Assert.Contains(fx.ProjectlessCalls("PM21_ReceiverWithBlock"), c => c.TargetSymbol == "Add");

        // PM22: Aliases and relative/global qualification
        Assert.Equal(2, fx.ProjectlessParams("PM22_TypeAlias").Length);
        var pm22Ns = Assert.Single(fx.ProjectlessParams("PM22_NamespaceAlias"));
        Assert.Equal("Microsoft.Data.SqlClient.SqlCommand", pm22Ns.Properties["syntaxOwnerType"]);
        Assert.Equal("syntax-local-straight-line-candidate", pm22Ns.Properties["commandAssociation"]);
        var pm22Rel = Assert.Single(fx.ProjectlessParams("PM22_RelativeQualification"));
        Assert.Equal("syntax-local-straight-line-candidate", pm22Rel.Properties["commandAssociation"]);
        Assert.Equal(2, fx.ProjectlessParams("PM22_GlobalQualification").Length);

        // Semantic VB
        foreach (var method in new[] { "PM16_ReceiverExplicitLocal", "PM16_ReceiverAsNew", "PM22_TypeAlias", "PM22_NamespaceAlias", "PM22_RelativeQualification", "PM22_GlobalQualification" })
        {
            var op = Assert.Single(fx.SemanticOps(fx.SemanticVbScan, method));
            Assert.Equal("bounded", SqlParameterMatrixFixture.ParameterState(op).Coverage);
        }

        // Semantic C#
        foreach (var method in new[] { "PM16_ReceiverExplicitLocal", "PM16_ReceiverTargetTypedNew", "PM22_TypeAlias", "PM22_MicrosoftAlias", "PM22_GlobalQualification" })
        {
            var op = Assert.Single(fx.SemanticOps(fx.SemanticCSharpScan, method));
            Assert.Equal("bounded", SqlParameterMatrixFixture.ParameterState(op).Coverage);
        }

        // Semantic VB & C# unsupported / partial receiver cells
        foreach (var scan in SemanticScans)
        {
            var op17 = Assert.Single(fx.SemanticOps(scan, "PM17_ReceiverInlineCreation"));
            Assert.Equal("fresh-local-required", SqlParameterMatrixFixture.ParameterState(op17).Gap);

            var op18 = Assert.Single(fx.SemanticOps(scan, "PM18_ReceiverField"));
            Assert.Equal("separate-witness-required", op18.Properties["parameterEvidence"]);
            Assert.Equal("fresh-local-required", SqlParameterMatrixFixture.ParameterState(op18).Gap);

            // Method parameter receiver: DatabaseCommandState supports IParameterReferenceOperation, SqlServerCommandParameters requires fresh local
            var op19 = Assert.Single(fx.SemanticOps(scan, "PM19_ReceiverMethodParameter"));
            Assert.Equal("local-collection-mutation-witness", op19.Properties["parameterEvidence"]);
            Assert.Equal("SqlDbType.Int", op19.Properties["parameterTypeNames"]);
            Assert.Equal("fresh-local-required", SqlParameterMatrixFixture.ParameterState(op19).Gap);
        }

        foreach (var method in new[] { "PM20_ReceiverMe", "PM20_ReceiverMyBase" })
        {
            var op = Assert.Single(fx.SemanticOps(fx.SemanticVbScan, method));
            Assert.Equal("separate-witness-required", op.Properties["parameterEvidence"]);
            Assert.Equal("fresh-local-required", SqlParameterMatrixFixture.ParameterState(op).Gap);
        }
        foreach (var method in new[] { "PM20_ReceiverThis", "PM20_ReceiverBase" })
        {
            var op = Assert.Single(fx.SemanticOps(fx.SemanticCSharpScan, method));
            Assert.Equal("separate-witness-required", op.Properties["parameterEvidence"]);
            Assert.Equal("fresh-local-required", SqlParameterMatrixFixture.ParameterState(op).Gap);
        }

        // VB With blocks (PM21; N/A in C#)
        var op21Cmd = Assert.Single(fx.SemanticOps(fx.SemanticVbScan, "PM21_ReceiverWithBlock"));
        Assert.Equal("separate-witness-required", op21Cmd.Properties["parameterEvidence"]);
        Assert.Equal("helper-or-unsupported-mutation", SqlParameterMatrixFixture.ParameterState(op21Cmd).Gap);
        var op21Param = Assert.Single(fx.SemanticOps(fx.SemanticVbScan, "PM21_ReceiverWithParameterBlock"));
        Assert.Equal("implicit-receiver-mutation", SqlParameterMatrixFixture.ParameterState(op21Param).Gap);

        // Admitted IL
        Assert.Contains(fx.IlCalls(fx.AdmittedIlVbScan, "PM21_ReceiverWithBlock"), c =>
            c.Properties["targetIdentity"].Contains("SqlParameterCollection)|member:3:Add|", StringComparison.Ordinal));
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM18_ReceiverField"), c =>
                c.Properties["targetIdentity"].Contains("SqlParameterCollection)|member:3:Add|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM18_ReceiverField"), g =>
                g.ContractElement == "IlCommandOperandsUnavailable");
            Assert.Contains(fx.IlCalls(ilScan, "PM22_TypeAlias"), c =>
                c.Properties["targetIdentity"].Contains("System.Data.SqlClient", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Provider_family_cells_match_declared_four_mode_matrix()
    {
        AssertSemanticBuildsSucceeded();

        // PM23: DbCommand/DbParameter -> unsupported in projectless VB parameter extractor; ExecuteNonQuery remains candidate
        Assert.Empty(fx.ProjectlessParams("PM23_DbCommandAndDbParameter"));
        Assert.Single(fx.ProjectlessOps("PM23_DbCommandAndDbParameter"));

        // PM24: Microsoft.Data.SqlClient -> supported in projectless VB
        var pm24 = fx.ProjectlessParams("PM24_MicrosoftDataSqlClient");
        Assert.Equal(2, pm24.Length);
        Assert.Equal("Microsoft.Data.SqlClient.SqlParameter", pm24[0].Properties["syntaxOwnerType"]);
        Assert.Equal("Microsoft.Data.SqlClient.SqlCommand", pm24[1].Properties["syntaxOwnerType"]);
        Assert.Equal("syntax-local-straight-line-candidate", pm24[1].Properties["commandAssociation"]);

        // PM25: Odbc/OleDb -> unsupported in projectless VB parameter extractor; ExecuteNonQuery retains historical Tier3 op
        Assert.Empty(fx.ProjectlessParams("PM25_ScopedOdbcAndOleDbProviders"));
        Assert.Equal(2, fx.ProjectlessOps("PM25_ScopedOdbcAndOleDbProviders").Length);

        // Semantic VB & C#
        foreach (var scan in SemanticScans)
        {
            var op23 = Assert.Single(fx.SemanticOps(scan, "PM23_DbCommandAndDbParameter"));
            Assert.Equal("abstract", op23.Properties["dispatchBoundary"]);
            Assert.Equal("local-collection-mutation-witness", op23.Properties["parameterEvidence"]);
            Assert.Equal("fresh-local-required", SqlParameterMatrixFixture.ParameterState(op23).Gap);

            var op24 = Assert.Single(fx.SemanticOps(scan, "PM24_MicrosoftDataSqlClient"));
            Assert.Equal("23ec7fc2d6eaa4a5", op24.Properties["targetAssemblyPublicKeyToken"]);
            var st24 = SqlParameterMatrixFixture.ParameterState(op24);
            Assert.Equal("bounded", st24.Coverage);
            Assert.Equal("@PmMsAdd", Assert.Single(st24.Parameters).Name);
            Assert.Equal(32, Assert.Single(st24.Parameters).Size);

            foreach (var method in new[] { "PM25_ScopedOdbcProvider", "PM25_ScopedOleDbProvider" })
            {
                var op25 = Assert.Single(fx.SemanticOps(scan, method));
                Assert.Equal("local-collection-mutation-witness", op25.Properties["parameterEvidence"]);
                var st25 = SqlParameterMatrixFixture.ParameterState(op25);
                Assert.Equal("unknown", st25.Coverage);
                Assert.Equal("fresh-sqlcommand-required", st25.Gap);
            }
        }

        // Admitted IL
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM23_DbCommandAndDbParameter"), c =>
                c.Properties["targetIdentity"].Contains("DbParameterCollection)|member:3:Add|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM24_MicrosoftDataSqlClient"), c =>
                c.Properties["targetIdentity"].Contains("publicKeyToken:16:23ec7fc2d6eaa4a5", StringComparison.Ordinal));
            Assert.Empty(fx.IlCommandBindings(ilScan, "PM24_MicrosoftDataSqlClient"));

            Assert.Contains(fx.IlCalls(ilScan, "PM25_ScopedOdbcProvider"), c =>
                c.Properties["targetIdentity"].Contains("OdbcParameterCollection)|member:3:Add|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM25_ScopedOdbcProvider"), g =>
                g.ContractElement == "IlCommandParameterFlowUnavailable");
            Assert.Contains(fx.IlCalls(ilScan, "PM25_ScopedOleDbProvider"), c =>
                c.Properties["targetIdentity"].Contains("OleDbParameterCollection)|member:3:Add|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM25_ScopedOleDbProvider"), g =>
                g.ContractElement == "IlCommandParameterFlowUnavailable");
        }
    }

    [Fact]
    public void Metadata_and_value_separation_cells_match_declared_four_mode_matrix()
    {
        AssertSemanticBuildsSucceeded();

        // PM26: Directions and enum types
        var pm26 = fx.ProjectlessParams("PM26_DirectionsAndEnumTypes");
        Assert.Equal(4, pm26.Length);
        Assert.All(pm26, p =>
        {
            Assert.Equal("SqlDbType.Int", p.Properties["parameterTypeName"]);
            Assert.Equal("unknown", p.Properties["parameterDirectionEvidence"]);
        });

        // PM27: Size, Precision, Scale
        var pm27 = fx.ProjectlessParams("PM27_SizePrecisionScale");
        Assert.Equal(3, pm27.Length);
        Assert.All(pm27, p =>
        {
            Assert.False(p.Properties.ContainsKey("parameterSize"));
            Assert.False(p.Properties.ContainsKey("parameterPrecision"));
            Assert.False(p.Properties.ContainsKey("parameterScale"));
        });

        // PM28: Dynamic name, DBNull, Nothing, literal & dynamic values -> hashed only, never raw value text
        var pm28Dyn = Assert.Single(fx.ProjectlessParams("PM28_DynamicName"));
        Assert.Equal("unavailable", pm28Dyn.Properties["parameterNameEvidence"]);
        Assert.Equal("SqlDbType.Int", pm28Dyn.Properties["parameterTypeName"]);

        var pm28Val = Assert.Single(fx.ProjectlessParams("PM28_NullDbNullAndDynamicValue"));
        Assert.Equal("hash-only-literal", pm28Val.Properties["parameterNameEvidence"]);
        Assert.Equal("4", pm28Val.Properties["parameterValueObservationCount"]);
        Assert.Equal(FactFactory.Hash("DBNull.Value", 64), pm28Val.Properties["parameterValueObservation0ExpressionHash"]);
        Assert.Equal(FactFactory.Hash("Nothing", 64), pm28Val.Properties["parameterValueObservation1ExpressionHash"]);
        Assert.DoesNotContain("PmPrivateValueSentinel", JsonSerializer.Serialize(pm28Val));

        // Semantic VB & C#
        foreach (var scan in SemanticScans)
        {
            var op26Dir = Assert.Single(fx.SemanticOps(scan, "PM26_DirectionsAllFour"));
            Assert.Equal("Input;InputOutput;Output;ReturnValue", op26Dir.Properties["parameterDirectionKinds"]);
            var st26Dir = SqlParameterMatrixFixture.ParameterState(op26Dir);
            Assert.Equal("bounded", st26Dir.Coverage);
            Assert.Equal(new[] { "Input", "Output", "InputOutput", "ReturnValue" },
                st26Dir.Parameters.Select(p => p.Direction).ToArray());
            Assert.All(st26Dir.Parameters, p => Assert.NotNull(p.DirectionLine));

            var op26DbType = Assert.Single(fx.SemanticOps(scan, "PM26_DbTypePropertyAssignment"));
            Assert.Contains("DbType.Int64", op26DbType.Properties["parameterTypeNames"], StringComparison.Ordinal);
            Assert.Contains("SqlDbType.Int", op26DbType.Properties["parameterTypeNames"], StringComparison.Ordinal);
            Assert.Equal("unsupported-parameter-mutation", SqlParameterMatrixFixture.ParameterState(op26DbType).Gap);

            var op27Size = Assert.Single(fx.SemanticOps(scan, "PM27_SizeNVarCharAndVarChar"));
            var st27Size = SqlParameterMatrixFixture.ParameterState(op27Size);
            Assert.Equal("bounded", st27Size.Coverage);
            Assert.Equal(2, st27Size.Parameters.Count);
            Assert.Equal("utf16-code-units", st27Size.Parameters[0].SizeUnits);
            Assert.Equal("provider-ansi-size-policy-unknown", st27Size.Parameters[1].SizeUnits);

            var op27Scale = Assert.Single(fx.SemanticOps(scan, "PM27_PrecisionAndScale"));
            Assert.Equal("unsupported-parameter-mutation", SqlParameterMatrixFixture.ParameterState(op27Scale).Gap);

            var op28Dyn = Assert.Single(fx.SemanticOps(scan, "PM28_DynamicName"));
            Assert.Equal("SqlDbType.Int", op28Dyn.Properties["parameterTypeNames"]);
            Assert.Equal("unsupported-add-overload-or-dynamic-parameter", SqlParameterMatrixFixture.ParameterState(op28Dyn).Gap);

            var op28Val = Assert.Single(fx.SemanticOps(scan, "PM28_NullDbNullAndDynamicValue"));
            Assert.Equal("Input", op28Val.Properties["parameterDirectionKinds"]);
            Assert.Equal("SqlDbType.NVarChar", op28Val.Properties["parameterTypeNames"]);
            Assert.Equal("unsupported-parameter-mutation", SqlParameterMatrixFixture.ParameterState(op28Val).Gap);
        }

        // Admitted IL
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM26_DirectionsAllFour"), c =>
                c.Properties["targetIdentity"].Contains("set_Direction", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM27_PrecisionAndScale"), c =>
                c.Properties["targetIdentity"].Contains("set_Precision", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM27_PrecisionAndScale"), c =>
                c.Properties["targetIdentity"].Contains("set_Scale", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM28_NullDbNullAndDynamicValue"), c =>
                c.Properties["targetIdentity"].Contains("set_Value", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Wrapper_overloads_and_forwarding_keep_construction_attachment_and_procedure_distinct()
    {
        AssertSemanticBuildsSucceeded();

        // Projectless VB: construction stays syntax-constructor-only (unresolved command association); wrapper calls emit CallEdge; no guessed procedure binding
        var pm29 = Assert.Single(fx.ProjectlessParams("PM29_WrapperOverloadsAndForwarding"));
        Assert.Equal("syntax-constructor-only", pm29.Properties["coverageLabel"]);
        Assert.Equal("unresolved", pm29.Properties["commandAssociation"]);
        var pm29Calls = fx.ProjectlessCalls("PM29_WrapperOverloadsAndForwarding");
        Assert.Equal(2, pm29Calls.Count(c => c.TargetSymbol == "RunWithParameters"));
        Assert.Single(pm29Calls, c => c.TargetSymbol == "AppendParameters");
        Assert.DoesNotContain("PmPrivateCol", JsonSerializer.Serialize(pm29));

        // Semantic VB & C#: forwarding cmd.Parameters into ParameterWrapper fails closed in both DatabaseCommandState and sqlServerParameterState
        foreach (var scan in SemanticScans)
        {
            var op29 = Assert.Single(fx.SemanticOps(scan, "PM29_WrapperOverloadsAndForwarding"));
            Assert.Equal("separate-witness-required", op29.Properties["parameterEvidence"]);
            var st29 = SqlParameterMatrixFixture.ParameterState(op29);
            Assert.Equal("unknown", st29.Coverage);
            Assert.Equal("helper-or-unsupported-mutation", st29.Gap);
        }

        // Admitted IL of separate public wrapper library + callers: distinct overload signatures preserved, no caller parameter propagation
        var wrapperCalls = fx.IlCalls(fx.AdmittedIlWrapperScan, "RunWithParameters");
        Assert.Contains(wrapperCalls, c => c.Properties["targetIdentity"].Contains("AddRange", StringComparison.Ordinal));
        Assert.Contains(wrapperCalls, c => c.Properties["targetIdentity"].Contains("ExecuteNonQuery", StringComparison.Ordinal));
        Assert.Contains(fx.IlCommandGaps(fx.AdmittedIlWrapperScan, "RunWithParameters"), g =>
            g.ContractElement == "IlCommandParameterFlowUnavailable");
        Assert.Contains(fx.IlCalls(fx.AdmittedIlWrapperScan, "AppendParameters"), c =>
            c.Properties["targetIdentity"].Contains("AddWithValue", StringComparison.Ordinal));

        foreach (var ilScan in AdmittedIlScans)
        {
            var callerCalls = fx.IlCalls(ilScan, "PM29_WrapperOverloadsAndForwarding");
            Assert.Equal(2, callerCalls.Count(c => c.Properties["targetIdentity"].Contains("|member:17:RunWithParameters|", StringComparison.Ordinal)));
            Assert.Single(callerCalls, c => c.Properties["targetIdentity"].Contains("|member:16:AppendParameters|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM29_WrapperOverloadsAndForwarding"), g =>
                g.ContractElement == "IlCommandUnknownCallEffects");
        }
    }

    [Fact]
    public void Mutation_and_reset_controls_fail_closed_across_modes()
    {
        AssertSemanticBuildsSucceeded();

        // Projectless VB: Clear, Remove, RemoveAt, Reassign, AliasEscape, Branch, Loop, UnknownCall -> commandAssociation = unresolved
        foreach (var (method, expectedReason) in new[]
        {
            ("PM30_Clear", "intervening-statement-or-unsupported-execution"),
            ("PM30_Remove", "intervening-statement-or-unsupported-execution"),
            ("PM30_RemoveAt", "intervening-statement-or-unsupported-execution"),
            ("PM31_CommandReassign", "intervening-statement-or-unsupported-execution"),
            ("PM31_AliasEscape", "fresh-local-not-established"),
            ("PM31_Branch", "unsupported-containing-block"),
            ("PM31_Loop", "unsupported-containing-block"),
            ("PM31_UnknownCall", "intervening-statement-or-unsupported-execution")
        })
        {
            var p = Assert.Single(fx.ProjectlessParams(method));
            Assert.Equal("unresolved", p.Properties["commandAssociation"]);
            Assert.Equal(expectedReason, p.Properties["commandAssociationReason"]);
        }

        // PM30_ReplaceValue: retains both value observations without collapsing
        var replace = Assert.Single(fx.ProjectlessParams("PM30_ReplaceValue"));
        Assert.Equal("2", replace.Properties["parameterValueObservationCount"]);
        Assert.Equal(FactFactory.Hash("1", 64), replace.Properties["parameterValueObservation0ExpressionHash"]);
        Assert.Equal(FactFactory.Hash("2", 64), replace.Properties["parameterValueObservation1ExpressionHash"]);

        // Semantic VB & C#: every mutation/reset fails closed in sqlServerParameterState and resets DatabaseCommandState where required
        foreach (var scan in SemanticScans)
        {
            foreach (var (method, expectResetDbState, expectedGap) in new[]
            {
                ("PM30_Clear", true, "helper-or-unsupported-mutation"),
                ("PM30_Remove", true, "helper-or-unsupported-mutation"),
                ("PM30_RemoveAt", true, "helper-or-unsupported-mutation"),
                ("PM30_ReplaceIndexedValue", false, "indirect-parameter-mutation"),
                ("PM31_CommandReassign", true, "command-reassignment"),
                ("PM31_ParameterReassign", false, "parameter-reassignment"),
                ("PM31_CommandAliasEscape", true, "nested-alias-or-escape"),
                ("PM31_CollectionAliasEscape", false, "nested-alias-or-escape"),
                ("PM31_Branch", true, "unsupported-control-flow"),
                ("PM31_Loop", true, "unsupported-control-flow"),
                ("PM31_UnknownCall", true, "helper-or-unsupported-mutation")
            })
            {
                var op = Assert.Single(fx.SemanticOps(scan, method));
                if (expectResetDbState)
                    Assert.Equal("separate-witness-required", op.Properties["parameterEvidence"]);
                var state = SqlParameterMatrixFixture.ParameterState(op);
                Assert.Equal("unknown", state.Coverage);
                Assert.Equal(expectedGap, state.Gap);
            }
        }

        // Admitted IL: Clear/RemoveAt/Unknown/Branch/Reassign fail closed with explicit IL gaps
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.Contains(fx.IlCalls(ilScan, "PM30_Clear"), c => c.Properties["targetIdentity"].Contains("|member:5:Clear|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCalls(ilScan, "PM30_RemoveAt"), c => c.Properties["targetIdentity"].Contains("|member:8:RemoveAt|", StringComparison.Ordinal));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM31_UnknownCall"), g => g.ContractElement == "IlCommandUnknownCallEffects");
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM31_CommandAliasEscape"), g => g.ContractElement == "IlCommandUnknownCallEffects");
        }
    }

    [Fact]
    public void Repeated_calls_and_shared_procedure_roots_never_collapse_caller_parameters()
    {
        AssertSemanticBuildsSucceeded();

        // Projectless VB
        var alpha = Assert.Single(fx.ProjectlessParams("PM32_RootAlpha"));
        var beta = Assert.Single(fx.ProjectlessParams("PM32_RootBeta"));
        Assert.NotEqual(alpha.FactId, beta.FactId);
        Assert.Equal(FactFactory.Hash("@PmAlpha", 64), alpha.Properties["parameterNameHash"]);
        Assert.Equal(FactFactory.Hash("@PmBeta", 64), beta.Properties["parameterNameHash"]);
        Assert.Equal(alpha.Properties["commandTextTraceHash"], beta.Properties["commandTextTraceHash"]);
        Assert.Equal("SqlDbType.Int", alpha.Properties["parameterTypeName"]);
        Assert.Equal("SqlDbType.NVarChar", beta.Properties["parameterTypeName"]);

        var seq = fx.ProjectlessParams("PM32_TwoSequentialCommands");
        Assert.Equal(2, seq.Length);
        Assert.NotEqual(seq[0].Properties["commandDeclarationStartLine"], seq[1].Properties["commandDeclarationStartLine"]);
        Assert.NotEqual(seq[0].Properties["parameterNameHash"], seq[1].Properties["parameterNameHash"]);

        // Semantic VB & C#
        foreach (var scan in SemanticScans)
        {
            var sAlpha = Assert.Single(fx.SemanticOps(scan, "PM32_RootAlpha"));
            var sBeta = Assert.Single(fx.SemanticOps(scan, "PM32_RootBeta"));
            var stAlpha = SqlParameterMatrixFixture.ParameterState(sAlpha);
            var stBeta = SqlParameterMatrixFixture.ParameterState(sBeta);
            Assert.Equal("bounded", stAlpha.Coverage);
            Assert.Equal("bounded", stBeta.Coverage);
            Assert.NotNull(stAlpha.CommandTextHash);
            Assert.Equal(stAlpha.CommandTextHash, stBeta.CommandTextHash);
            Assert.Equal("@PmAlpha", Assert.Single(stAlpha.Parameters).Name);
            Assert.Equal("Int", Assert.Single(stAlpha.Parameters).SqlType);
            Assert.Equal("@PmBeta", Assert.Single(stBeta.Parameters).Name);
            Assert.Equal(30, Assert.Single(stBeta.Parameters).Size);

            var sSeq = fx.SemanticOps(scan, "PM32_TwoSequentialCommands");
            Assert.Equal(2, sSeq.Length);
            var stFirst = SqlParameterMatrixFixture.ParameterState(sSeq[0]);
            var stSecond = SqlParameterMatrixFixture.ParameterState(sSeq[1]);
            Assert.Equal("bounded", stFirst.Coverage);
            Assert.Equal("bounded", stSecond.Coverage);
            Assert.Equal("@PmFirst", Assert.Single(stFirst.Parameters).Name);
            Assert.Equal("@PmSecond", Assert.Single(stSecond.Parameters).Name);
            Assert.Equal(25, Assert.Single(stSecond.Parameters).Size);
        }

        // Admitted IL keeps distinct caller identities for RootAlpha & RootBeta
        foreach (var ilScan in AdmittedIlScans)
        {
            Assert.NotEmpty(fx.IlCalls(ilScan, "PM32_RootAlpha"));
            Assert.NotEmpty(fx.IlCalls(ilScan, "PM32_RootBeta"));
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM32_RootAlpha"), g => g.ContractElement == "IlCommandUnknownCallEffects");
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM32_RootBeta"), g => g.ContractElement == "IlCommandUnknownCallEffects");
        }
    }

    [Fact]
    public void Negative_controls_reject_fakes_shadows_conflicts_factories_late_binding_and_inaccessible_wrappers()
    {
        AssertSemanticBuildsSucceeded();

        // PM33a: Unrelated same-named APIs
        Assert.Empty(fx.ProjectlessParams("PM33a_UnrelatedSameNamedApi"));
        Assert.Empty(fx.ProjectlessOps("PM33a_UnrelatedSameNamedApi"));
        foreach (var scan in SemanticScans) Assert.Empty(fx.SemanticOps(scan, "PM33a_UnrelatedSameNamedApi"));
        foreach (var ilScan in AdmittedIlScans) Assert.Empty(fx.IlCommandBindings(ilScan, "PM33a_UnrelatedSameNamedApi"));

        // PM33b: Local shadows
        Assert.Empty(fx.ProjectlessParams("PM33b_LocalShadows"));
        Assert.Empty(fx.ProjectlessOps("PM33b_LocalShadows"));
        foreach (var scan in SemanticScans) Assert.Empty(fx.SemanticOps(scan, "PM33b_LocalShadows"));
        foreach (var ilScan in AdmittedIlScans) Assert.Empty(fx.IlCommandBindings(ilScan, "PM33b_LocalShadows"));

        // PM33c: Conflicting provider imports (projectless only; uncompilable in semantic/IL)
        // Parameter resolution refuses ambiguous imports (0 DatabaseParameterCandidate); historical Tier3 op remains unresolved syntax only.
        Assert.Empty(fx.ProjectlessParams("PM33c_ConflictingImportsProviders"));
        var pm33cOp = Assert.Single(fx.ProjectlessOps("PM33c_ConflictingImportsProviders"));
        Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, pm33cOp.EvidenceTier);

        // PM33d: Unresolved factory
        Assert.Empty(fx.ProjectlessParams("PM33d_UnresolvedFactory"));
        Assert.Contains(fx.ProjectlessCalls("PM33d_UnresolvedFactory"), c => c.TargetSymbol == "CreateCommand");
        foreach (var scan in SemanticScans)
        {
            var op = Assert.Single(fx.SemanticOps(scan, "PM33d_UnresolvedFactory"));
            Assert.Equal("unavailable", op.Properties["connectionEvidence"]);
            Assert.Equal("unavailable", op.Properties["commandTextAvailability"]);
            var state = SqlParameterMatrixFixture.ParameterState(op);
            Assert.Equal("unknown", state.Coverage);
            Assert.Equal("fresh-sqlcommand-required", state.Gap);
        }
        foreach (var ilScan in AdmittedIlScans)
            Assert.Contains(fx.IlCommandGaps(ilScan, "PM33d_UnresolvedFactory"), g => g.ContractElement == "IlCommandTextBindingUnavailable");

        // PM33e: Named/reordered arguments -> projectless refuses positional inference; semantic resolves formal parameters
        var pm33e = fx.ProjectlessParams("PM33e_NamedReorderedArguments");
        Assert.Equal(2, pm33e.Length);
        Assert.All(pm33e, p =>
        {
            Assert.Equal("unavailable", p.Properties["parameterNameEvidence"]);
            Assert.Equal("unavailable", p.Properties["parameterTypeEvidence"]);
            Assert.Equal("unknown", p.Properties["parameterDirectionEvidence"]);
            Assert.Equal("unresolved", p.Properties["commandAssociation"]);
        });
        Assert.Equal("unsupported-parameter-arguments", pm33e[1].Properties["commandAssociationReason"]);

        foreach (var scan in SemanticScans)
        {
            var op = Assert.Single(fx.SemanticOps(scan, "PM33e_NamedReorderedArguments"));
            Assert.Equal("SqlDbType.Int", op.Properties["parameterTypeNames"]);
            var state = SqlParameterMatrixFixture.ParameterState(op);
            Assert.Equal("bounded", state.Coverage);
            var param = Assert.Single(state.Parameters);
            Assert.Equal("@PmNamedAdd", param.Name);
            Assert.Equal("Int", param.SqlType);
        }

        // PM33f: Late binding
        Assert.Empty(fx.ProjectlessParams("PM33f_LateBinding"));
        Assert.Empty(fx.ProjectlessOps("PM33f_LateBinding"));
        foreach (var scan in SemanticScans) Assert.Empty(fx.SemanticOps(scan, "PM33f_LateBinding"));
        foreach (var ilScan in AdmittedIlScans) Assert.Empty(fx.IlCommandBindings(ilScan, "PM33f_LateBinding"));

        // PM33g: Inaccessible wrapper body -> construction only in caller, 0 database ops in caller, wrapper IL stays separate
        var pm33g = Assert.Single(fx.ProjectlessParams("PM33g_InaccessibleWrapperBody"));
        Assert.Equal("syntax-constructor-only", pm33g.Properties["coverageLabel"]);
        Assert.Equal("unresolved", pm33g.Properties["commandAssociation"]);
        Assert.Empty(fx.ProjectlessOps("PM33g_InaccessibleWrapperBody"));
        Assert.Contains(fx.ProjectlessCalls("PM33g_InaccessibleWrapperBody"), c => c.TargetSymbol == "ExecuteOpaque");
        foreach (var scan in SemanticScans) Assert.Empty(fx.SemanticOps(scan, "PM33g_InaccessibleWrapperBody"));
        foreach (var ilScan in AdmittedIlScans) Assert.Empty(fx.IlCommandBindings(ilScan, "PM33g_InaccessibleWrapperBody"));
    }

    [Fact]
    public void Large_file_scale_preserves_ordinary_facts_and_proves_cached_type_resolution()
    {
        using var temp = new TempDirectory();
        const int unrelatedCreations = 800;
        const int importCount = 24;

        var imports = string.Join("\n",
            Enumerable.Range(0, importCount).Select(i => $"Imports SyntheticNs{i}")
                .Concat(["Imports System.Data", "Imports System.Data.SqlClient"]));
        var bodyLines = Enumerable.Range(0, unrelatedCreations)
            .Select(i => $"        Dim obj{i} = New Object()")
            .Concat([
                "        Dim p = New SqlParameter(\"@PmScaleCtor\", SqlDbType.Int)",
                "        Dim cmd As New SqlCommand(\"dbo.PmScaleProc\")",
                "        cmd.Parameters.Add(\"@PmScaleAdd\", SqlDbType.NVarChar, 32)",
                "        cmd.ExecuteNonQuery()"
            ]);
        var source = $"{imports}\nPublic Class LargeScaleFixture\n    Public Sub Run()\n{string.Join("\n", bodyLines)}\n    End Sub\nEnd Class\n";

        // 1. Deterministic cache reuse & work guard on VisualBasicSyntaxTypeLookup
        var root = VisualBasicSyntaxTree.ParseText(source).GetCompilationUnitRoot();
        var lookup = VisualBasicSyntaxTypeLookup.For(root);
        Assert.Same(lookup, VisualBasicSyntaxTypeLookup.For(root));

        var coldWatch = Stopwatch.StartNew();
        var firstObjectResolution = lookup.Resolve("Object");
        var firstParamResolution = lookup.Resolve("SqlParameter");
        coldWatch.Stop();

        const int repeatLookups = 1000;
        var warmWatch = Stopwatch.StartNew();
        for (var i = 0; i < repeatLookups; i++)
        {
            Assert.True(firstObjectResolution.Equals(lookup.Resolve("Object")));
            Assert.True(firstParamResolution.Equals(lookup.Resolve("SqlParameter")));
        }
        warmWatch.Stop();
        Assert.Equal(importCount + 2, firstObjectResolution.Length);
        Assert.Contains("System.Data.SqlClient.SqlParameter", firstParamResolution);

        // 2. End-to-end projectless scan preserves ALL ordinary ObjectCreated + CallEdge facts AND SQL parameter candidates
        var repoDir = Path.Combine(temp.Path, "large-repo");
        Directory.CreateDirectory(Path.Combine(repoDir, "App_Code"));
        File.WriteAllText(Path.Combine(repoDir, "App_Code", "LargeScaleFixture.vb"), source);
        WebFormsWizardNativeTests.InitGit(repoDir);

        var scanWatch = Stopwatch.StartNew();
        var scan1 = ScanEngine.Scan(new ScanOptions(repoDir, Path.Combine(temp.Path, "out-1")));
        scanWatch.Stop();
        var scan2 = ScanEngine.Scan(new ScanOptions(repoDir, Path.Combine(temp.Path, "out-2")));

        var objectCreated = scan1.Facts.Where(f => f.FactType == FactTypes.ObjectCreated && f.TargetSymbol == "Object").ToArray();
        var objectCallEdges = scan1.Facts.Where(f => f.FactType == FactTypes.CallEdge && f.TargetSymbol == "Object").ToArray();
        Assert.Equal(unrelatedCreations, objectCreated.Length);
        Assert.Equal(unrelatedCreations, objectCallEdges.Length);

        var paramCandidates = scan1.Facts.Where(f => f.FactType == FactTypes.DatabaseParameterCandidate).OrderBy(f => f.Evidence.StartLine).ToArray();
        Assert.Equal(2, paramCandidates.Length);
        Assert.Equal("syntax-constructor-only", paramCandidates[0].Properties["coverageLabel"]);
        Assert.Equal("syntax-parameter-collection-add", paramCandidates[1].Properties["coverageLabel"]);
        // 804 statements in Run() intentionally exceeds the 256-statement local straight-line window,
        // so commandAssociation stays unresolved with local-statement-limit while parameter extraction still succeeds.
        Assert.Equal("unresolved", paramCandidates[1].Properties["commandAssociation"]);
        Assert.Equal("local-statement-limit", paramCandidates[1].Properties["commandAssociationReason"]);

        // Repeated scan determinism (exact ordered FactIds and RuleIds)
        Assert.Equal(scan1.Facts.Select(f => f.FactId), scan2.Facts.Select(f => f.FactId));
        Assert.Equal(MarkdownReportWriter.Build(scan1), MarkdownReportWriter.Build(scan2));

        output.WriteLine(
            $"Scale/cache timing (non-gating): {unrelatedCreations} creations, {importCount + 2} imports, {repeatLookups} warm lookups; "
            + $"cold={coldWatch.Elapsed.TotalMilliseconds:F2}ms; warm={warmWatch.Elapsed.TotalMilliseconds:F2}ms; scan={scanWatch.Elapsed.TotalMilliseconds:F2}ms.");
    }

    [Fact]
    public async Task Native_projectless_cli_smoke_verifies_artifacts_privacy_determinism_and_bounds()
    {
        using var temp = new TempDirectory();
        var out1 = Path.Combine(temp.Path, "cli-run-1");
        var out2 = Path.Combine(temp.Path, "cli-run-2");

        var stdout1 = new StringWriter();
        var stderr1 = new StringWriter();
        var code1 = await TraceMapCommand.RunAsync(["scan", "--repo", fx.ProjectlessRoot, "--out", out1], stdout1, stderr1);
        Assert.True(code1 == 0, stderr1.ToString());

        var stdout2 = new StringWriter();
        var stderr2 = new StringWriter();
        var code2 = await TraceMapCommand.RunAsync(["scan", "--repo", fx.ProjectlessRoot, "--out", out2], stdout2, stderr2);
        Assert.True(code2 == 0, stderr2.ToString());

        // 1. All required artifacts exist (with zero schema catalog supplied)
        foreach (var dir in new[] { out1, out2 })
        {
            Assert.True(File.Exists(Path.Combine(dir, "scan-manifest.json")));
            Assert.True(File.Exists(Path.Combine(dir, "facts.ndjson")));
            Assert.True(File.Exists(Path.Combine(dir, "index.sqlite")));
            Assert.True(File.Exists(Path.Combine(dir, "report.md")));
            Assert.True(File.Exists(Path.Combine(dir, "logs", "analyzer.log")));
        }

        // 2. Deterministic repeated output for facts.ndjson and report.md
        var factsBytes1 = await File.ReadAllBytesAsync(Path.Combine(out1, "facts.ndjson"));
        var factsBytes2 = await File.ReadAllBytesAsync(Path.Combine(out2, "facts.ndjson"));
        var reportText1 = await File.ReadAllTextAsync(Path.Combine(out1, "report.md"));
        var reportText2 = await File.ReadAllTextAsync(Path.Combine(out2, "report.md"));
        Assert.Equal(factsBytes1, factsBytes2);
        Assert.Equal(reportText1, reportText2);

        // 3. Parse facts.ndjson and verify exact parity with index.sqlite for DatabaseParameterCandidate
        var ndjsonParams = (await File.ReadAllLinesAsync(Path.Combine(out1, "facts.ndjson")))
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .Where(el => el.GetProperty("factType").GetString() == FactTypes.DatabaseParameterCandidate)
            .OrderBy(el => el.GetProperty("factId").GetString(), StringComparer.Ordinal)
            .ToArray();
        Assert.True(ndjsonParams.Length >= 35, $"Expected >=35 parameter candidates in projectless matrix, observed {ndjsonParams.Length}");

        var sqliteRows = new List<(string FactId, string RuleId, string Tier, string PropsJson)>();
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(out1, "index.sqlite"), Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT fact_id, rule_id, evidence_tier, properties_json FROM facts WHERE fact_type = @ft ORDER BY fact_id";
            cmd.Parameters.AddWithValue("@ft", FactTypes.DatabaseParameterCandidate);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                sqliteRows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }

        Assert.Equal(ndjsonParams.Length, sqliteRows.Count);
        for (var i = 0; i < ndjsonParams.Length; i++)
        {
            Assert.Equal(ndjsonParams[i].GetProperty("factId").GetString(), sqliteRows[i].FactId);
            Assert.Equal(RuleIds.VisualBasicSyntaxDatabaseParameter, sqliteRows[i].RuleId);
            Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, sqliteRows[i].Tier);
        }

        // 4. Report visibility without schema catalog + explicit limitations
        Assert.Contains("## Database Parameter Candidates", reportText1);
        Assert.Contains($"Showing {Math.Min(50, ndjsonParams.Length)} of {ndjsonParams.Length}", reportText1);
        Assert.Contains("absence of candidates does not prove absence of parameters", reportText1);
        Assert.Contains(ndjsonParams[0].GetProperty("factId").GetString()!, reportText1);

        // 5. Hash-only default privacy across facts.ndjson, index.sqlite JSON properties, and report.md
        var ndjsonText = System.Text.Encoding.UTF8.GetString(factsBytes1);
        var allSqliteProps = string.Join("\n", sqliteRows.Select(r => r.PropsJson));
        foreach (var secret in new[]
        {
            "PmPrivateSentinel",
            "PmPrivateCol",
            "PmPrivateRows",
            "PmPrivateProc",
            "PmPrivateValueSentinel"
        })
        {
            Assert.DoesNotContain(secret, ndjsonText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, allSqliteProps, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, reportText1, StringComparison.OrdinalIgnoreCase);
        }

        // 6. Unsupported-only projectless scan produces tested limitation/report outcome (never an empty section masquerading as absence)
        var unsupportedRepo = Path.Combine(temp.Path, "unsupported-only");
        Directory.CreateDirectory(Path.Combine(unsupportedRepo, "App_Code"));
        File.WriteAllText(Path.Combine(unsupportedRepo, "App_Code", "UnsupportedOnly.vb"), """
            Imports System.Data
            Imports System.Data.SqlClient
            Public Class UnsupportedOnly
                Public Sub Run(value As Object)
                    Dim cmd As New SqlCommand("dbo.PmUnsupportedOnly")
                    cmd.Parameters.AddWithValue("@PmPrivateSentinel", value)
                    cmd.ExecuteNonQuery()
                End Sub
            End Class
            """);
        WebFormsWizardNativeTests.InitGit(unsupportedRepo);
        var unsupportedScan = ScanEngine.Scan(new ScanOptions(unsupportedRepo, Path.Combine(temp.Path, "unsupported-out")));
        Assert.DoesNotContain(unsupportedScan.Facts, f => f.FactType == FactTypes.DatabaseParameterCandidate);
        var unsupportedReport = MarkdownReportWriter.Build(unsupportedScan);
        Assert.Contains("## Database Parameter Candidates", unsupportedReport);
        Assert.Contains("Showing 0 of 0; remaining evidence stays in facts.ndjson and index.sqlite.", unsupportedReport);
        Assert.Contains("absence of candidates does not prove absence of parameters", unsupportedReport);
        Assert.DoesNotContain("PmPrivateSentinel", unsupportedReport);

        // 7. Report display bound: >50 parameter candidates caps display at 50 deterministically
        var sampleParam = fx.ProjectlessScan.Facts.First(f => f.FactType == FactTypes.DatabaseParameterCandidate);
        var syntheticMany = Enumerable.Range(0, 55).Select(i => sampleParam with { FactId = $"pm-bound-{i:D3}" }).ToArray();
        var boundedReport = MarkdownReportWriter.Build(fx.ProjectlessScan with { Facts = syntheticMany });
        Assert.Contains("Showing 50 of 55; remaining evidence stays in facts.ndjson and index.sqlite.", boundedReport);
        Assert.Contains("pm-bound-000", boundedReport);
        Assert.DoesNotContain("pm-bound-054", boundedReport);
        Assert.Equal(boundedReport, MarkdownReportWriter.Build(fx.ProjectlessScan with { Facts = syntheticMany.Reverse().ToArray() }));
    }

    [Fact]
    public void Matrix_document_status_counts_match_declared_table_without_overall_percentage()
    {
        var docPath = Path.Combine(fx.RepoRoot, "docs", "validation", "SQL_PARAMETER_COVERAGE_MATRIX.md");
        var doc = File.ReadAllText(docPath);

        // Never publish a single overall SQL support percentage
        Assert.DoesNotMatch(@"\b\d+(\.\d+)?%\s*(overall|total)?\s*(SQL|sql|parameter|coverage|support)", doc);

        // Every declared cell ID (PM01..PM32, PM33a..PM33g, PM34) must appear with explicit bold status in all 4 mode columns
        var expectedCells = Enumerable.Range(1, 32).Select(i => $"PM{i:D2}")
            .Concat(["PM33a", "PM33b", "PM33c", "PM33d", "PM33e", "PM33f", "PM33g", "PM34"])
            .ToArray();

        var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var modes = new[] { "Projectless VB", "Semantic VB", "Semantic C#", "Admitted IL" };
        foreach (var mode in modes)
            counts[mode] = new() { ["supported"] = 0, ["partial"] = 0, ["unsupported"] = 0, ["not-applicable"] = 0 };

        var seenCells = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in doc.Split('\n'))
        {
            var match = Regex.Match(line, @"^\|\s*`(PM\d+[a-z]?_[^`]+)`\s*\|([^|]+)\|([^|]+)\|([^|]+)\|([^|]+)\|([^|]+)\|");
            if (!match.Success) continue;
            var idPrefix = match.Groups[1].Value.Split('_')[0];
            Assert.True(seenCells.Add(idPrefix), $"Duplicate matrix row for cell {idPrefix}");

            for (var m = 0; m < 4; m++)
            {
                var cell = match.Groups[3 + m].Value;
                var statusMatch = Regex.Match(cell, @"\*\*(supported|partial|unsupported|not-applicable)\*\*");
                Assert.True(statusMatch.Success, $"Missing explicit bold status for {idPrefix} in {modes[m]}: {cell}");
                counts[modes[m]][statusMatch.Groups[1].Value]++;
            }
        }

        Assert.Equal(expectedCells.OrderBy(x => x, StringComparer.Ordinal), seenCells.OrderBy(x => x, StringComparer.Ordinal));

        // Verify the Per-Mode Cell Status Breakdown table in the document matches the parsed counts exactly
        foreach (var (modeKey, docLabel) in new[]
        {
            ("Projectless VB", "**Projectless VB `App_Code`**"),
            ("Semantic VB", "**Semantic VB**"),
            ("Semantic C#", "**Semantic C#**"),
            ("Admitted IL", "**Admitted IL**")
        })
        {
            var c = counts[modeKey];
            var total = c["supported"] + c["partial"] + c["unsupported"] + c["not-applicable"];
            var expectedRow = $"| {docLabel} | {c["supported"]} | {c["partial"]} | {c["unsupported"]} | {c["not-applicable"]} | {total} |";
            Assert.Contains(expectedRow, doc);
        }
    }
}
