using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class VisualBasicWebFormsBridgeTrioTests
{
    [Fact]
    public async Task Issue762_Outer_local_block_assignment_and_relative_base_preserve_sql_terminal_while_stale_block_local_and_wrong_namespace_base_fail_closed()
    {
        using var temp = new TempDirectory();

        // 1. Positive regression boundary (418a2536 -> 74776b0b):
        //    - Handler declares an outer local receiver `Dim service` and assigns `service = New OrderService()`
        //      inside an `If` block, then invokes `service.SubmitOrder(requestId)` AFTER `End If`.
        //    - `OrderService` delegates through a partial/inherited repository (`Acme.App.OrderRepository`
        //      with `Imports Acme.Core` and `Inherits Data.RepositoryBase` where `Acme.Core.Data.RepositoryBase`
        //      is split across two partial declarations and owns `Protected SQLDA As SqlGateway`) into an
        //      overloaded `SqlGateway.ExecProc_Scalar(String, ArrayList)` vs `(String, ParameterEntry())`
        //      and reaches the SQL terminal (`combined.paths.surface-evidence.v1` -> `sql-query`).
        var webRepo = Path.Combine(temp.Path, "issue762-positive-web");
        Directory.CreateDirectory(Path.Combine(webRepo, "Pages"));
        Directory.CreateDirectory(Path.Combine(webRepo, "App_Code"));
        File.WriteAllText(Path.Combine(webRepo, "Pages", "OrderReview.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="OrderReview.aspx.vb" Inherits="Acme.Web.OrderReviewPage" %>
            <asp:Button ID="SubmitButton" runat="server" OnClick="SubmitButton_Click" />
            """);
        File.WriteAllText(Path.Combine(webRepo, "Pages", "OrderReview.aspx.vb"), """
            Imports System
            Imports Acme.App

            Namespace Acme.Web
                Public Partial Class OrderReviewPage
                    Inherits System.Web.UI.Page

                    Protected Sub SubmitButton_Click(sender As Object, e As EventArgs)
                        Dim service
                        If sender IsNot Nothing Then
                            service = New OrderService()
                        End If
                        service.SubmitOrder("order-101")
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(webRepo, "App_Code", "OrderService.vb"), """
            Imports System.Collections
            Imports Acme.Core

            Namespace Acme.App
                Public Class OrderService
                    Private ReadOnly repo As New OrderRepository()

                    Public Sub SubmitOrder(orderId As String)
                        repo.SaveOrder(orderId)
                    End Sub
                End Class

                Public Partial Class OrderRepository
                    Inherits Data.RepositoryBase

                    Public Sub SaveOrder(orderId As String)
                        Dim parameters As New ArrayList()
                        SQLDA.ExecProc_Scalar("dbo.SaveOrder", parameters)
                    End Sub
                End Class

                Public Partial Class OrderRepository
                    Public Sub HelperNoOp()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(webRepo);

        var backendRepo = Path.Combine(temp.Path, "issue762-positive-backend");
        Directory.CreateDirectory(Path.Combine(backendRepo, "Data"));
        File.WriteAllText(Path.Combine(backendRepo, "Data", "RepositoryBase.Part1.vb"), """
            Namespace Acme.Core.Data
                Public Partial Class RepositoryBase
                    Protected SQLDA As SqlGateway
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(backendRepo, "Data", "RepositoryBase.Part2.vb"), """
            Namespace Acme.Core.Data
                Public Partial Class RepositoryBase
                    Protected Sub ResetGateway()
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(backendRepo, "Data", "SqlGateway.vb"), """
            Imports System.Collections
            Imports System.Data.SqlClient

            Namespace Acme.Core.Data
                Public Class ParameterEntry
                End Class

                Public Class SqlGateway
                    Public Function ExecProc_Scalar(procName As String, parameters As ArrayList) As Object
                        Dim cmd As New SqlCommand()
                        Return cmd.ExecuteScalar()
                    End Function

                    Public Function ExecProc_Scalar(procName As String, parameters As ParameterEntry()) As Object
                        Return Nothing
                    End Function
                End Class
            End Namespace
            """);
        Commit(backendRepo);

        var (_, webIndex) = ScanAndWriteIndex(temp, webRepo, "issue762-web");
        var (_, backendIndex) = ScanAndWriteIndex(temp, backendRepo, "issue762-backend");
        var combinedIndex = Path.Combine(temp.Path, "issue762-positive-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([webIndex, backendIndex], combinedIndex, ["web", "backend"]));

        var positivePacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(combinedIndex, Path.Combine(temp.Path, "issue762-positive-packet"), MaxDepth: 12));
        Assert.NotEmpty(positivePacket.EventChains);
        Assert.All(positivePacket.EventChains, positiveChain =>
        {
            Assert.Equal("sql-query", positiveChain.TerminalKind);
            Assert.Equal("supported-terminal-reached", positiveChain.TraversalObservation?.StopState);
            Assert.Equal(1, positiveChain.TraversalObservation?.DistinctReachableTerminalCount);
            Assert.Contains("projectless-vb-receiver-bridge", positiveChain.TraversalObservation?.TraversedEdgeKinds ?? []);
            Assert.Contains("surface-evidence", positiveChain.TraversalObservation?.TraversedEdgeKinds ?? []);
            Assert.Contains("combined.paths.projectless-vb-receiver-bridge.v1", positiveChain.TraversalObservation?.TraversedRuleIds ?? []);
            Assert.Contains("combined.paths.surface-evidence.v1", positiveChain.TraversalObservation?.TraversedRuleIds ?? []);
            Assert.Contains(EvidenceTiers.Tier3SyntaxOrTextual, positiveChain.EvidenceTiers);
        });
        Assert.NotEmpty(positivePacket.DownstreamBoundaries);

        // 2. Fail-closed lexical scope check:
        //    - Stale block-local `Dim service As New WrongService()` inside `If` must NOT leak after `End If`
        //      or into an `Else` branch; outside `End If`, `service` must resolve to the class field `RightService`
        //      (and when no outer local/field exists, `staleOnly.Run()` must fail closed with
        //      `ProjectlessVisualBasicReceiverCreationUnavailable`).
        var scopeRepo = Path.Combine(temp.Path, "issue762-scope-web");
        Directory.CreateDirectory(Path.Combine(scopeRepo, "Pages"));
        Directory.CreateDirectory(Path.Combine(scopeRepo, "App_Code"));
        File.WriteAllText(Path.Combine(scopeRepo, "Pages", "Scoped.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="Scoped.aspx.vb" Inherits="Acme.Web.ScopedPage" %>
            <asp:Button ID="FieldButton" runat="server" OnClick="FieldButton_Click" />
            <asp:Button ID="ElseButton" runat="server" OnClick="ElseButton_Click" />
            <asp:Button ID="OutOfScopeButton" runat="server" OnClick="OutOfScopeButton_Click" />
            """);
        File.WriteAllText(Path.Combine(scopeRepo, "Pages", "Scoped.aspx.vb"), """
            Imports System
            Imports Acme.App

            Namespace Acme.Web
                Public Partial Class ScopedPage
                    Inherits System.Web.UI.Page

                    Private service As RightService

                    Protected Sub FieldButton_Click(sender As Object, e As EventArgs)
                        If sender Is Nothing Then
                            Dim service As New WrongService()
                        End If
                        service.SaveScoped("after-if")
                    End Sub

                    Protected Sub ElseButton_Click(sender As Object, e As EventArgs)
                        If sender Is Nothing Then
                            Dim service As WrongService = New WrongService()
                        Else
                            service.SaveScoped("in-else")
                        End If
                    End Sub

                    Protected Sub OutOfScopeButton_Click(sender As Object, e As EventArgs)
                        If sender IsNot Nothing Then
                            Dim staleOnly As New WrongService()
                        End If
                        staleOnly.SaveScoped("out-of-scope")
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(scopeRepo, "App_Code", "ScopedServices.vb"), """
            Imports System.Data.SqlClient

            Namespace Acme.App
                Public Class RightService
                    Public Sub SaveScoped(tag As String)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub
                End Class

                Public Class WrongService
                    Public Sub SaveScoped(tag As String)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteScalar()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(scopeRepo);

        var (_, scopeIndex) = ScanAndWriteIndex(temp, scopeRepo, "issue762-scope");
        var scopePacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(scopeIndex, Path.Combine(temp.Path, "issue762-scope-packet"), MaxDepth: 10));

        var fieldChains = scopePacket.EventChains.Where(c => c.HandlerSymbol?.Contains("FieldButton_Click", StringComparison.Ordinal) == true).ToArray();
        Assert.NotEmpty(fieldChains);
        Assert.All(fieldChains, c => Assert.Equal("sql-persistence", c.TerminalKind)); // RightService uses ExecuteNonQuery (persistence), NOT WrongService ExecuteScalar (query)!

        var elseChains = scopePacket.EventChains.Where(c => c.HandlerSymbol?.Contains("ElseButton_Click", StringComparison.Ordinal) == true).ToArray();
        Assert.NotEmpty(elseChains);
        Assert.All(elseChains, c => Assert.Equal("sql-persistence", c.TerminalKind)); // Must NOT leak Then-branch `Dim service As WrongService` into Else!

        var outOfScopeChain = Assert.Single(scopePacket.EventChains, c => c.HandlerSymbol?.Contains("OutOfScopeButton_Click", StringComparison.Ordinal) == true);
        Assert.Null(outOfScopeChain.TerminalKind);
        Assert.Contains(scopePacket.Gaps, gap => gap.Classification == "ProjectlessVisualBasicReceiverCreationUnavailable");

        // 3. Fail-closed mismatched qualified base namespace:
        //    `Inherits Expected.BasePageWithGateway` must NOT match `Other.BasePageWithGateway`
        //    across combined web + backend indexes (nor within a single index when bare symbol
        //    reconciliation cannot collapse onto a sole `Execute` method).
        var mismatchWebRepo = Path.Combine(temp.Path, "issue762-mismatch-web");
        Directory.CreateDirectory(Path.Combine(mismatchWebRepo, "Pages"));
        File.WriteAllText(Path.Combine(mismatchWebRepo, "Pages", "Mismatch.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="Mismatch.aspx.vb" Inherits="Sample.MismatchPage" %>
            <asp:Button ID="RunButton" runat="server" OnClick="RunButton_Click" />
            """);
        File.WriteAllText(Path.Combine(mismatchWebRepo, "Pages", "Mismatch.aspx.vb"), """
            Imports System

            Namespace Sample
                Public Partial Class MismatchPage
                    Inherits Expected.BasePageWithGateway

                    Protected Sub RunButton_Click(sender As Object, e As EventArgs)
                        MyBase.gateway.Execute()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(mismatchWebRepo);

        var mismatchBackendRepo = Path.Combine(temp.Path, "issue762-mismatch-backend");
        Directory.CreateDirectory(Path.Combine(mismatchBackendRepo, "Data"));
        File.WriteAllText(Path.Combine(mismatchBackendRepo, "Data", "OtherBase.vb"), """
            Imports System.Data.SqlClient

            Namespace Other
                Public Class BasePageWithGateway
                    Protected gateway As WrongGateway
                End Class

                Public Class WrongGateway
                    Public Sub Execute()
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteScalar()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(mismatchBackendRepo);

        var (_, mismatchWebIndex) = ScanAndWriteIndex(temp, mismatchWebRepo, "issue762-mismatch-web");
        var (_, mismatchBackendIndex) = ScanAndWriteIndex(temp, mismatchBackendRepo, "issue762-mismatch-backend");
        var mismatchCombinedIndex = Path.Combine(temp.Path, "issue762-mismatch-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([mismatchWebIndex, mismatchBackendIndex], mismatchCombinedIndex, ["web", "backend"]));

        var mismatchPacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(mismatchCombinedIndex, Path.Combine(temp.Path, "issue762-mismatch-packet"), MaxDepth: 10));
        var mismatchChain = Assert.Single(mismatchPacket.EventChains);
        Assert.Null(mismatchChain.TerminalKind);
        Assert.DoesNotContain("projectless-vb-receiver-bridge", mismatchChain.TraversalObservation?.TraversedEdgeKinds ?? []);
        Assert.Contains(mismatchPacket.Gaps, gap => gap.Classification == "ProjectlessVisualBasicReceiverCreationUnavailable");
    }

    [Fact]
    public async Task Issue762_Page_scoped_diagnostics_exclude_unrelated_whole_index_receiver_gaps()
    {
        using var temp = new TempDirectory();
        var repo = Path.Combine(temp.Path, "issue762-multipage");
        Directory.CreateDirectory(Path.Combine(repo, "Pages"));
        Directory.CreateDirectory(Path.Combine(repo, "App_Code"));
        File.WriteAllText(Path.Combine(repo, "Pages", "CleanPage.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="CleanPage.aspx.vb" Inherits="Acme.Web.CleanPage" %>
            <asp:Button ID="SaveButton" runat="server" OnClick="SaveButton_Click" />
            """);
        File.WriteAllText(Path.Combine(repo, "Pages", "CleanPage.aspx.vb"), """
            Imports System
            Imports Acme.App

            Namespace Acme.Web
                Public Partial Class CleanPage
                    Inherits System.Web.UI.Page

                    Protected Sub SaveButton_Click(sender As Object, e As EventArgs)
                        Dim svc As New CleanService()
                        svc.Save("ok")
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(repo, "Pages", "NoisyPage.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="NoisyPage.aspx.vb" Inherits="Acme.Web.NoisyPage" %>
            <asp:Button ID="NoiseButton" runat="server" OnClick="NoiseButton_Click" />
            """);
        File.WriteAllText(Path.Combine(repo, "Pages", "NoisyPage.aspx.vb"), """
            Imports System

            Namespace Acme.Web
                Public Partial Class NoisyPage
                    Inherits System.Web.UI.Page

                    Protected Sub NoiseButton_Click(sender As Object, e As EventArgs)
                        unknownReceiverA.Save("a")
                        unknownReceiverB.Save("b")
                    End Sub
                End Class
            End Namespace
            """);
        // Notice `SaveNoiseHelper.SaveAdapter` contains substring `"Save"` matching CleanPage's `calleeName = "Save"`,
        // which previously caused `WebFormsVisualBasicReceiverBridgeAudit` to misclassify unrelated whole-index gaps as relevant!
        File.WriteAllText(Path.Combine(repo, "App_Code", "Services.vb"), """
            Imports System.Data.SqlClient

            Namespace Acme.App
                Public Class CleanService
                    Public Sub Save(value As String)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub
                End Class

                Public Class SaveNoiseHelper
                    Public Sub SaveAdapter()
                        missingOne.Ping()
                        Dim missingTarget As New CleanService()
                        missingTarget.NonExistentMethod()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(repo);

        var (_, singleIndex) = ScanAndWriteIndex(temp, repo, "issue762-multipage");
        var combinedIndex = Path.Combine(temp.Path, "issue762-multipage-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([singleIndex], combinedIndex, ["web"]));

        var written = await WebFormsModernizationPacketReporter.WriteAsync(
            new(combinedIndex, Path.Combine(temp.Path, "issue762-multipage-packet"), MaxDepth: 10));
        var cleanSurface = written.Packet.Surfaces.Single(s => s.Evidence.FilePath.EndsWith("CleanPage.aspx", StringComparison.Ordinal)).SurfaceId;

        var defaultAudit = WebFormsVisualBasicReceiverBridgeAudit.Run(combinedIndex, written.JsonPath, cleanSurface);
        Assert.Contains("receiverBridgeAudit=valid", defaultAudit);
        // Whole-index counts must NOT appear unless opted in:
        Assert.DoesNotContain(defaultAudit, line => line.StartsWith("receiverBridgeWholeIndexGraphGap.", StringComparison.Ordinal));
        // Unrelated `ProjectlessVisualBasicReceiverCreationUnavailable` gaps from NoisyPage and SaveNoiseHelper (which shares substring "Save") must NOT pollute CleanPage:
        Assert.DoesNotContain(defaultAudit, line => line.StartsWith("receiverBridgeRelevantGraphGap.ProjectlessVisualBasicReceiverCreationUnavailable=", StringComparison.Ordinal));
        // Only CleanPage's own reached external `cmd.ExecuteNonQuery()` target-unavailable gap (1) is relevant, not SaveNoiseHelper's `missingTarget.NonExistentMethod()`:
        Assert.Contains("receiverBridgeRelevantGraphGap.ProjectlessVisualBasicReceiverTargetUnavailable=1", defaultAudit);

        var optInWholeIndexAudit = WebFormsVisualBasicReceiverBridgeAudit.Run(
            combinedIndex,
            written.JsonPath,
            cleanSurface,
            includeWholeIndexDiagnostics: true);
        Assert.Contains("receiverBridgeWholeIndexGraphGap.ProjectlessVisualBasicReceiverCreationUnavailable=3", optInWholeIndexAudit);
        Assert.Contains("receiverBridgeWholeIndexGraphGap.ProjectlessVisualBasicReceiverTargetUnavailable=2", optInWholeIndexAudit);
        Assert.Contains("receiverBridgeRelevantGraphGap.ProjectlessVisualBasicReceiverTargetUnavailable=1", optInWholeIndexAudit);
    }

    [Fact]
    public async Task Issue763_Combined_index_duplicate_member_identity_cannot_cross_authorize_implicit_receiver_bridge()
    {
        using var temp = new TempDirectory();
        var webManifest = Manifest("scan-web-763", "web-repo", "1111111111111111111111111111111111111111");
        var foreignManifest = Manifest("scan-foreign-763", "foreign-repo", "2222222222222222222222222222222222222222");

        const string surface = "webforms-surface:issue763";
        const string handlerSymbol = "Shared.WorkflowPage.Run_Click(Object, System.EventArgs)";
        const string targetMember = "Shared.WorkflowPage.ExecuteStep(String)";

        var page = Fact(webManifest, FactTypes.WebFormsPageDeclared, RuleIds.LegacyWebFormsInventory, "Pages/Workflow.aspx", 1,
            source: surface, target: "Shared.WorkflowPage", contract: "Workflow.aspx",
            ("surfaceIdentity", surface), ("directiveKind", "Page"), ("coverageLabel", "bounded-static-webforms-inventory"));
        var binding = Fact(webManifest, FactTypes.WebFormsEventBindingDeclared, RuleIds.LegacyWebFormsEventBinding, "Pages/Workflow.aspx", 5,
            source: "control:run", target: "handler:run", contract: "Run_Click",
            ("surfaceIdentity", surface), ("eventSourceIdentity", "control:run"), ("eventName", "OnClick"),
            ("controlId", "run"), ("handlerName", "Run_Click"), ("markupFile", "Pages/Workflow.aspx"),
            ("coverageLabel", "bounded-static-webforms-event"));
        var handler = Fact(webManifest, FactTypes.WebFormsHandlerResolved, RuleIds.LegacyWebFormsHandlerResolution, "Pages/Workflow.aspx.vb", 10,
            source: "control:run", target: "handler:run", contract: "Run_Click",
            ("surfaceIdentity", surface), ("bindingFactId", binding.FactId), ("handlerSymbolId", "handler:run"),
            ("handlerSymbol", handlerSymbol), ("handlerName", "Run_Click"), ("controlId", "run"),
            ("eventName", "OnClick"), ("markupFile", "Pages/Workflow.aspx"),
            ("coverageLabel", "reduced-static-webforms-handler"));
        var implicitCall = Fact(webManifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "Pages/Workflow.aspx.vb", 12,
            source: handlerSymbol, target: "ExecuteStep", contract: "ExecuteStep",
            ("argumentCount", "1"), ("argumentTypes", "String"), ("argumentTypeResolution", "explicit-caller-syntax"),
            ("callKind", "SyntaxInvocation"), ("calleeName", "ExecuteStep"), ("callerName", handlerSymbol),
            ("coverageLabel", "syntax-only")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var webEmptyDeclaration = Fact(webManifest, FactTypes.MethodDeclared, RuleIds.VisualBasicSyntaxDeclarations, "Pages/Workflow.aspx.vb", 20,
            source: null, target: "ExecuteStep", contract: null,
            ("containingType", "WorkflowPage"), ("qualifiedContainingType", "Shared.WorkflowPage"),
            ("name", "ExecuteStep"), ("methodName", "ExecuteStep"), ("memberIdentity", targetMember),
            ("parameterCount", "1"), ("parameterTypes", "String")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        // Seed the symbol node in `web` without giving `ExecuteStep` any body evidence in `web`:
        var webSymbolReference = Fact(webManifest, FactTypes.SymbolRelationship, RuleIds.CSharpSemanticSymbolRelationship, "Pages/Workflow.aspx.vb", 20,
            source: "Shared.WorkflowPage", target: targetMember, contract: "Contains",
            ("coverageLabel", "bounded-static-call"));
        var flow = Fact(webManifest, FactTypes.WebFormsEventFlowProjected, RuleIds.LegacyWebFormsEventFlow, "Pages/Workflow.aspx.vb", 10,
            source: handlerSymbol, target: "flow-terminal-unavailable", contract: "Run_Click",
            ("supportingFactIds", $"{handler.FactId},{implicitCall.FactId}"),
            ("supportingEdgeIds", implicitCall.FactId), ("flowClassification", "UnknownAnalysisGap"),
            ("coverageLabel", "reduced-static-webforms-flow"));

        // Foreign index has the exact same textual `SourceSymbol` WITH body evidence and a SQL terminal!
        var foreignDeclaration = Fact(foreignManifest, FactTypes.MethodDeclared, RuleIds.VisualBasicSyntaxDeclarations, "Foreign/Workflow.vb", 20,
            source: null, target: "ExecuteStep", contract: null,
            ("containingType", "WorkflowPage"), ("qualifiedContainingType", "Shared.WorkflowPage"),
            ("name", "ExecuteStep"), ("methodName", "ExecuteStep"), ("memberIdentity", targetMember),
            ("parameterCount", "1"), ("parameterTypes", "String")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var foreignBodyCall = Fact(foreignManifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "Foreign/Workflow.vb", 22,
            source: targetMember, target: "ExecuteScalar", contract: "ExecuteScalar",
            ("argumentCount", "0"), ("callKind", "SyntaxInvocation"), ("calleeName", "ExecuteScalar"),
            ("callerName", targetMember), ("coverageLabel", "syntax-only"), ("receiverName", "cmd")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var foreignTerminal = Fact(foreignManifest, FactTypes.QueryPatternDetected, RuleIds.CSharpSyntaxQueryPattern, "Foreign/Workflow.vb", 23,
            source: targetMember, target: "foreign-query-shape", contract: "query",
            ("operationName", "SELECT"), ("tableName", "orders"), ("columnNames", "id"),
            ("sqlSourceKind", "literal-string"), ("queryShapeHash", "foreign-shape-hash"),
            ("coverageLabel", "bounded-static-query"));

        var webIndex = Path.Combine(temp.Path, "issue763-web.sqlite");
        var foreignIndex = Path.Combine(temp.Path, "issue763-foreign.sqlite");
        SqliteIndexWriter.Write(webIndex, webManifest, [page, binding, handler, implicitCall, webEmptyDeclaration, webSymbolReference, flow]);
        SqliteIndexWriter.Write(foreignIndex, foreignManifest, [foreignDeclaration, foreignBodyCall, foreignTerminal]);

        var combinedIndex = Path.Combine(temp.Path, "issue763-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([webIndex, foreignIndex], combinedIndex, ["web", "foreign"]));

        var graph = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedIndex);
        Assert.DoesNotContain(graph.Edges, edge => edge.EdgeId.StartsWith("projectless-vb-implicit-receiver-bridge:", StringComparison.Ordinal));
        Assert.Contains(graph.Gaps, gap => gap.GapKind == "ProjectlessVisualBasicImplicitReceiverTargetUnavailable");
    }

    [Fact]
    public async Task Issue763_Bounded_single_index_admits_exact_legacy_and_modern_bodies_despite_substring_noise_and_truncates_explicitly_when_limit_exceeded()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("scan-single-763", "single-repo", "3333333333333333333333333333333333333333");
        const string surface = "webforms-surface:issue763-noisy";
        const string handlerSymbol = "Sample.OrderPage.Save_Click(Object, System.EventArgs)";

        var page = Fact(manifest, FactTypes.WebFormsPageDeclared, RuleIds.LegacyWebFormsInventory, "Pages/Orders.aspx", 1,
            source: surface, target: "Sample.OrderPage", contract: "Orders.aspx",
            ("surfaceIdentity", surface), ("directiveKind", "Page"), ("coverageLabel", "bounded-static-webforms-inventory"));
        var binding = Fact(manifest, FactTypes.WebFormsEventBindingDeclared, RuleIds.LegacyWebFormsEventBinding, "Pages/Orders.aspx", 6,
            source: "control:save", target: "handler:save", contract: "Save_Click",
            ("surfaceIdentity", surface), ("eventSourceIdentity", "control:save"), ("eventName", "OnClick"),
            ("controlId", "save"), ("handlerName", "Save_Click"), ("markupFile", "Pages/Orders.aspx"),
            ("coverageLabel", "bounded-static-webforms-event"));
        var handler = Fact(manifest, FactTypes.WebFormsHandlerResolved, RuleIds.LegacyWebFormsHandlerResolution, "Pages/Orders.aspx.vb", 12,
            source: "control:save", target: "handler:save", contract: "Save_Click",
            ("surfaceIdentity", surface), ("bindingFactId", binding.FactId), ("handlerSymbolId", "handler:save"),
            ("handlerSymbol", handlerSymbol), ("handlerName", "Save_Click"), ("controlId", "save"),
            ("eventName", "OnClick"), ("markupFile", "Pages/Orders.aspx"),
            ("coverageLabel", "reduced-static-webforms-handler"));
        var creation = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "Pages/Orders.aspx.vb", 14,
            source: handlerSymbol, target: "ZzOrderGateway", contract: "ZzOrderGateway",
            ("assignedTo", "gw"), ("callKind", "SyntaxObjectCreation"), ("calleeContainingType", "ZzOrderGateway"),
            ("calleeName", "ZzOrderGateway"), ("callerName", handlerSymbol), ("coverageLabel", "syntax-only")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var call = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "Pages/Orders.aspx.vb", 15,
            source: handlerSymbol, target: "Run", contract: "Run",
            ("argumentCount", "1"), ("callKind", "SyntaxInvocation"), ("calleeName", "Run"),
            ("callerName", handlerSymbol), ("coverageLabel", "syntax-only"), ("receiverName", "gw")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var gatewayType = Fact(manifest, FactTypes.TypeDeclared, RuleIds.VisualBasicSyntaxDeclarations, "App_Code/ZzOrderGateway.vb", 1,
            source: null, target: "ZzOrderGateway", contract: null,
            ("kind", "class"), ("name", "ZzOrderGateway"), ("qualifiedName", "Sample.ZzOrderGateway"), ("baseTypes", "")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        // Declaration WITHOUT `memberIdentity` (legacy syntax declaration shape) whose body uses slash-arity `Sample.ZzOrderGateway.Run/1`:
        var legacyDeclaration = Fact(manifest, FactTypes.MethodDeclared, RuleIds.VisualBasicSyntaxDeclarations, "App_Code/ZzOrderGateway.vb", 5,
            source: null, target: "Run", contract: null,
            ("containingType", "ZzOrderGateway"), ("qualifiedContainingType", "Sample.ZzOrderGateway"),
            ("name", "Run"), ("methodName", "Run"), ("parameterCount", "1")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var bodyCall = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "App_Code/ZzOrderGateway.vb", 7,
            source: "Sample.ZzOrderGateway.Run/1", target: "ExecuteNonQuery", contract: "ExecuteNonQuery",
            ("argumentCount", "0"), ("callKind", "SyntaxInvocation"), ("calleeName", "ExecuteNonQuery"),
            ("callerName", "Sample.ZzOrderGateway.Run/1"), ("coverageLabel", "syntax-only"), ("receiverName", "cmd")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var terminal = Fact(manifest, FactTypes.QueryPatternDetected, RuleIds.CSharpSyntaxQueryPattern, "App_Code/ZzOrderGateway.vb", 8,
            source: "Sample.ZzOrderGateway.Run/1", target: "orders-insert-shape", contract: "query",
            ("operationName", "INSERT"), ("tableName", "orders"), ("columnNames", "id"),
            ("sqlSourceKind", "literal-string"), ("queryShapeHash", "orders-insert-hash"),
            ("coverageLabel", "bounded-static-query"));
        var flow = Fact(manifest, FactTypes.WebFormsEventFlowProjected, RuleIds.LegacyWebFormsEventFlow, "Pages/Orders.aspx.vb", 12,
            source: handlerSymbol, target: "flow-terminal-unavailable", contract: "Save_Click",
            ("supportingFactIds", $"{handler.FactId},{creation.FactId},{call.FactId}"),
            ("supportingEdgeIds", $"{creation.FactId},{call.FactId}"), ("flowClassification", "UnknownAnalysisGap"),
            ("coverageLabel", "reduced-static-webforms-flow"));

        // Add 150 broad substring-matching noise facts (`AaNoise0001.RunHelper()`) that sort BEFORE `Sample.ZzOrderGateway.Run/1`,
        // while `MaxInputFacts` is capped at 80!
        var facts = new List<CodeFact> { page, binding, handler, creation, call, gatewayType, legacyDeclaration, bodyCall, terminal, flow };
        for (var i = 1; i <= 150; i++)
        {
            facts.Add(Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "App_Code/Noise.vb", i,
                source: $"AaNoise{i:D4}.RunHelper()", target: "NoOp", contract: "NoOp",
                ("argumentCount", "0"), ("callKind", "SyntaxInvocation"), ("calleeName", "NoOp"),
                ("callerName", $"AaNoise{i:D4}.RunHelper()"), ("coverageLabel", "syntax-only")) with
            {
                FactId = $"aa-noise-{i:D4}",
                EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
            });
        }

        var index = Path.Combine(temp.Path, "issue763-noisy.sqlite");
        SqliteIndexWriter.Write(index, manifest, facts);

        var packet = await WebFormsModernizationPacketReporter.BuildAsync(
            new(index, Path.Combine(temp.Path, "issue763-noisy-packet"), MaxInputFacts: 80, MaxDepth: 10));
        var chain = Assert.Single(packet.EventChains);
        Assert.Equal("sql-query", chain.TerminalKind);
        Assert.False(packet.Summary.Truncated);

        // And when exact required facts genuinely exceed `MaxInputFacts` (e.g. MaxInputFacts: 3),
        // bounded admission must report explicit reduced/truncated output rather than silently returning an un-truncated no-path result:
        var truncatedPacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(index, Path.Combine(temp.Path, "issue763-truncated-packet"), MaxInputFacts: 3, MaxDepth: 10));
        Assert.True(truncatedPacket.Summary.Truncated);
        Assert.Contains(truncatedPacket.Gaps, gap => gap.Classification == "WebFormsModernizationInputLimitReached");
    }

    [Fact]
    public async Task Issue763_Bounded_single_index_retains_compacted_property_only_body_evidence_for_bridged_method()
    {
        using var temp = new TempDirectory();
        var manifest = Manifest("scan-prop-763", "prop-repo", "4444444444444444444444444444444444444444");
        const string surface = "webforms-surface:issue763-prop";
        const string handlerProjectionSymbol = "Pages/Status.aspx.vb::StatusPage.Check_Click";
        const string handlerBodySymbol = "Sample.StatusPage.Check_Click(Object, System.EventArgs)";
        const string backendMethod = "Sample.StatusReader.ReadFlag()";

        var page = Fact(manifest, FactTypes.WebFormsPageDeclared, RuleIds.LegacyWebFormsInventory, "Pages/Status.aspx", 1,
            source: surface, target: "Sample.StatusPage", contract: "Status.aspx",
            ("surfaceIdentity", surface), ("directiveKind", "Page"), ("coverageLabel", "bounded-static-webforms-inventory"));
        var binding = Fact(manifest, FactTypes.WebFormsEventBindingDeclared, RuleIds.LegacyWebFormsEventBinding, "Pages/Status.aspx", 5,
            source: "control:check", target: "handler:check", contract: "Check_Click",
            ("surfaceIdentity", surface), ("eventSourceIdentity", "control:check"), ("eventName", "OnClick"),
            ("controlId", "check"), ("handlerName", "Check_Click"), ("markupFile", "Pages/Status.aspx"),
            ("coverageLabel", "bounded-static-webforms-event"));
        var handler = Fact(manifest, FactTypes.WebFormsHandlerResolved, RuleIds.LegacyWebFormsHandlerResolution, "Pages/Status.aspx.vb", 10,
            source: "control:check", target: "handler:check", contract: "Check_Click",
            ("surfaceIdentity", surface), ("bindingFactId", binding.FactId), ("handlerSymbolId", "handler:check"),
            ("handlerSymbol", handlerProjectionSymbol), ("handlerName", "Check_Click"), ("controlId", "check"),
            ("eventName", "OnClick"), ("markupFile", "Pages/Status.aspx"),
            ("coverageLabel", "reduced-static-webforms-handler"));
        var creation = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "Pages/Status.aspx.vb", 12,
            source: handlerBodySymbol, target: "StatusReader", contract: "StatusReader",
            ("assignedTo", "reader"), ("callKind", "SyntaxObjectCreation"), ("calleeContainingType", "StatusReader"),
            ("calleeName", "StatusReader"), ("callerName", handlerBodySymbol), ("coverageLabel", "syntax-only")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var call = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "Pages/Status.aspx.vb", 13,
            source: handlerBodySymbol, target: "ReadFlag", contract: "ReadFlag",
            ("argumentCount", "0"), ("callKind", "SyntaxInvocation"), ("calleeName", "ReadFlag"),
            ("callerName", handlerBodySymbol), ("coverageLabel", "syntax-only"), ("receiverName", "reader")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        // First hop bridges syntax-only handler -> syntax-only `StatusCoordinator.Check()`, which then calls semantic `StatusReader.ReadFlag()`
        // whose body contains ONLY a `PropertyAccessed` fact (compacted as `symbol_only = 1` in `bodyFactsCommand`!):
        var coordinatorType = Fact(manifest, FactTypes.TypeDeclared, RuleIds.VisualBasicSyntaxDeclarations, "App_Code/StatusCoordinator.vb", 1,
            source: null, target: "StatusCoordinator", contract: null,
            ("kind", "class"), ("name", "StatusCoordinator"), ("qualifiedName", "Sample.StatusCoordinator"), ("baseTypes", "")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var coordinatorDecl = Fact(manifest, FactTypes.MethodDeclared, RuleIds.VisualBasicSyntaxDeclarations, "App_Code/StatusCoordinator.vb", 4,
            source: null, target: "Check", contract: null,
            ("containingType", "StatusCoordinator"), ("qualifiedContainingType", "Sample.StatusCoordinator"),
            ("name", "Check"), ("methodName", "Check"), ("memberIdentity", "Sample.StatusCoordinator.Check()"),
            ("parameterCount", "0")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var coordinatorReaderCreation = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "App_Code/StatusCoordinator.vb", 5,
            source: "Sample.StatusCoordinator.Check()", target: "StatusReader", contract: "StatusReader",
            ("assignedTo", "reader"), ("callKind", "SyntaxObjectCreation"), ("calleeContainingType", "StatusReader"),
            ("calleeName", "StatusReader"), ("callerName", "Sample.StatusCoordinator.Check()"), ("coverageLabel", "syntax-only")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var coordinatorCall = Fact(manifest, FactTypes.CallEdge, RuleIds.VisualBasicSyntaxCallGraph, "App_Code/StatusCoordinator.vb", 6,
            source: "Sample.StatusCoordinator.Check()", target: "ReadFlag", contract: "ReadFlag",
            ("argumentCount", "0"), ("callKind", "SyntaxInvocation"), ("calleeName", "ReadFlag"),
            ("callerName", "Sample.StatusCoordinator.Check()"), ("coverageLabel", "syntax-only"), ("receiverName", "reader")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var handlerToCoordinatorCreation = creation with
        {
            TargetSymbol = "StatusCoordinator",
            ContractElement = "StatusCoordinator",
            Properties = new SortedDictionary<string, string>(creation.Properties.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal), StringComparer.Ordinal)
            {
                ["assignedTo"] = "coord",
                ["calleeContainingType"] = "StatusCoordinator",
                ["calleeName"] = "StatusCoordinator"
            }
        };
        var handlerToCoordinatorCall = call with
        {
            TargetSymbol = "Check",
            ContractElement = "Check",
            Properties = new SortedDictionary<string, string>(call.Properties.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal), StringComparer.Ordinal)
            {
                ["calleeName"] = "Check",
                ["receiverName"] = "coord"
            }
        };
        var readerType = Fact(manifest, FactTypes.TypeDeclared, RuleIds.VisualBasicSyntaxDeclarations, "Services/StatusReader.vb", 1,
            source: null, target: "StatusReader", contract: null,
            ("kind", "class"), ("name", "StatusReader"), ("qualifiedName", "Sample.StatusReader"), ("baseTypes", "")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var semanticDeclaration = FactFactory.Create(
            manifest,
            FactTypes.MethodDeclared,
            RuleIds.VisualBasicSemanticDeclarations,
            EvidenceTiers.Tier1Semantic,
            new("Services/StatusReader.vb", 5, 8, null, "VisualBasicSemanticExtractor", ScannerVersions.VisualBasicSemanticExtractor),
            sourceSymbol: "Sample.StatusReader",
            targetSymbol: backendMethod,
            contractElement: "ReadFlag",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["containingType"] = "Sample.StatusReader",
                ["qualifiedContainingType"] = "Sample.StatusReader",
                ["methodName"] = "ReadFlag",
                ["name"] = "ReadFlag",
                ["memberIdentity"] = backendMethod,
                ["parameterCount"] = "0"
            });
        // Body contains ONLY a `PropertyAccessed` fact (which `CompactFactQuery` compacts as `symbol_only = 1`):
        var propertyOnlyBody = FactFactory.Create(
            manifest,
            FactTypes.PropertyAccessed,
            RuleIds.VisualBasicSemanticPropertyAccess,
            EvidenceTiers.Tier1Semantic,
            new("Services/StatusReader.vb", 6, 6, null, "VisualBasicSemanticExtractor", ScannerVersions.VisualBasicSemanticExtractor),
            sourceSymbol: backendMethod,
            targetSymbol: "Sample.StatusReader.IsEnabled",
            contractElement: "IsEnabled",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "bounded-static-call"
            });
        var decoyPageReadFlag = FactFactory.Create(
            manifest,
            FactTypes.MethodDeclared,
            RuleIds.VisualBasicSemanticDeclarations,
            EvidenceTiers.Tier1Semantic,
            new("Pages/Status.aspx.vb", 20, 22, null, "VisualBasicSemanticExtractor", ScannerVersions.VisualBasicSemanticExtractor),
            sourceSymbol: handlerProjectionSymbol,
            targetSymbol: "Sample.StatusPage.ReadFlag()",
            contractElement: "ReadFlag",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["containingType"] = "Sample.StatusPage",
                ["qualifiedContainingType"] = "Sample.StatusPage",
                ["methodName"] = "ReadFlag",
                ["name"] = "ReadFlag",
                ["memberIdentity"] = "Sample.StatusPage.ReadFlag()",
                ["parameterCount"] = "0"
            });
        var decoyPageCheck = Fact(manifest, FactTypes.MethodDeclared, RuleIds.VisualBasicSyntaxDeclarations, "Pages/Status.aspx.vb", 24,
            source: handlerProjectionSymbol, target: "Sample.StatusPage.Check()", contract: null,
            ("containingType", "StatusPage"), ("qualifiedContainingType", "Sample.StatusPage"),
            ("name", "Check"), ("methodName", "Check"), ("memberIdentity", "Sample.StatusPage.Check()"),
            ("parameterCount", "0")) with
        {
            EvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual
        };
        var flow = Fact(manifest, FactTypes.WebFormsEventFlowProjected, RuleIds.LegacyWebFormsEventFlow, "Pages/Status.aspx.vb", 10,
            source: handlerProjectionSymbol, target: "flow-terminal-unavailable", contract: "Check_Click",
            ("supportingFactIds", $"{handler.FactId},{handlerToCoordinatorCreation.FactId},{handlerToCoordinatorCall.FactId}"),
            ("supportingEdgeIds", $"{handlerToCoordinatorCreation.FactId},{handlerToCoordinatorCall.FactId}"), ("flowClassification", "UnknownAnalysisGap"),
            ("coverageLabel", "reduced-static-webforms-flow"));

        var index = Path.Combine(temp.Path, "issue763-prop.sqlite");
        SqliteIndexWriter.Write(index, manifest,
            [page, binding, handler, handlerToCoordinatorCreation, handlerToCoordinatorCall,
                coordinatorType, coordinatorDecl, coordinatorReaderCreation, coordinatorCall,
                decoyPageCheck, readerType, semanticDeclaration, decoyPageReadFlag, propertyOnlyBody, flow]);

        var packet = await WebFormsModernizationPacketReporter.BuildAsync(
            new(index, Path.Combine(temp.Path, "issue763-prop-packet"), MaxDepth: 10));
        var chain = Assert.Single(packet.EventChains);
        Assert.Contains("exact-method-declaration-and-body-evidence-retained", chain.TraversalObservation?.LeafSourceAvailabilityStates ?? []);
        Assert.DoesNotContain("exact-method-declaration-without-body-evidence", chain.TraversalObservation?.LeafSourceAvailabilityStates ?? []);
    }

    [Fact]
    public async Task Issue764_Equivalent_qualified_and_unqualified_spellings_and_implemented_interfaces_match_overloads_while_ambiguous_or_unsupported_shapes_fail_closed()
    {
        using var temp = new TempDirectory();

        // 1. Positive end-to-end scan:
        //    - Qualified parameter `Sample.Domain.Widget` matched by unqualified argument `Widget`
        //    - Unqualified parameter `Widget` matched by qualified argument `Sample.Domain.Widget`
        //    - Interface parameter `IWidget` matched by `ConcreteWidget` (`Implements IWidget`)
        //    - Base interface parameter `IBaseWidget` matched transitively through `AdvancedWidget` (`Implements ISubWidget` where `Interface ISubWidget : Inherits IBaseWidget`)
        var positiveRepo = Path.Combine(temp.Path, "issue764-positive");
        Directory.CreateDirectory(Path.Combine(positiveRepo, "Pages"));
        Directory.CreateDirectory(Path.Combine(positiveRepo, "App_Code"));
        File.WriteAllText(Path.Combine(positiveRepo, "Pages", "Widgets.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="Widgets.aspx.vb" Inherits="Sample.Web.WidgetsPage" %>
            <asp:Button ID="UnqualifiedArgBtn" runat="server" OnClick="UnqualifiedArgBtn_Click" />
            <asp:Button ID="QualifiedArgBtn" runat="server" OnClick="QualifiedArgBtn_Click" />
            <asp:Button ID="InterfaceArgBtn" runat="server" OnClick="InterfaceArgBtn_Click" />
            <asp:Button ID="TransitiveInterfaceBtn" runat="server" OnClick="TransitiveInterfaceBtn_Click" />
            """);
        File.WriteAllText(Path.Combine(positiveRepo, "Pages", "Widgets.aspx.vb"), """
            Imports System
            Imports Sample.Domain

            Namespace Sample.Web
                Public Partial Class WidgetsPage
                    Inherits System.Web.UI.Page

                    Protected Sub UnqualifiedArgBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New QualifiedParamService()
                        Dim item As New Widget()
                        svc.Save(item)
                    End Sub

                    Protected Sub QualifiedArgBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New UnqualifiedParamService()
                        Dim item As Sample.Domain.Widget = New Sample.Domain.Widget()
                        svc.Save(item)
                    End Sub

                    Protected Sub InterfaceArgBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New InterfaceParamService()
                        Dim item As New ConcreteWidget()
                        svc.Save(item)
                    End Sub

                    Protected Sub TransitiveInterfaceBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New TransitiveInterfaceService()
                        Dim item As New AdvancedWidget()
                        svc.Save(item)
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(positiveRepo, "App_Code", "WidgetDomain.vb"), """
            Imports System.Data.SqlClient

            Namespace Sample.Domain
                Public Interface IBaseWidget
                End Interface

                Public Interface ISubWidget
                    Inherits IBaseWidget
                End Interface

                Public Interface IWidget
                End Interface

                Public Class Widget
                End Class

                Public Class Gadget
                End Class

                Public Class ConcreteWidget
                    Implements IWidget
                End Class

                Public Class AdvancedWidget
                    Implements ISubWidget
                End Class

                Public Class QualifiedParamService
                    Public Sub Save(item As Sample.Domain.Widget)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As Sample.Domain.Gadget)
                    End Sub
                End Class

                Public Class UnqualifiedParamService
                    Public Sub Save(item As Widget)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As Gadget)
                    End Sub
                End Class

                Public Class InterfaceParamService
                    Public Sub Save(item As IWidget)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As Gadget)
                    End Sub
                End Class

                Public Class TransitiveInterfaceService
                    Public Sub Save(item As IBaseWidget)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As Gadget)
                    End Sub
                End Class
            End Namespace
            """);
        Commit(positiveRepo);

        var (positiveScan, positiveSingleIndex) = ScanAndWriteIndex(temp, positiveRepo, "issue764-positive");
        // Verify syntax extractor retains `implementedInterfaces` separately from `baseTypes`:
        var concreteTypeFact = Assert.Single(positiveScan.Facts, f => f.FactType == FactTypes.TypeDeclared
            && f.RuleId == RuleIds.VisualBasicSyntaxDeclarations
            && f.Properties.GetValueOrDefault("qualifiedName") == "Sample.Domain.ConcreteWidget");
        Assert.Equal(string.Empty, concreteTypeFact.Properties.GetValueOrDefault("baseTypes"));
        Assert.Equal("IWidget", concreteTypeFact.Properties.GetValueOrDefault("implementedInterfaces"));

        // Verify BOTH single-index bounded reader and combined-index reader resolve all 4 chains to `sql-persistence`:
        var singlePacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(positiveSingleIndex, Path.Combine(temp.Path, "issue764-single-packet"), MaxDepth: 10));
        Assert.Equal(4, singlePacket.EventChains.Count);
        Assert.All(singlePacket.EventChains, chain => Assert.Equal("sql-persistence", chain.TerminalKind));

        var positiveCombinedIndex = Path.Combine(temp.Path, "issue764-positive-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([positiveSingleIndex], positiveCombinedIndex, ["web"]));
        var combinedPacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(positiveCombinedIndex, Path.Combine(temp.Path, "issue764-combined-packet"), MaxDepth: 10));
        Assert.Equal(4, combinedPacket.EventChains.Count);
        Assert.All(combinedPacket.EventChains, chain => Assert.Equal("sql-persistence", chain.TerminalKind));

        // 2. Negative / fail-closed controls:
        //    - Ambiguous simple name (`Alpha.DupWidget` vs `Beta.DupWidget`)
        //    - Missing declaration (`UnregisteredWidget`)
        //    - Conflicting dual interfaces (`DualWidget` implements both `IFirst` and `ISecond` against `Save(IFirst)` and `Save(ISecond)`)
        //    - Conflicting interface declarations (`Alpha.IDupContract` vs `Beta.IDupContract`)
        //    - Unsupported conversion (`Integer` -> `Long`, `ConcreteWidget()` -> `IWidget()`)
        //    - Cross-index duplicate type declaration (`Shared.CrossWidget` declared in two combined source indexes)
        var negativeRepo = Path.Combine(temp.Path, "issue764-negative");
        Directory.CreateDirectory(Path.Combine(negativeRepo, "Pages"));
        Directory.CreateDirectory(Path.Combine(negativeRepo, "App_Code"));
        File.WriteAllText(Path.Combine(negativeRepo, "Pages", "Negative.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="Negative.aspx.vb" Inherits="Sample.Web.NegativePage" %>
            <asp:Button ID="AmbiguousSimpleArgBtn" runat="server" OnClick="AmbiguousSimpleArgBtn_Click" />
            <asp:Button ID="AmbiguousSimpleParamBtn" runat="server" OnClick="AmbiguousSimpleParamBtn_Click" />
            <asp:Button ID="MissingDeclBtn" runat="server" OnClick="MissingDeclBtn_Click" />
            <asp:Button ID="DualInterfaceBtn" runat="server" OnClick="DualInterfaceBtn_Click" />
            <asp:Button ID="AmbiguousInterfaceBtn" runat="server" OnClick="AmbiguousInterfaceBtn_Click" />
            <asp:Button ID="UnsupportedConversionBtn" runat="server" OnClick="UnsupportedConversionBtn_Click" />
            <asp:Button ID="CrossIndexDupBtn" runat="server" OnClick="CrossIndexDupBtn_Click" />
            """);
        File.WriteAllText(Path.Combine(negativeRepo, "Pages", "Negative.aspx.vb"), """
            Imports System
            Imports Sample.Domain

            Namespace Sample.Web
                Public Partial Class NegativePage
                    Inherits System.Web.UI.Page

                    Protected Sub AmbiguousSimpleArgBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New AmbiguousArgService()
                        Dim item As DupWidget = Nothing
                        svc.Save(item)
                    End Sub

                    Protected Sub AmbiguousSimpleParamBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New AmbiguousParamService()
                        Dim item As New Alpha.DupWidget()
                        svc.Save(item)
                    End Sub

                    Protected Sub MissingDeclBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New MissingDeclService()
                        Dim item As UnregisteredWidget = Nothing
                        svc.Save(item)
                    End Sub

                    Protected Sub DualInterfaceBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New DualInterfaceService()
                        Dim item As New DualWidget()
                        svc.Save(item)
                    End Sub

                    Protected Sub AmbiguousInterfaceBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New AmbiguousInterfaceService()
                        Dim item As New AmbiguousContractWidget()
                        svc.Save(item)
                    End Sub

                    Protected Sub UnsupportedConversionBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New UnsupportedConversionService()
                        Dim count As Integer = 1
                        svc.Save(count)
                    End Sub

                    Protected Sub CrossIndexDupBtn_Click(sender As Object, e As EventArgs)
                        Dim svc As New CrossIndexService()
                        Dim item As New SharedNs.CrossWidget()
                        svc.Save(item)
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(negativeRepo, "App_Code", "NegativeDomain.vb"), """
            Imports System.Data.SqlClient

            Namespace Alpha
                Public Class DupWidget
                End Class

                Public Interface IDupContract
                End Interface
            End Namespace

            Namespace Beta
                Public Class DupWidget
                End Class

                Public Interface IDupContract
                End Interface
            End Namespace

            Namespace SharedNs
                Public Interface ICrossContract
                End Interface

                Public Class CrossWidget
                    Implements ICrossContract
                End Class
            End Namespace

            Namespace Sample.Domain
                Public Interface IFirst
                End Interface

                Public Interface ISecond
                End Interface

                Public Class DualWidget
                    Implements IFirst, ISecond
                End Class

                Public Class AmbiguousContractWidget
                    Implements IDupContract
                End Class

                Public Class OtherOption
                End Class

                Public Class AmbiguousArgService
                    Public Sub Save(item As Alpha.DupWidget)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As OtherOption)
                    End Sub
                End Class

                Public Class AmbiguousParamService
                    Public Sub Save(item As DupWidget)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As OtherOption)
                    End Sub
                End Class

                Public Class MissingDeclService
                    Public Sub Save(item As IFirst)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As OtherOption)
                    End Sub
                End Class

                Public Class DualInterfaceService
                    Public Sub Save(item As IFirst)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As ISecond)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteScalar()
                    End Sub
                End Class

                Public Class AmbiguousInterfaceService
                    Public Sub Save(item As Alpha.IDupContract)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As OtherOption)
                    End Sub
                End Class

                Public Class UnsupportedConversionService
                    Public Sub Save(item As Long)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As String)
                    End Sub
                End Class

                Public Class CrossIndexService
                    Public Sub Save(item As SharedNs.ICrossContract)
                        Dim cmd As New SqlCommand()
                        cmd.ExecuteNonQuery()
                    End Sub

                    Public Sub Save(item As OtherOption)
                    End Sub
                End Class
            End Namespace
            """);
        Commit(negativeRepo);

        var dupRepo = Path.Combine(temp.Path, "issue764-duplicate");
        Directory.CreateDirectory(dupRepo);
        File.WriteAllText(Path.Combine(dupRepo, "DuplicateCrossWidget.vb"), """
            Namespace SharedNs
                Public Class CrossWidget
                End Class
            End Namespace
            """);
        Commit(dupRepo);

        var (_, negativeIndex) = ScanAndWriteIndex(temp, negativeRepo, "issue764-neg");
        var (_, dupIndex) = ScanAndWriteIndex(temp, dupRepo, "issue764-dup");
        var negativeCombined = Path.Combine(temp.Path, "issue764-negative-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([negativeIndex, dupIndex], negativeCombined, ["web", "dup"]));

        var negativePacket = await WebFormsModernizationPacketReporter.BuildAsync(
            new(negativeCombined, Path.Combine(temp.Path, "issue764-negative-packet"), MaxDepth: 10));
        Assert.Equal(7, negativePacket.EventChains.Count);
        Assert.All(negativePacket.EventChains, chain => Assert.Null(chain.TerminalKind));
        Assert.Contains(negativePacket.Gaps, gap => gap.Classification == "ProjectlessVisualBasicReceiverTargetAmbiguous");
        Assert.Contains(negativePacket.Gaps, gap => gap.Classification == "ProjectlessVisualBasicReceiverTargetUnavailable");
    }

    [Fact]
    public async Task Issue762_Shared_downstream_receiver_gap_preserves_complete_chain_and_surface_associations_past_64_chains()
    {
        using var temp = new TempDirectory();
        var repo = Path.Combine(temp.Path, "issue762-shared-70-chains");
        Directory.CreateDirectory(Path.Combine(repo, "Pages"));
        Directory.CreateDirectory(Path.Combine(repo, "App_Code"));

        const int pageCount = 70;
        for (var i = 1; i <= pageCount; i++)
        {
            File.WriteAllText(Path.Combine(repo, "Pages", $"Page{i:D3}.aspx"), $"""
                <%@ Page Language="VB" AutoEventWireup="false" CodeFile="Page{i:D3}.aspx.vb" Inherits="Acme.Web.Page{i:D3}" %>
                <asp:Button ID="GoButton" runat="server" OnClick="GoButton_Click" />
                """);
            File.WriteAllText(Path.Combine(repo, "Pages", $"Page{i:D3}.aspx.vb"), $"""
                Imports System
                Imports Acme.App

                Namespace Acme.Web
                    Public Partial Class Page{i:D3}
                        Inherits System.Web.UI.Page

                        Protected Sub GoButton_Click(sender As Object, e As EventArgs)
                            Dim helper As New SharedBrokenHelper()
                            helper.RunShared()
                        End Sub
                    End Class
                End Namespace
                """);
        }

        File.WriteAllText(Path.Combine(repo, "App_Code", "SharedBrokenHelper.vb"), """
            Namespace Acme.App
                Public Class SharedBrokenHelper
                    Public Sub RunShared()
                        unresolvedGateway.Execute()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(repo);

        var (_, index) = ScanAndWriteIndex(temp, repo, "issue762-shared-70");
        var packet = await WebFormsModernizationPacketReporter.BuildAsync(
            new(index, Path.Combine(temp.Path, "issue762-shared-70-packet"), MaxDepth: 10));

        Assert.Equal(pageCount, packet.Surfaces.Count);
        Assert.Equal(pageCount, packet.EventChains.Count);
        Assert.False(packet.Summary.Truncated);

        var sharedGap = Assert.Single(packet.Gaps, gap => gap.Classification == "ProjectlessVisualBasicReceiverCreationUnavailable");
        Assert.False(sharedGap.SafeMetadata.ContainsKey("chainIdsTruncated"));
        Assert.False(sharedGap.SafeMetadata.ContainsKey("surfaceIdsTruncated"));

        var associatedChains = sharedGap.SafeMetadata["chainIds"].Split(';', StringSplitOptions.RemoveEmptyEntries);
        var associatedSurfaces = sharedGap.SafeMetadata["surfaceIds"].Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(pageCount, associatedChains.Length);
        Assert.Equal(pageCount, associatedSurfaces.Length);
        Assert.All(packet.EventChains, chain => Assert.Contains(chain.ChainId, associatedChains));
        Assert.All(packet.Surfaces, surface => Assert.Contains(surface.SurfaceId, associatedSurfaces));
    }

    [Fact]
    public void Issue762_Lambda_local_and_parameter_receivers_resolve_in_syntax_fallback_without_leaking_past_lambda_or_falling_back_to_shadowed_fields()
    {
        using var temp = new TempDirectory();
        var repo = Path.Combine(temp.Path, "issue762-lambda-scope");
        Directory.CreateDirectory(repo);
        File.WriteAllText(Path.Combine(repo, "LambdaScope.vb"), """
            Imports System
            Imports System.Data.SqlClient

            Namespace Acme.App
                Public Class Widget
                End Class

                Public Class FieldGateway
                End Class

                Public Class LambdaService
                End Class

                Public Class LambdaHost
                    Private cmd As FieldGateway
                    Private svc As FieldGateway

                    Public Sub ExecuteWork()
                        Dim runDb = Sub()
                            Dim cmd As SqlCommand = GetCommand()
                            cmd.ExecuteNonQuery()
                        End Sub

                        Dim runTypedParam = Sub(item As Widget, svc As LambdaService)
                            svc.Process(item)
                        End Sub

                        Dim runShadowedUntyped = Sub(svc)
                            svc.ProcessUntyped()
                        End Sub

                        cmd.AfterLambdaCall()
                    End Sub

                    Private Function GetCommand() As SqlCommand
                        Return Nothing
                    End Function
                End Class
            End Namespace
            """);

        var manifest = Manifest("scan-lambda-762", "lambda-repo", "5555555555555555555555555555555555555555");
        var facts = VisualBasicSyntaxExtractor.Extract(repo, manifest, FileInventory.Collect(repo), null);

        // 1. Multiline lambda-local `Dim cmd As SqlCommand = GetCommand()` followed by `cmd.ExecuteNonQuery()`:
        //    must retain `receiverType = SqlCommand` and emit `DatabaseOperationCandidate` (not reject the lambda local or fall back to `FieldGateway`)!
        var executeNonQueryCall = Assert.Single(facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
            && fact.Properties.GetValueOrDefault("calleeName") == "ExecuteNonQuery");
        Assert.Equal("SqlCommand", executeNonQueryCall.Properties.GetValueOrDefault("receiverType"));
        Assert.Contains(facts, fact =>
            fact.FactType == FactTypes.DatabaseOperationCandidate
            && fact.RuleId == RuleIds.VisualBasicSyntaxDatabaseOperation
            && fact.Properties.GetValueOrDefault("methodName") == "ExecuteNonQuery"
            && fact.Properties.GetValueOrDefault("operationKind") == "execute-candidate");

        // 2. Lambda parameters `Sub(item As Widget, svc As LambdaService)` resolve both receiverType and argumentTypes:
        var typedParamCall = Assert.Single(facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
            && fact.Properties.GetValueOrDefault("calleeName") == "Process");
        Assert.Equal("LambdaService", typedParamCall.Properties.GetValueOrDefault("receiverType"));
        Assert.Equal("Widget", typedParamCall.Properties.GetValueOrDefault("argumentTypes"));

        // 3. Untyped lambda parameter `Sub(svc)` shadows `Private svc As FieldGateway` and must fail closed (no `receiverType`):
        var shadowedUntypedCall = Assert.Single(facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
            && fact.Properties.GetValueOrDefault("calleeName") == "ProcessUntyped");
        Assert.False(shadowedUntypedCall.Properties.ContainsKey("receiverType"));

        // 4. After the lambda ends, `cmd.AfterLambdaCall()` must NOT see the lambda-local `SqlCommand`; it resolves the class field `FieldGateway`:
        var afterLambdaCall = Assert.Single(facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
            && fact.Properties.GetValueOrDefault("calleeName") == "AfterLambdaCall");
        Assert.Equal("FieldGateway", afterLambdaCall.Properties.GetValueOrDefault("receiverType"));
    }

    [Fact]
    public async Task Issue762_Receiver_bridge_audit_reports_partial_coverage_and_unclassified_gaps_when_surface_reachability_truncates()
    {
        using var temp = new TempDirectory();
        var repo = Path.Combine(temp.Path, "issue762-audit-truncation");
        Directory.CreateDirectory(Path.Combine(repo, "Pages"));
        Directory.CreateDirectory(Path.Combine(repo, "App_Code"));
        File.WriteAllText(Path.Combine(repo, "Pages", "DeepPage.aspx"), """
            <%@ Page Language="VB" AutoEventWireup="false" CodeFile="DeepPage.aspx.vb" Inherits="Acme.Web.DeepPage" %>
            <asp:Button ID="GoButton" runat="server" OnClick="GoButton_Click" />
            """);
        File.WriteAllText(Path.Combine(repo, "Pages", "DeepPage.aspx.vb"), """
            Imports System
            Imports Acme.App

            Namespace Acme.Web
                Public Partial Class DeepPage
                    Inherits System.Web.UI.Page

                    Protected Sub GoButton_Click(sender As Object, e As EventArgs)
                        Dim hop1 As New Hop1Service()
                        hop1.Step1()
                    End Sub
                End Class
            End Namespace
            """);
        File.WriteAllText(Path.Combine(repo, "App_Code", "DeepChain.vb"), """
            Namespace Acme.App
                Public Class Hop1Service
                    Public Sub Step1()
                        Dim hop2 As New Hop2Service()
                        hop2.Step2()
                    End Sub
                End Class

                Public Class Hop2Service
                    Public Sub Step2()
                        Dim hop3 As New Hop3Service()
                        hop3.Step3()
                    End Sub
                End Class

                Public Class Hop3Service
                    Public Sub Step3()
                        unresolvedDownstreamReceiver.Execute()
                    End Sub
                End Class
            End Namespace
            """);
        Commit(repo);

        var (_, singleIndex) = ScanAndWriteIndex(temp, repo, "issue762-audit-trunc");
        var combinedIndex = Path.Combine(temp.Path, "issue762-audit-trunc-combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([singleIndex], combinedIndex, ["web"]));

        var written = await WebFormsModernizationPacketReporter.WriteAsync(
            new(combinedIndex, Path.Combine(temp.Path, "issue762-audit-trunc-packet"), MaxDepth: 12));
        var surfaceId = Assert.Single(written.Packet.Surfaces).SurfaceId;

        // Unbounded (default 32 hops / 20,000 nodes) reaches `Hop3Service.Step3()` completely:
        var completeAudit = WebFormsVisualBasicReceiverBridgeAudit.Run(combinedIndex, written.JsonPath, surfaceId);
        Assert.Contains("receiverBridgeAudit=valid", completeAudit);
        Assert.Contains("receiverBridgeSurfaceReachability=complete", completeAudit);
        Assert.Contains("receiverBridgeSurfaceReachabilityTruncated=false", completeAudit);
        Assert.Contains("receiverBridgeRelevantGraphGap.ProjectlessVisualBasicReceiverCreationUnavailable=1", completeAudit);

        // Depth-truncated (`maxSurfaceTraversalDepth: 1`) must NOT claim `receiverBridgeAudit=valid` or silently drop the unvisited downstream gap:
        var depthTruncatedAudit = WebFormsVisualBasicReceiverBridgeAudit.Run(
            combinedIndex,
            written.JsonPath,
            surfaceId,
            maxSurfaceTraversalDepth: 1);
        Assert.Contains("receiverBridgeAudit=partial", depthTruncatedAudit);
        Assert.DoesNotContain("receiverBridgeAudit=valid", depthTruncatedAudit);
        Assert.Contains("receiverBridgeSurfaceReachability=partial", depthTruncatedAudit);
        Assert.Contains("receiverBridgeSurfaceReachabilityTruncated=true", depthTruncatedAudit);
        Assert.Contains("receiverBridgeSurfaceReachabilityLimitReasons=depth", depthTruncatedAudit);
        Assert.Contains("receiverBridgeUnclassifiedTruncatedGraphGap.ProjectlessVisualBasicReceiverCreationUnavailable=1", depthTruncatedAudit);

        // Node-limit-truncated (`maxSurfaceTraversalVisitedNodes: 2`) must likewise report partial reachability and `visited-nodes`:
        var nodeTruncatedAudit = WebFormsVisualBasicReceiverBridgeAudit.Run(
            combinedIndex,
            written.JsonPath,
            surfaceId,
            maxSurfaceTraversalVisitedNodes: 2);
        Assert.Contains("receiverBridgeAudit=partial", nodeTruncatedAudit);
        Assert.DoesNotContain("receiverBridgeAudit=valid", nodeTruncatedAudit);
        Assert.Contains("receiverBridgeSurfaceReachability=partial", nodeTruncatedAudit);
        Assert.Contains("receiverBridgeSurfaceReachabilityTruncated=true", nodeTruncatedAudit);
        Assert.Contains("receiverBridgeSurfaceReachabilityLimitReasons=visited-nodes", nodeTruncatedAudit);
        Assert.Contains("receiverBridgeUnclassifiedTruncatedGraphGap.ProjectlessVisualBasicReceiverCreationUnavailable=1", nodeTruncatedAudit);
    }

    private static (ScanResult Scan, string IndexPath) ScanAndWriteIndex(TempDirectory temp, string repoPath, string name)
    {
        var outDir = Path.Combine(temp.Path, name + "-scan");
        var scan = ScanEngine.Scan(new ScanOptions(repoPath, outDir));
        var indexPath = Path.Combine(temp.Path, name + ".sqlite");
        SqliteIndexWriter.Write(indexPath, scan.Manifest, scan.Facts);
        return (scan, indexPath);
    }

    private static ScanManifest Manifest(string scanId, string repoName, string commitSha) => new(
        scanId, repoName, null, "dev", commitSha,
        "scanner-test", DateTimeOffset.Parse("2026-09-20T00:00:00Z"), "Level1SemanticAnalysisReduced", "FailedOrPartial",
        [], [], [], ["Synthetic fixture only."], ".", "scan-root-hash", "git-root-hash");

    private static CodeFact Fact(
        ScanManifest manifest,
        string factType,
        string ruleId,
        string path,
        int line,
        string? source,
        string? target,
        string? contract,
        params (string Key, string Value)[] properties) => FactFactory.Create(
            manifest, factType, ruleId, EvidenceTiers.Tier2Structural,
            new(path, line, line, null, "SyntheticFixture", "1.0"),
            sourceSymbol: source, targetSymbol: target, contractElement: contract,
            properties: new SortedDictionary<string, string>(properties.ToDictionary(item => item.Key, item => item.Value), StringComparer.Ordinal));

    private static void Commit(string repo)
    {
        RunGit(repo, "init");
        RunGit(repo, "add", "-A");
        RunGit(repo, "-c", "user.name=TraceMap", "-c", "user.email=tests@example.invalid", "commit", "-m", "synthetic test fixture", "--allow-empty");
    }

    private static void RunGit(string repo, params string[] arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = repo,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git failed: {stderr}");
    }
}
