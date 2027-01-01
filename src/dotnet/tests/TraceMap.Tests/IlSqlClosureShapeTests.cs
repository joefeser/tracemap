using TraceMap.Core;
namespace TraceMap.Tests;

/// <summary>
/// Synthetic closure mirroring the public v12-001 body/edge table: two inner roots
/// plus connection/adapter-build/parameter/exception/crypto/table-mapping/debug
/// helper bodies, run under all five boundary flags. Every refusal here is an
/// enumerated boundary (catalog admission or by-design), never a decoding gap.
/// </summary>
public sealed class IlSqlClosureShapeTests
{
    private static IlSqlLifecycleExtractor.Result Extract(
        IReadOnlyList<IlSqlObjectPathExtractor.Body> bodies, string name,
        bool opaque = true, bool trace = true, bool scalar = true)
        => IlSqlLifecycleExtractor.Extract(
            bodies.Single(body => body.Observation.ObjectBody?.Name == name), bodies, false,
            new(400_000), opaqueRootInitializers: opaque, externalTraceBoundary: trace,
            compiledScalarBoundary: scalar, infoMessageBoundary: true);

    private static IlSqlLifecycleExtractor.Result[] Completing(
        IReadOnlyList<IlSqlObjectPathExtractor.Body> bodies, string name,
        bool opaque = true, bool trace = true, bool scalar = true)
    {
        var result = Extract(bodies, name, opaque, trace, scalar);
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        var completions = result.StateAlternatives is not null
            ? result.StateAlternatives.Where(alternative => alternative.Completion?.Entry is not null)
                .Select(alternative => alternative.Completion!).ToArray()
            : [result];
        Assert.NotEmpty(completions);
        return completions;
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Whole_closure_producer_completes_with_all_boundaries(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var completing = Completing(bodies, "ClosureProduce");
        // The open guard terminates its alternative; the close guard completes on both
        // sides, so every completing alternative carries its own entry identities.
        Assert.Contains(completing, complete => complete.Loops?.Count is 1);
        foreach (var complete in completing)
        {
            var command = Assert.Single(complete.Entry!.Commands);
            Assert.Equal(3, command.Parameters.Count); // sourced 4-arg + two rebuilt from the typed array
            Assert.Single(complete.Executions);
            Assert.Contains("count-exact", Assert.Single(complete.Loops!).Meaning, StringComparison.Ordinal);
            // The crypto-shaped ctor call is qualified by the compiled-scalar boundary.
            var initializer = Assert.Single(complete.OpaqueInitializers!);
            Assert.Single(initializer.CompiledCallees!);
            Assert.Contains("compiled-scalar-normal-return-assumed", complete.Claim, StringComparison.Ordinal);
            Assert.DoesNotContain("computed-string-values-unbound", complete.Claim, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Whole_closure_trace_producer_completes_with_delegate_and_event_log(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var completing = Completing(bodies, "ClosureTraceProduce");
        foreach (var complete in completing)
        {
            Assert.Single(complete.Entry!.Commands);
            Assert.Single(complete.Executions);
            Assert.NotEmpty(complete.InfoMessages!); // subscribe/unsubscribe + callback inspection
            var receipt = Assert.Single(complete.ExternalTraces!);
            Assert.Contains("external-effects-unmodeled", receipt.Boundary, StringComparison.Ordinal);
            Assert.True(receipt.ArgumentsPartial); // debug-name message is an unbound computed string
            Assert.Contains("computed-string-values-unbound", complete.Claim, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Table_mapping_index_reads_refuse_beyond_the_catalog(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureNamesProduce");
        var gap = Assert.Single(result.Gaps);
        Assert.Contains("lifecycle-unknown-call", gap, StringComparison.Ordinal);
        Assert.Contains("get_Item", gap, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Stack_chain_reads_resolve_under_the_trace_boundary(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var completing = Completing(bodies, "ClosureFrameProduce");
        foreach (var complete in completing)
        {
            Assert.True(complete.UnboundStringCount > 0); // frame method name stays unbound
            var receipt = Assert.Single(complete.ExternalTraces!);
            Assert.True(receipt.ArgumentsPartial);
        }
        // Without the external-trace boundary the same chain refuses explicitly.
        var refused = Extract(bodies, "ClosureFrameProduce", trace: false);
        Assert.Contains("lifecycle-stack-chain-boundary", Assert.Single(refused.Gaps), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Input_driven_parameter_sizes_stay_unresolved(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureInputProduce");
        Assert.Contains("lifecycle-integer-unresolved", Assert.Single(result.Gaps), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Custom_exception_construction_throws_terminated_alternatives(string language)
    {
        // The v31 boundary became an admission: the base-constructor call is
        // constructor completion and the throw terminates its alternative.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureExceptionProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Contains(result.StateAlternatives!, alternative => alternative.Outcome == "exceptional-termination");
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Nested_framework_exception_construction_refuses_outside_direct_throw(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureExceptionNestedProduce");
        var gap = Assert.Single(result.Gaps);
        Assert.Contains("lifecycle-unknown-call", gap, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", gap, StringComparison.Ordinal);
        Assert.Contains("member:5:.ctor", gap, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Exception_debug_reads_flow_as_unbound_strings(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var completing = Completing(bodies, "ClosureDescribeProduce");
        foreach (var complete in completing)
        {
            Assert.True(complete.UnboundStringCount > 0);
            var receipt = Assert.Single(complete.ExternalTraces!);
            Assert.True(receipt.ArgumentsPartial); // message and inner message are unbound reads
            Assert.Contains("computed-string-values-unbound", complete.Claim, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Non_primitive_root_arguments_leave_typed_admissions_refusing(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureTypedInputProduce");
        Assert.Contains("lifecycle-info-connection-shape", Assert.Single(result.Gaps), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Zero_constant_state_guards_lower_to_a_nonzero_test_and_fork(string language)
    {
        // Close() compares State != ConnectionState.Closed (Closed == 0), which both
        // compilers lower to ldc.i4.0 + cgt.un; the fork must still be a state test.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        var decisions = result.StateAlternatives!.SelectMany(alternative => alternative.Decisions).ToArray();
        Assert.NotEmpty(decisions);
        Assert.Contains(decisions, decision => decision.Comparison == "not-equal-constant" && decision.Constant == "0");
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Crypto_shaped_ctor_requires_the_compiled_scalar_boundary(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureProduce", scalar: false);
        Assert.NotEmpty(result.Gaps); // without the opt-in the transform body executes and refuses
        Assert.Contains(result.Gaps, gap => gap.Contains("lifecycle-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Closure_completes_on_the_legacy_framework_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var completing = Completing(bodies, "ClosureProduce");
        Assert.Contains(completing, complete => complete.Loops?.Count is 1);
        var traced = Completing(bodies, "ClosureTraceProduce");
        Assert.All(traced, complete => Assert.Single(complete.ExternalTraces!));
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void ByRef_argument_passing_aliases_the_caller_locals(string language)
    {
        // v14-001 outcome B shape: locals passed by reference (ArrayList& and
        // String[]&) into a tracked execute helper; ldloca.s addresses alias the
        // caller's slots and every mutation flows through the aliases.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureByRefProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.Entry);
        var command = Assert.Single(result.Entry.Commands);
        Assert.Equal(2, command.Parameters.Count); // both added through the byref alias
        Assert.Single(result.Executions);
        Assert.Empty(result.Loops ?? []); // ArrayList enumeration is not a loop receipt
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void ByRef_shape_completes_on_the_legacy_framework_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureByRefProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(2, Assert.Single(result.Entry!.Commands).Parameters.Count);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Framework_byref_apis_never_receive_local_addresses(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureByRefFrameworkProduce");
        Assert.NotEmpty(result.Gaps);
        Assert.Null(result.Entry);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Raw_parameter_items_complete_with_identity_preserved(string language)
    {
        // v15-001 outcome B2: constructor-proven SqlParameter allocations join the
        // lifecycle collection, freeze on Add like custom objects, and attach with
        // their exact allocation identity through the enumeration.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureRawParameterProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.Entry);
        var command = Assert.Single(result.Entry.Commands);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Single(result.Executions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Raw_parameter_items_complete_on_the_legacy_framework_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureRawParameterProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(2, Assert.Single(result.Entry!.Commands).Parameters.Count);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void String_items_join_the_collection_with_exact_text(string language)
    {
        // Naming lists built in live bodies: constant strings enter the lifecycle
        // collection unfrozen and flow to parameter names with exact provenance.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureNameListProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Single(Assert.Single(result.Entry!.Commands).Parameters);
        Assert.Single(result.Executions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Cross_assembly_custom_parameters_resolve_through_memberrefs(string language)
    {
        // The custom parameter type lives in the wrapper role assembly; every ctor
        // and getter call from this root is a cross-assembly memberref (the v15
        // follow-up shape). Expected: resolve, inline, complete.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureCrossParameterProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.Entry);
        var command = Assert.Single(result.Entry.Commands);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Single(result.Executions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Null_items_refuse_with_a_self_describing_diagnostic(string language)
    {
        // Declared boundary: null items stay refused; the refusal message stays
        // byte-stable while the found kind and the refusing call identity ride
        // on the result so no report interpretation is needed.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureNullItemProduce");
        Assert.Equal("lifecycle-object-origin:custom/parameter", Assert.Single(result.Gaps));
        var diagnostic = result.ObjectOriginFailure!;
        Assert.Equal("null", diagnostic.Found);
        Assert.Equal("custom/parameter", diagnostic.Expected);
        Assert.Contains("ArrayList", diagnostic.CallIdentity!, StringComparison.Ordinal);
        Assert.Contains("member:3:Add", diagnostic.CallIdentity!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Struct_parameter_construction_completes_into_the_collection(string language)
    {
        // v17-001 root cause: value-type construction lowers to ldloca + CALL (not
        // newobj) on the destination local. The constructed value is a tracked
        // custom stored back into the slot and flows into the collection.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.Entry);
        var command = Assert.Single(result.Entry.Commands);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Single(result.Executions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Struct_parameter_construction_completes_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(2, Assert.Single(result.Entry!.Commands).Parameters.Count);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Struct_wrapped_SqlParameter_property_attaches_directly(string language)
    {
        // The confirmed v17 private consumption shape: the struct itself rides the
        // collection and the loop attaches item.Param (the wrapped SqlParameter).
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructPropertyProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.Entry);
        var command = Assert.Single(result.Entry.Commands);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Single(result.Executions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Struct_wrapped_SqlParameter_property_completes_on_legacy(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructPropertyProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(2, Assert.Single(result.Entry!.Commands).Parameters.Count);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void ExecProc_helper_enumerates_the_byref_list_and_attaches_wrapped_parameters(string language)
    {
        // The confirmed private topology end to end: structs built in the root, the
        // ArrayList handed BY REFERENCE to the execute helper, the helper enumerating
        // it and attaching each struct's wrapped SqlParameter before Fill.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructExecProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.Entry);
        var command = Assert.Single(result.Entry.Commands);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Single(result.Executions);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void ExecProc_byref_topology_completes_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructExecProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(2, Assert.Single(result.Entry!.Commands).Parameters.Count);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Input_null_guards_fork_bounded_alternatives_with_dbnull(string language)
    {
        // v18-001 stop: a struct ctor null-guarding an INPUT-supplied value. The
        // input's nullness is one runtime fact: one fork, two alternatives — the
        // null-assumed path substitutes DBNull.Value, the other keeps the input.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        var expected = language == "vb" ? 6 : 2; // VB forks null x type-name x nested <> x emptiness (shared keys; the digest fix activated the skipped emptiness dimension)
        Assert.Equal(expected, result.StateAlternatives!.Count);
        var entries = result.StateAlternatives.Where(a => a.Completion?.Entry is not null).ToArray();
        Assert.Equal(expected, entries.Length); // every alternative carries entry evidence
        Assert.All(entries, e => Assert.Equal(2, Assert.Single(e.Completion!.Entry!.Commands).Parameters.Count));
        Assert.Contains(result.StateAlternatives.SelectMany(a => a.Decisions),
            d => d.Connection == "input:1" && d.Constant == "null");
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Input_null_guards_fork_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(language == "vb" ? 6 : 2, result.StateAlternatives!.Count); // the emptiness fact forks under ONE key (keying dedup)
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Compounded_state_and_input_forks_stay_within_the_raised_budget(string language)
    {
        // v19-001: two guarded inputs + the open/close state guards compound past
        // the old 8-path bound. The raised capacity keeps every path individually
        // proven; no path is selected or merged.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosurePathBudgetProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        var expectedAlts = language == "vb" ? 13 : 5; // VB adds the shared-key CompareString and <> forks; the digest fix doubles both (the emptiness dimension the mixed-form ordinal shortcut mis-folded away)
        Assert.Equal(expectedAlts, result.StateAlternatives!.Count); // completing + the open-guard throw termination
        Assert.Equal(expectedAlts - 1, result.StateAlternatives.Count(alternative => alternative.Completion is not null));
        Assert.All(result.StateAlternatives.Where(a => a.Completion is not null),
            alternative => Assert.Equal(2, Assert.Single(alternative.Completion!.Entry!.Commands).Parameters.Count));
        var inputs = result.StateAlternatives.SelectMany(a => a.Decisions).Select(d => d.Connection).Distinct().Count(d => d.StartsWith("input:", StringComparison.Ordinal));
        Assert.Equal(1, inputs); // the second parameter is constant-built
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Path_budget_fixture_completes_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosurePathBudgetProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotEmpty(result.StateAlternatives!);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Object_GetType_executes_with_an_untracked_result(string language)
    {
        // v20-001: the last never-executed batch-3 catalog entry — the real memberref
        // returns a SCOPED System.Type, not the unscoped encoding first written.
        // GetType now executes in the collection loop with an untracked result.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(language == "vb" ? 6 : 2, result.StateAlternatives!.Count); // the emptiness fact forks under ONE key (keying dedup)
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Object_GetType_resolves_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(language == "vb" ? 6 : 2, result.StateAlternatives!.Count); // the emptiness fact forks under ONE key (keying dedup)
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Inverted_comparisons_branch_through_bne_un(string language)
    {
        // ECMA-335 has no ceq.un: "not equal" lowers to bne.un (or the ceq
        // inversion). Both forms resolve for proven operand kinds.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        // VB: null x type-eq x the nested <> fork on the assumed-string side; C#: bne.un on ints is concrete.
        Assert.Equal(language == "vb" ? 6 : 2, result.StateAlternatives!.Count); // the emptiness fact forks under ONE key (keying dedup)
    }

    [Theory]
    [InlineData("vb")]
    public void Full_root_mirror_completes_with_the_confirmed_shape(string language)
    {
        // The sanitized full-root mirror: trace preamble with the four-frame
        // stack chain, boxed CInt(Integer), unbound CInt(String) size, VarChar(-1),
        // two-argument ExecProc, close, return.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = IlSqlLifecycleExtractor.Extract(
            bodies.Single(body => body.Observation.ObjectBody?.Name == "ClosureFullRootProduce"), bodies, false,
            new(8_000_000), opaqueRootInitializers: true, externalTraceBoundary: true,
            compiledScalarBoundary: true, infoMessageBoundary: true);
        // Four nullable inputs x nullness x emptiness x open/close state. The
        // digest-correct literal comparison (review round 2) activated the
        // per-string-input emptiness fork the old mixed-form ordinal shortcut
        // silently mis-folded away: the mirror's four-input shape now exceeds
        // the 128-path capacity and refuses with the census naming the genuine
        // runtime families. The two-string production root shape still fits;
        // a census-driven capacity decision is the owner's, as at v30.
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        // The keying dedup (one runtime fact, one fork key) plus the census-driven
        // 256-path capacity completes the four-input mirror again: 217 alternatives
        // (216 entries + the open-guard termination), every emptiness question
        // keyed by ITS input's provenance — three distinct keys, zero site keys.
        Assert.NotNull(result.StateAlternatives);
        Assert.Equal(216, result.StateAlternatives!.Count(a => a.Completion is not null));
        Assert.Equal(217, result.StateAlternatives.Count);
        foreach (var alternative in result.StateAlternatives.Where(a => a.Completion?.Entry is not null))
        {
            var parameters = Assert.Single(alternative.Completion!.Entry!.Commands).Parameters;
            Assert.Equal(6, parameters.Count);
            Assert.Single(parameters, parameter => parameter.Size == -1); // VarChar max
            Assert.Single(parameters, parameter => parameter.Size == 15);
        }
        var emptinessKeys = result.StateAlternatives.SelectMany(a => a.Decisions.Select(d => d.Connection))
            .Where(c => c.StartsWith("string-compare:", StringComparison.Ordinal)).Distinct().ToArray();
        Assert.True(emptinessKeys.Length >= 3, "expected per-input emptiness keys, got: " + string.Join(";", emptinessKeys));
        Assert.DoesNotContain(emptinessKeys, key => key.Contains("string-compare:site", StringComparison.Ordinal));
        // On the null-assumed alternative the string parameter's value is the DBNull substitution.
        Assert.Contains(result.StateAlternatives.SelectMany(a => a.Completion?.Entry?.Commands.SelectMany(c => c.Parameters) ?? []),
            parameter => parameter.ValueOrigin == "dbnull");
    }

    [Theory]
    [InlineData("csharp")]
    public void Identical_literals_compare_equal_by_digest(string language)
    {
        // PR #929 review: two locals from the same interned literal have
        // identical digests — the equality folds TRUE and the entry completes.
        // (Pre-fix, the both-literal branch returned false unconditionally and
        // the SQL-bearing branch was silently dropped.)
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureLiteralEqualityProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Contains(result.StateAlternatives!, a => a.Completion?.Entry is not null);
    }

    [Theory]
    [InlineData("csharp")]
    public void Private_shape_completes_within_the_raised_capacity(string language)
    {
        // v43-001 census decision: the two-string root shape (nullness x4,
        // emptiness x2, state x2) completes with entry candidates at the
        // census-driven 256-path capacity, every alternative carrying its own
        // per-input decision identities.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = IlSqlLifecycleExtractor.Extract(
            bodies.Single(body => body.Observation.ObjectBody?.Name == "ClosurePrivateShapeProduce"), bodies, false,
            new(4_000_000), opaqueRootInitializers: true, externalTraceBoundary: true,
            compiledScalarBoundary: true, infoMessageBoundary: true);
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotEmpty(result.StateAlternatives!);
        Assert.Contains(result.StateAlternatives!, a => a.Completion?.Entry is not null);
        // Independent emptiness questions keep independent keys: two distinct
        // string-compare decision connections for the two string inputs.
        var emptiness = result.StateAlternatives!.SelectMany(a => a.Decisions)
            .Select(d => d.Connection).Where(c => c.StartsWith("string-compare:", StringComparison.Ordinal))
            .Distinct().ToArray();
        Assert.True(emptiness.Length >= 2, "expected per-input emptiness keys, got: " + string.Join(";", emptiness));
    }

    [Theory]
    [InlineData("csharp")]
    public void Round3_unsigned_branches_plain_equality_and_checked_arithmetic(string language)
    {
        // Review round 3: bgt.un.s evaluates unsigned (the MaxValue bit pattern
        // takes the branch — a signed misread skips the entry); two derived
        // plain strings with identical text are equal (the same-form comparison
        // compares texts, never an unconditional false); checked subtraction
        // that cannot overflow keeps walking to the entry.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureRound3Produce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Contains(result.StateAlternatives!, a => a.Completion?.Entry is not null);
    }

    [Theory]
    [InlineData("csharp")]
    public void Concatenations_with_literal_operands_stay_unbound(string language)
    {
        // Review round 5: concatenating a digest-only literal operand keeps the
        // result unbound — the equality consumer forks on a hypothetical, never
        // a concrete comparison against fabricated text.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureConcatDigestProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Contains(result.StateAlternatives!, a => a.Completion?.Entry is not null);
        Assert.Contains(result.StateAlternatives!.SelectMany(a => a.Decisions),
            decision => decision.Connection.Contains("string-compare", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("csharp")]
    public void ToArray_with_incompatible_elements_refuses(string language)
    {
        // Review round 5: Array.Copy throws while copying an incompatible
        // element — the snapshot is not creatable and refuses by name.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureToarrayElementProduce");
        Assert.NotEmpty(result.Gaps);
        Assert.Contains(result.Gaps, gap => gap.Contains("lifecycle-toarray-element", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("csharp")]
    public void Concrete_checked_overflow_refuses_by_name(string language)
    {
        // Review round 3: a concrete checked overflow throws at runtime — the
        // wrapped continuation is an impossible normal-completion path and
        // refuses by name instead of emitting a successful lifecycle.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureOverflowProduce");
        Assert.NotEmpty(result.Gaps);
        Assert.Contains(result.Gaps, gap => gap.Contains("lifecycle-arithmetic-overflow", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Guard_exceptions_throw_terminated_alternatives(string language)
    {
        // v31-001 / the confirmed shape: the custom exception ctor takes the
        // current-method name (unbound), two command texts and an inner that may
        // be a framework exception constructed as an argument. The base call is
        // constructor completion; the constructed inner is an untracked external
        // exception; the throw terminates its alternative; the completing side
        // carries the entry.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.Contains(result.StateAlternatives, alternative => alternative.Outcome == "exceptional-termination");
        var completing = result.StateAlternatives.Where(a => a.Completion?.Entry is not null).ToArray();
        Assert.NotEmpty(completing);
        Assert.All(completing, complete => Assert.Single(Assert.Single(complete.Completion!.Entry!.Commands).Parameters));
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Guard_exceptions_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Contains(result.StateAlternatives!, alternative => alternative.Outcome == "exceptional-termination");
    }

    [Theory]
    [InlineData("vb")]
    public void Byref_forwarding_across_overload_frames_completes(string language)
    {
        // v37-001: addresses crossing frames — the root's names local forwarded
        // root -> Forward -> Run, with stores through both array addresses.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureOverloadProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.NotEmpty(result.StateAlternatives!);
        foreach (var alternative in result.StateAlternatives!.Where(a => a.Completion?.Entry is not null))
            Assert.Single(Assert.Single(alternative.Completion!.Entry!.Commands).Parameters);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Null_origin_forward_passes_the_callee_null_guard(string language)
    {
        // v40-001: the forwarded local stays null-origin on the never-assigned
        // fork path; the callee's null guard compares null against null and folds
        // deterministically (a constant, not a fork), then the copy-back store
        // writes through the forwarded address. The assigned path and the null
        // path both complete and attach different parameter counts.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureNullFoldProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.NotEmpty(result.StateAlternatives!);
        var parameterCounts = result.StateAlternatives!.Where(a => a.Completion?.Entry is not null)
            .Select(a => Assert.Single(a.Completion!.Entry!.Commands).Parameters.Count).ToList();
        Assert.Contains(1, parameterCounts);
        Assert.Contains(0, parameterCounts);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void External_detach_unsubscribe_records_without_claiming_the_subscription(string language)
    {
        // v41-001: the walk's terminal stop — a SECOND RemoveHandler after the
        // matched one. The handler stays tracked-shape (the info-delegate and
        // field checks pass) but is no longer in the connection's subscription
        // set: the detach records as unsubscribe-external, the external
        // subscription itself stays unproven, and the paths complete.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureExternalDetachProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.NotEmpty(result.StateAlternatives!);
        foreach (var alternative in result.StateAlternatives!.Where(a => a.Completion?.Entry is not null))
        {
            Assert.Single(Assert.Single(alternative.Completion!.Entry!.Commands).Parameters);
            Assert.Equal(new[] { "subscribe", "unsubscribe", "unsubscribe-external" },
                alternative.Completion!.InfoMessages!.Select(receipt => receipt.Action).ToArray());
        }
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Strict_comparisons_evaluate_each_opcode_independently(string language)
    {
        // Codex review fix: the value form of cgt computed !(x<y), so EQUAL
        // count-derived ints folded to true and the walk took the empty early
        // return (no entry). Per-opcode strict evaluation folds equal to false
        // and the entry with its parameter completes.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStrictCompareProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotEmpty(result.StateAlternatives!);
        // Pre-fix the equal-int cgt folded TRUE and the walk took the empty
        // early return, leaving zero entry completions.
        var completing = result.StateAlternatives!.Where(a => a.Completion?.Entry is not null).ToArray();
        Assert.NotEmpty(completing);
        foreach (var alternative in completing)
            Assert.Single(Assert.Single(alternative.Completion!.Entry!.Commands).Parameters);
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Fill_returns_an_unbound_count_that_forks(string language)
    {
        // Codex review fix: Fill fabricated Int(0). The count is an unbound
        // integer: a stored > 0 flag forks the rows/no-rows hypothetical, and
        // every completing alternative carries the execution.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureFillCountProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.Contains(result.StateAlternatives!, a => a.Completion?.Entry is not null
            && a.Decisions.Any(d => d.Connection.Contains("computed") || d.Connection.Contains("fill")));
        // Review round 4 (C# shape): the > 0 expression's truth is the NEGATION
        // of the equal-assumption — the zero-assumed alternative completes; the
        // rows-assumed alternative terminates exceptionally.
        if (language == "csharp")
        {
            var completing = Assert.Single(result.StateAlternatives!, a => a.Completion?.Entry is not null);
            Assert.Contains(completing.Decisions, d => d.Connection.Contains("fill") && d.EqualAssumed);
            Assert.Contains(result.StateAlternatives!, a => a.Outcome == "exceptional-termination" && a.Decisions.Any(d => d.Connection.Contains("fill") && !d.EqualAssumed));
        }
    }

    [Theory]
    [InlineData("csharp")]
    public void Unequal_literal_comparisons_refuse_ordering_consumers(string language)
    {
        // Review round 4: a digest mismatch establishes inequality only; the
        // ordering consumer refuses by name instead of reading a fabricated sign.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureUnequalOrderProduce");
        Assert.NotEmpty(result.Gaps);
    }

    [Theory]
    [InlineData("csharp")]
    public void Array_casts_to_a_different_element_type_refuse(string language)
    {
        // Review round 4: the ToArray lowering casts to the array's OWN element
        // type; any other array cast throws at runtime and refuses by name.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureBadCastProduce");
        Assert.NotEmpty(result.Gaps);
        Assert.Contains(result.Gaps, gap => gap.Contains("lifecycle-cast-array-type", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Equality_on_the_fill_count_refuses_by_name(string language)
    {
        // Negative control: no inferred row count. An equality test on the
        // unbound Fill count refuses with the operand kinds named.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureFillZeroProduce");
        Assert.NotEmpty(result.Gaps);
        Assert.Contains(result.Gaps, gap => gap.Contains("lifecycle-equality-unresolved:computed-int:int", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("csharp")]
    public void Boxed_booleans_render_their_runtime_type(string language)
    {
        // Codex review fix: boxing a Boolean left the int representation, so
        // GetType().ToString() rendered System.Int32 and the .NET 1 type-name
        // dispatch took the wrong branch concretely. The boxing instruction's
        // type is retained: the dispatch renders System.Boolean and the entry
        // completes (pre-fix the walk returned the empty dataset with no entry).
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureBoxedTypeProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Contains(result.StateAlternatives!, a => a.Completion?.Entry is not null);
    }

    [Theory]
    [InlineData("csharp")]
    public void Executed_output_parameters_read_back_unknown(string language)
    {
        // Codex review fix: an Output parameter's post-execution value is a
        // database result. The pre-execution origin is stale, so the read is
        // unknown and the dependent string comparison refuses — never a
        // concrete comparison against the initial value.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureOutputValueProduce");
        // The sentinel comparison must never resolve concretely: C# refuses on
        // the unknown's ToString demand; VB's Conversions.ToString keeps it an
        // unbound string and the comparison forks instead.
        Assert.True(result.Gaps.Count > 0
            || result.StateAlternatives!.Any(a => a.Decisions.Any(d => d.Connection.Contains("string-compare", StringComparison.Ordinal))),
            "the pre-execution sentinel must not compare concretely");
    }

    [Theory]
    [InlineData("vb")]
    public void Field_addresses_deref_store_and_never_escape(string language)
    {
        // v36-001: ldflda on a tracked holder passed ByRef — the address
        // dereferences, stores through the callee, and completes.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureFieldAddressProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotEmpty(result.StateAlternatives!);
    }

    [Theory]
    [InlineData("vb")]
    public void Indexed_for_loops_complete_with_exact_counts(string language)
    {
        // The Opus battery family: sub/sub.ovf, length-1 bounds, the .s branch forms,
        // ArrayList get_Count/get_Item, and Information.IsNothing on tracked values.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureIndexedProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.NotEmpty(result.StateAlternatives!);
        foreach (var alternative in result.StateAlternatives!.Where(a => a.Completion?.Entry is not null))
        {
            var parameters = Assert.Single(alternative.Completion!.Entry!.Commands).Parameters;
            Assert.Equal(2, parameters.Count);
        }
    }

    [Theory]
    [InlineData("vb")]
    public void Typed_element_loads_from_byref_outputs_stay_unknown(string language)
    {
        // v34-001: ldelem from the String()& output parameter — untracked array
        // elements are unknown with no claim; the run completes.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureOutputNamesProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.All(result.StateAlternatives!, a => Assert.NotNull(a.Completion));
    }

    [Theory]
    [InlineData("vb")]
    public void COBOL_period_slicing_feeds_unbound_int_parameters(string language)
    {
        // The 1970s-source pattern: Substring/Mid slice a YYYYMM string into
        // parts; CInt parses them into unbound integer parameter values.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosurePeriodProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.NotNull(result.StateAlternatives);
        Assert.NotEmpty(result.StateAlternatives!);
        // The range check on the unbound month forks: null x empty x > 0 = up to 8 paths.
        Assert.Equal(8, result.StateAlternatives.Count);
        foreach (var alternative in result.StateAlternatives.Where(a => a.Completion?.Entry is not null))
        {
            var parameters = Assert.Single(alternative.Completion!.Entry!.Commands).Parameters;
            Assert.Equal(2, parameters.Count);
        }
        Assert.Contains(result.StateAlternatives.SelectMany(a => a.Decisions),
            decision => decision.Connection.StartsWith("int-compare:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("vb")]
    public void CInt_over_runtime_strings_stays_unproven(string language)
    {
        // v23-v25: CInt(string) lowers to Conversions.ToInteger(String) — the
        // culture-dependent parse stays unproven. Fed as the SqlParameter SIZE it
        // becomes unbound size evidence (null), never a number.
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(6, result.StateAlternatives!.Count); // keying dedup: the emptiness fact forks under ONE key (was two: site + provenance)
        foreach (var alternative in result.StateAlternatives.Where(a => a.Completion?.Entry is not null))
        {
            var parameters = Assert.Single(alternative.Completion!.Entry!.Commands).Parameters;
            Assert.Single(parameters, parameter => parameter.Size is null); // the CInt-parsed size
            Assert.Single(parameters, parameter => parameter.Size == 64); // the constant sibling
        }
    }

    [Theory]
    [InlineData("vb")]
    public void CInt_over_runtime_strings_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(6, result.StateAlternatives!.Count); // keying dedup: the emptiness fact forks under ONE key (was two: site + provenance)
    }

    [Theory]
    [InlineData("vb")]
    public void VB_string_comparisons_fork_bounded_alternatives(string language)
    {
        // v22-001: VB lowers typeName = "..." to Operators.CompareString. With an
        // unbound type name the equality outcome is a runtime hypothetical — keyed
        // by the operand's provenance so both ctor calls share one fact, compounding
        // with the input-null fork (2 x 2 = 4 alternatives, all completing).
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(6, result.StateAlternatives!.Count); // keying dedup: the emptiness fact forks under ONE key (was two: site + provenance) // null x type-eq x nested <> x emptiness (the digest fix activated the skipped dimension)
        Assert.All(result.StateAlternatives, alternative => Assert.NotNull(alternative.Completion));
        Assert.Contains(result.StateAlternatives.SelectMany(a => a.Decisions),
            decision => decision.Connection.Contains("string-compare", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("vb")]
    public void VB_string_comparison_forks_on_the_legacy_profile(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language, legacyFramework: true);
        var result = Extract(bodies, "ClosureStructNullGuardProduce");
        Assert.True(result.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", result.Gaps) + " <<-");
        Assert.Equal(6, result.StateAlternatives!.Count); // keying dedup: the emptiness fact forks under ONE key (was two: site + provenance)
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Path_limit_refusals_carry_their_fork_census(string language)
    {
        // The many-guards fixture exceeds the budget: the refusal now names the
        // forks that consumed it (runs/alts/queue/sites + per-fact census).
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var root = bodies.Single(body => body.Observation.ObjectBody?.Name == "WholeProtocolManyGuards");
        var result = IlSqlLifecycleExtractor.Extract(root, bodies, false, new(8_000_000), infoMessageBoundary: true);
        if (language == "vb") return; // eight guards sit exactly AT the capacity and complete (pinned in the state-control tests)
        Assert.Single(result.Gaps, gap => gap == "lifecycle-state-path-limit");
        var census = result.PathLimitFailure!;
        Assert.True(census.Runs > 0);
        Assert.NotEmpty(census.ForkCensus);
        Assert.Contains(census.ForkCensus, entry => entry.Contains("/1 x", StringComparison.Ordinal)); // the state guards
    }

    [Fact]
    public void Boxed_false_branches_as_non_null()
    {
        byte[]? boxedRewrite = null;
        var boxedBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
        {
            var rewritten = RewriteBoxedFalseBranch(bytes, boxedFalse: true);
            if (!ReferenceEquals(bytes, rewritten)) boxedRewrite = rewritten;
            return rewritten;
        });
        Assert.NotNull(boxedRewrite);
        AssertEmptyDataSetFallThrough(boxedRewrite!, boxedFalse: true);

        var producerCompletions = Completing(boxedBodies, "ClosureBoxedTypeProduce");
        Assert.Contains(producerCompletions, completion => completion.Entry is
            { Kind: "dataset-return", Commands.Count: 1 } && completion.Executions.Count == 1);

        // A null reference does not branch. The same original producer entry is
        // retained as the branch destination, while fall-through returns a new,
        // empty DataSet; extraction therefore sees no SQL execution on this path.
        byte[]? nullRewrite = null;
        var nullBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
        {
            var rewritten = RewriteBoxedFalseBranch(bytes, boxedFalse: false);
            if (!ReferenceEquals(bytes, rewritten)) nullRewrite = rewritten;
            return rewritten;
        });
        Assert.NotNull(nullRewrite);
        AssertEmptyDataSetFallThrough(nullRewrite!, boxedFalse: false);
        var fallThrough = Extract(nullBodies, "ClosureBoxedTypeProduce");
        Assert.Equal("lifecycle-entry-no-sql-execution", Assert.Single(fallThrough.Gaps));
    }

    private static byte[] RewriteBoxedFalseBranch(byte[] bytes, bool boxedFalse)
    {
        using var input = new System.IO.MemoryStream(bytes);
        using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(input);
        var method = assembly.MainModule.Types.SelectMany(type => type.Methods)
            .SingleOrDefault(candidate => candidate.Name == "ClosureBoxedTypeProduce");
        if (method is null) return bytes;

        var firstProducerInstruction = method.Body.Instructions.First();
        var dataSetConstructor = method.Body.Instructions
            .Select(instruction => instruction.Operand as Mono.Cecil.MethodReference)
            .FirstOrDefault(candidate => candidate is
                { Name: ".ctor", HasThis: true, Parameters.Count: 0 }
                && candidate.DeclaringType.FullName == "System.Data.DataSet");
        Assert.NotNull(dataSetConstructor);

        var il = method.Body.GetILProcessor();
        var branch = il.Create(Mono.Cecil.Cil.OpCodes.Brtrue, firstProducerInstruction);
        if (boxedFalse)
        {
            il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ldc_I4_0));
            il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Box, assembly.MainModule.TypeSystem.Boolean));
        }
        else
        {
            il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ldnull));
        }
        il.InsertBefore(firstProducerInstruction, branch);
        il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Newobj, dataSetConstructor!));
        il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ret));

        using var output = new System.IO.MemoryStream();
        assembly.Write(output);
        return output.ToArray();
    }

    private static void AssertEmptyDataSetFallThrough(byte[] bytes, bool boxedFalse)
    {
        using var input = new System.IO.MemoryStream(bytes);
        using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(input);
        var method = assembly.MainModule.Types.SelectMany(type => type.Methods)
            .Single(candidate => candidate.Name == "ClosureBoxedTypeProduce");
        var instructions = method.Body.Instructions;
        var branchIndex = boxedFalse ? 2 : 1;
        Assert.Equal(boxedFalse ? Mono.Cecil.Cil.OpCodes.Ldc_I4_0 : Mono.Cecil.Cil.OpCodes.Ldnull,
            instructions[0].OpCode);
        if (boxedFalse)
        {
            Assert.Equal(Mono.Cecil.Cil.OpCodes.Box, instructions[1].OpCode);
            Assert.Equal("System.Boolean", ((Mono.Cecil.TypeReference)instructions[1].Operand).FullName);
        }
        Assert.Equal(Mono.Cecil.Cil.OpCodes.Brtrue, instructions[branchIndex].OpCode);
        Assert.Same(instructions[branchIndex + 3], instructions[branchIndex + 2].Next);
        Assert.Equal(Mono.Cecil.Cil.OpCodes.Newobj, instructions[branchIndex + 1].OpCode);
        var constructor = Assert.IsAssignableFrom<Mono.Cecil.MethodReference>(instructions[branchIndex + 1].Operand);
        Assert.Equal("System.Data.DataSet", constructor.DeclaringType.FullName);
        Assert.Equal(Mono.Cecil.Cil.OpCodes.Ret, instructions[branchIndex + 2].OpCode);
        Assert.Same(instructions[branchIndex + 3], instructions[branchIndex].Operand);
    }

    [Fact]
    public void Covariant_array_stores_refuse_incompatible_elements()
    {
        // #926: storing an incompatible reference through a covariant object[]
        // alias throws ArrayTypeMismatchException at runtime — refuse by name
        // instead of emitting gap-free lifecycle evidence for unreachable SQL.
        var bodies = IlSqlLifecycleExtractorTests.Bodies("csharp");

        var paramIntoString = Extract(bodies, "ClosureCovariantStoreProduce");
        Assert.Equal("lifecycle-array-store-type", Assert.Single(paramIntoString.Gaps));
        Assert.Empty(paramIntoString.Executions);

        var wrongCustomIntoCustom = Extract(bodies, "ClosureCovariantCustomStoreProduce");
        Assert.Equal("lifecycle-array-store-type", Assert.Single(wrongCustomIntoCustom.Gaps));
        Assert.Empty(wrongCustomIntoCustom.Executions);

        // Positive control: compatible stores (string/null into string[],
        // matching custom/null into ClosureParameter[], SqlParameter/null into
        // SqlParameter[], and mixed boxed/ref values into object[]) succeed.
        var compatible = Extract(bodies, "ClosureCompatibleArrayStoreProduce");
        Assert.True(compatible.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", compatible.Gaps) + " <<-");
        Assert.Single(compatible.Executions);
        Assert.NotNull(compatible.Entry);
        Assert.Single(Assert.Single(compatible.Entry!.Commands).Parameters);

        // Jagged reference arrays: compatible inner array stores (exact string[],
        // covariant string[] into object[][], and null slots) succeed, while
        // incompatible inner arrays (SqlParameter[] into string[][], int[] into
        // object[][]) refuse lifecycle-array-store-type.
        var jaggedCompatible = Extract(bodies, "ClosureJaggedArrayStoreProduce");
        Assert.True(jaggedCompatible.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", jaggedCompatible.Gaps) + " <<-");
        Assert.Single(jaggedCompatible.Executions);
        Assert.NotNull(jaggedCompatible.Entry);

        var jaggedIncompatible = Extract(bodies, "ClosureCovariantJaggedStoreProduce");
        Assert.Equal("lifecycle-array-store-type", Assert.Single(jaggedIncompatible.Gaps));
        Assert.Empty(jaggedIncompatible.Executions);

        var jaggedValueIncompatible = Extract(bodies, "ClosureCovariantValueArrayStoreProduce");
        Assert.Equal("lifecycle-array-store-type", Assert.Single(jaggedValueIncompatible.Gaps));
        Assert.Empty(jaggedValueIncompatible.Executions);
    }

    [Fact]
    public void Boxed_boolean_branches_test_reference_until_explicit_unbox()
    {
        // #927: brfalse on a boxed false must NOT branch (non-null reference is
        // truthy); after explicit unbox.any System.Boolean, payload false IS
        // respected by both brtrue (falls through) and brfalse (branches), and
        // unbox.any System.Int32 on a boxed Boolean refuses lifecycle-unbox-type.
        var boxedFalseBrfalseBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
            RewriteBoxedBoolGuard(bytes, value: false, unboxType: null, branchOnTrue: false));
        Assert.Contains(Completing(boxedFalseBrfalseBodies, "ClosureBoxedTypeProduce"),
            completion => completion.Entry is { Kind: "dataset-return", Commands.Count: 1 }
                && completion.Executions.Count == 1);

        var unboxedFalseBrtrueBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
            RewriteBoxedBoolGuard(bytes, value: false, unboxType: "Boolean", branchOnTrue: true));
        var unboxedFalseBrtrue = Extract(unboxedFalseBrtrueBodies, "ClosureBoxedTypeProduce");
        Assert.Equal("lifecycle-entry-no-sql-execution", Assert.Single(unboxedFalseBrtrue.Gaps));

        var unboxedTrueBrtrueBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
            RewriteBoxedBoolGuard(bytes, value: true, unboxType: "Boolean", branchOnTrue: true));
        Assert.Contains(Completing(unboxedTrueBrtrueBodies, "ClosureBoxedTypeProduce"),
            completion => completion.Entry is { Kind: "dataset-return", Commands.Count: 1 }
                && completion.Executions.Count == 1);

        var unboxedFalseBrfalseBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
            RewriteBoxedBoolGuard(bytes, value: false, unboxType: "Boolean", branchOnTrue: false));
        var unboxedFalseBrfalse = Extract(unboxedFalseBrfalseBodies, "ClosureBoxedTypeProduce");
        Assert.Equal("lifecycle-entry-no-sql-execution", Assert.Single(unboxedFalseBrfalse.Gaps));

        var mismatchedUnboxBodies = IlSqlLifecycleExtractorTests.Bodies("csharp", bytes =>
            RewriteBoxedBoolGuard(bytes, value: false, unboxType: "Int32", branchOnTrue: true));
        var mismatchedUnbox = Extract(mismatchedUnboxBodies, "ClosureBoxedTypeProduce");
        Assert.Equal("lifecycle-unbox-type", Assert.Single(mismatchedUnbox.Gaps));
    }

    private static byte[] RewriteBoxedBoolGuard(byte[] bytes, bool value, string? unboxType, bool branchOnTrue)
    {
        using var input = new System.IO.MemoryStream(bytes);
        using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(input);
        var method = assembly.MainModule.Types.SelectMany(type => type.Methods)
            .SingleOrDefault(candidate => candidate.Name == "ClosureBoxedTypeProduce");
        if (method is null) return bytes;

        var firstProducerInstruction = method.Body.Instructions.First();
        var dataSetConstructor = method.Body.Instructions
            .Select(instruction => instruction.Operand as Mono.Cecil.MethodReference)
            .FirstOrDefault(candidate => candidate is
                { Name: ".ctor", HasThis: true, Parameters.Count: 0 }
                && candidate.DeclaringType.FullName == "System.Data.DataSet");
        Assert.NotNull(dataSetConstructor);

        var il = method.Body.GetILProcessor();
        var emptyReturn = il.Create(Mono.Cecil.Cil.OpCodes.Newobj, dataSetConstructor!);
        var emptyRet = il.Create(Mono.Cecil.Cil.OpCodes.Ret);

        il.InsertBefore(firstProducerInstruction,
            il.Create(value ? Mono.Cecil.Cil.OpCodes.Ldc_I4_1 : Mono.Cecil.Cil.OpCodes.Ldc_I4_0));
        il.InsertBefore(firstProducerInstruction,
            il.Create(Mono.Cecil.Cil.OpCodes.Box, assembly.MainModule.TypeSystem.Boolean));
        if (unboxType is not null)
        {
            var targetType = unboxType == "Boolean"
                ? assembly.MainModule.TypeSystem.Boolean
                : assembly.MainModule.TypeSystem.Int32;
            il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Unbox_Any, targetType));
        }

        if (branchOnTrue)
        {
            // brtrue -> producer; fall-through -> empty DataSet return.
            il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Brtrue, firstProducerInstruction));
            il.InsertBefore(firstProducerInstruction, emptyReturn);
            il.InsertBefore(firstProducerInstruction, emptyRet);
        }
        else
        {
            // brfalse -> empty DataSet return; fall-through -> producer.
            il.InsertBefore(firstProducerInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Brfalse, emptyReturn));
            var jumpToProducer = il.Create(Mono.Cecil.Cil.OpCodes.Br, firstProducerInstruction);
            il.InsertBefore(firstProducerInstruction, jumpToProducer);
            il.InsertBefore(firstProducerInstruction, emptyReturn);
            il.InsertBefore(firstProducerInstruction, emptyRet);
        }

        using var output = new System.IO.MemoryStream();
        assembly.Write(output);
        return output.ToArray();
    }

    [Fact]
    public void Digest_mismatch_folding_respects_option_compare_text()
    {
        // #928: under Option Compare Text (TextCompare = true) or an unknown
        // compare mode, a digest mismatch between a derived exact string and an
        // ldstr literal (or between two literals) must NOT fold to the
        // inequality marker — case-different strings can compare equal, so the
        // comparison returns the string-compare hypothetical instead. Under
        // binary compare (TextCompare = false), digest mismatch still folds.
        var lowerDigest = IlBodyEvidenceExtractor.UserStringDigest("system.boolean");

        // 1. Binary compare (args[2] = 0) + case-different literal -> concrete fold to unequal (empty DataSet).
        var binaryBodies = IlSqlLifecycleExtractorTests.Bodies("vb", bytes =>
            RewriteVbCompareStringGuard(bytes, rightLiteral: "system.boolean", compareMode: "binary", leftLiteral: null));
        var binary = Extract(binaryBodies, "ClosureNullFoldProduce");
        Assert.Equal("lifecycle-entry-no-sql-execution", Assert.Single(binary.Gaps));
        Assert.Null(binary.StateAlternatives);

        // 2. Text compare (args[2] = 1) + case-different literal -> forks string-compare hypothetical.
        var textBodies = IlSqlLifecycleExtractorTests.Bodies("vb", bytes =>
            RewriteVbCompareStringGuard(bytes, rightLiteral: "system.boolean", compareMode: "text", leftLiteral: null));
        var text = Extract(textBodies, "ClosureNullFoldProduce");
        Assert.True(text.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", text.Gaps) + " <<-");
        Assert.NotNull(text.StateAlternatives);
        Assert.Contains(text.StateAlternatives!, alt => alt.Completion?.Entry is not null
            && alt.Decisions.Any(d => d.Connection.Contains(lowerDigest, StringComparison.Ordinal) && d.EqualAssumed));
        Assert.Contains(text.StateAlternatives!, alt => alt.Outcome == "normal-completion-without-entry-evidence"
            && alt.Decisions.Any(d => d.Connection.Contains(lowerDigest, StringComparison.Ordinal) && !d.EqualAssumed));

        // 3. Unknown compare mode (args[2] = Boolean input parameter) + case-different literal -> forks hypothetical.
        var unknownBodies = IlSqlLifecycleExtractorTests.Bodies("vb", bytes =>
            RewriteVbCompareStringGuard(bytes, rightLiteral: "system.boolean", compareMode: "unknown", leftLiteral: null));
        var unknown = Extract(unknownBodies, "ClosureNullFoldProduce");
        Assert.True(unknown.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", unknown.Gaps) + " <<-");
        Assert.NotNull(unknown.StateAlternatives);
        Assert.Contains(unknown.StateAlternatives!, alt => alt.Completion?.Entry is not null
            && alt.Decisions.Any(d => d.Connection.Contains(lowerDigest, StringComparison.Ordinal) && d.EqualAssumed));

        // 4. Positive control: Text compare + exact-case match ("System.Boolean") folds equal without forking on it.
        var exactDigest = IlBodyEvidenceExtractor.UserStringDigest("System.Boolean");
        var exactTextBodies = IlSqlLifecycleExtractorTests.Bodies("vb", bytes =>
            RewriteVbCompareStringGuard(bytes, rightLiteral: "System.Boolean", compareMode: "text", leftLiteral: null));
        var exactText = Extract(exactTextBodies, "ClosureNullFoldProduce");
        Assert.True(exactText.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", exactText.Gaps) + " <<-");
        Assert.Contains(exactText.StateAlternatives!, alt => alt.Completion?.Entry is not null);
        Assert.DoesNotContain(exactText.StateAlternatives!.SelectMany(a => a.Decisions),
            d => d.Connection.Contains(exactDigest, StringComparison.Ordinal));

        // 5. Two-literal digest mismatch under unknown compare mode also preserves hypothetical (never folds).
        var alphaDigest = IlBodyEvidenceExtractor.UserStringDigest("alpha");
        var twoLiteralUnknownBodies = IlSqlLifecycleExtractorTests.Bodies("vb", bytes =>
            RewriteVbCompareStringGuard(bytes, rightLiteral: "alpha", compareMode: "unknown", leftLiteral: "Alpha"));
        var twoLiteralUnknown = Extract(twoLiteralUnknownBodies, "ClosureNullFoldProduce");
        Assert.True(twoLiteralUnknown.Gaps.Count == 0, "GAPS->> " + string.Join(" <<OR>> ", twoLiteralUnknown.Gaps) + " <<-");
        Assert.Contains(twoLiteralUnknown.StateAlternatives!, alt => alt.Completion?.Entry is not null
            && alt.Decisions.Any(d => d.Connection.Contains(alphaDigest, StringComparison.Ordinal) && d.EqualAssumed));
    }

    private static byte[] RewriteVbCompareStringGuard(byte[] bytes, string rightLiteral, string compareMode, string? leftLiteral)
    {
        using var input = new System.IO.MemoryStream(bytes);
        using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(input);
        var method = assembly.MainModule.Types.SelectMany(type => type.Methods)
            .SingleOrDefault(candidate => candidate.Name == "ClosureNullFoldProduce");
        if (method is null) return bytes;

        var allRefs = assembly.MainModule.Types.SelectMany(t => t.Methods)
            .Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions)
            .Select(instruction => instruction.Operand as Mono.Cecil.MethodReference)
            .Where(reference => reference is not null)
            .ToArray();

        var compareString = allRefs.FirstOrDefault(r =>
            r!.Name == "CompareString"
            && r.DeclaringType.FullName == "Microsoft.VisualBasic.CompilerServices.Operators"
            && r.Parameters.Count == 3);
        var getTypeMethod = allRefs.FirstOrDefault(r =>
            r!.Name == "GetType"
            && r.DeclaringType.FullName == "System.Object"
            && r.Parameters.Count == 0);
        var toStringMethod = allRefs.FirstOrDefault(r =>
            r!.Name == "ToString"
            && r.DeclaringType.FullName is "System.Type" or "System.Object"
            && r.Parameters.Count == 0);
        var dataSetConstructor = allRefs.FirstOrDefault(r =>
            r!.Name == ".ctor" && r.HasThis && r.Parameters.Count == 0
            && r.DeclaringType.FullName == "System.Data.DataSet");
        Assert.NotNull(compareString);
        Assert.NotNull(getTypeMethod);
        Assert.NotNull(toStringMethod);
        Assert.NotNull(dataSetConstructor);

        var firstInstruction = method.Body.Instructions.First();
        var il = method.Body.GetILProcessor();

        if (leftLiteral is not null)
        {
            il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ldstr, leftLiteral));
        }
        else
        {
            il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ldc_I4_1));
            il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Box, assembly.MainModule.TypeSystem.Boolean));
            il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Callvirt, getTypeMethod!));
            il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Callvirt, toStringMethod!));
        }

        il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ldstr, rightLiteral));
        il.InsertBefore(firstInstruction, compareMode switch
        {
            "binary" => il.Create(Mono.Cecil.Cil.OpCodes.Ldc_I4_0),
            "text" => il.Create(Mono.Cecil.Cil.OpCodes.Ldc_I4_1),
            "unknown" => il.Create(Mono.Cecil.Cil.OpCodes.Ldarg_2), // ClosureNullFoldProduce(this, connection, convert: Boolean)
            _ => throw new ArgumentOutOfRangeException(nameof(compareMode))
        });
        il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Call, compareString!));
        // CompareString returns 0 when equal -> brfalse proceeds to SQL producer.
        il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Brfalse, firstInstruction));
        il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Newobj, dataSetConstructor!));
        il.InsertBefore(firstInstruction, il.Create(Mono.Cecil.Cil.OpCodes.Ret));

        using var output = new System.IO.MemoryStream();
        assembly.Write(output);
        return output.ToArray();
    }

    [Theory]
    [InlineData("csharp")]
    [InlineData("vb")]
    public void Closure_extractions_replay_deterministically(string language)
    {
        var bodies = IlSqlLifecycleExtractorTests.Bodies(language);
        var first = Extract(bodies, "ClosureProduce");
        var second = Extract(bodies, "ClosureProduce");
        Assert.Equal(first.Claim, second.Claim);
        Assert.Equal(
            first.StateAlternatives?.Select(alternative => alternative.Completion?.Executions.Count),
            second.StateAlternatives?.Select(alternative => alternative.Completion?.Executions.Count));
    }
}
