using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace TraceMap.Core;

public static partial class LegacyWebFormsExtractor
{
    private static readonly HashSet<string> SupportedEvents = new(StringComparer.OrdinalIgnoreCase)
    {
        "OnClick",
        "OnCommand",
        "OnSelectedIndexChanged",
        "OnTextChanged",
        "OnCheckedChanged",
        "OnRowCommand",
        "OnItemCommand",
        "OnLoad",
        "OnInit",
        "OnPreRender",
        "OnUnload"
    };

    private static readonly HashSet<string> UiMemberNames = new(StringComparer.Ordinal)
    {
        "Text",
        "Visible",
        "Enabled",
        "CssClass",
        "Style",
        "DataSource"
    };

    private static readonly HashSet<string> ServerControlStateMemberNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Checked",
        "CssClass",
        "DataSource",
        "Enabled",
        "ReadOnly",
        "Selected",
        "SelectedIndex",
        "Text",
        "Value",
        "Visible"
    };

    private static readonly HashSet<string> ClientScriptRegistrationMethods = new(StringComparer.Ordinal)
    {
        "RegisterStartupScript",
        "RegisterClientScriptBlock",
        "RegisterClientScriptInclude",
        "RegisterOnSubmitStatement",
        "RegisterHiddenField"
    };

    public static IReadOnlyList<CodeFact> Extract(
        string repoPath,
        ScanManifest manifest,
        IReadOnlyList<FileInventoryItem> inventory,
        IReadOnlyList<CodeFact> existingFacts,
        WebFormsIisMount? iisMount = null)
    {
        // One retained snapshot also serves entry projections; preserve the bounded
        // external evidence-enumeration contract as new relationship families grow.
        existingFacts = existingFacts as CodeFact[] ?? existingFacts.ToArray();
        var context = BuildContext(repoPath, inventory, existingFacts);
        var evidenceIndex = WebFormsEvidenceIndex.Create(existingFacts);
        var entryEvidence = new EntryEvidenceIndex(existingFacts);
        var facts = new List<CodeFact>();
        var designerFactsByPageAndField = new Dictionary<string, CodeFact>(StringComparer.Ordinal);

        foreach (var designer in context.Designers)
        {
            var fact = CreateDesignerFact(manifest, designer);
            facts.Add(fact);
            designerFactsByPageAndField[SurfaceFieldKey(designer.MarkupFilePath, designer.FieldName, IsVisualBasicPath(designer.FilePath))] = fact;
        }

        foreach (var page in context.Pages)
        {
            var pageFact = CreatePageFact(manifest, page);
            facts.Add(pageFact);
            var registrationFacts = new List<CodeFact>();
            foreach (var registration in page.Registrations)
            {
                var registrationFact = CreateUserControlRegistrationFact(manifest, page, registration);
                facts.Add(registrationFact);
                registrationFacts.Add(registrationFact);
            }
            var controlFacts = new List<CodeFact>();
            foreach (var control in page.Controls)
            {
                var designerFact = designerFactsByPageAndField.GetValueOrDefault(SurfaceFieldKey(page.FilePath, control.ControlId, IsVisualBasicPage(page)));
                var controlFact = CreateControlFact(manifest, page, control, designerFact);
                facts.Add(controlFact);
                controlFacts.Add(controlFact);
            }

            facts.AddRange(CreateCompositionFacts(manifest, page, pageFact, registrationFacts, controlFacts));
            AddStaticCompositionFacts(manifest, page, pageFact, controlFacts, context, facts);

            foreach (var binding in page.Bindings)
            {
                var designerFact = designerFactsByPageAndField.GetValueOrDefault(SurfaceFieldKey(page.FilePath, binding.ControlId, IsVisualBasicPage(page)));
                var handlerIdentity = binding.BindingKind == WebFormsBindingKind.MarkupEventCandidate
                    ? StructuralHandlerIdentity(page, binding.HandlerName)
                    : ResolveHandlerIdentity(page, binding, context, evidenceIndex);
                var bindingFact = CreateEventBindingFact(manifest, page, binding, designerFact, handlerIdentity);
                facts.Add(bindingFact);
                AddHandlerResolutionFacts(manifest, page, binding, bindingFact, context, evidenceIndex, facts);
            }

            AddExplicitControlSubscriptionFacts(manifest, page, context, evidenceIndex, facts);

            AddInlineClientBehaviorFacts(repoPath, manifest, inventory, page, pageFact, controlFacts, facts);
            AddInlineServerExpressionFacts(repoPath, manifest, page, pageFact, existingFacts, facts);
            AddEntryRelationships(repoPath, manifest, page, pageFact, controlFacts, context, entryEvidence, facts);

            foreach (var gap in page.Gaps)
            {
                facts.Add(CreateGap(manifest, gap.FilePath ?? page.FilePath, gap.Line, gap.GapKind, gap.Message, metadata: gap.Metadata));
            }

            AddAutoWireupFacts(manifest, page, context, evidenceIndex, facts);
        }

        AddBundleDiscoveryFacts(repoPath, manifest, inventory, facts);
        AddAngularClickFacts(repoPath, manifest, inventory, context.Pages, facts, iisMount);
        AddLifecycleEntryRelationships(manifest, entryEvidence, facts);
        AddClientHttpHandlerResolutionFacts(repoPath, manifest, inventory, context, existingFacts, facts);

        var allFacts = existingFacts.Concat(facts).ToArray();
        var serviceMappings = allFacts
            .Where(fact => fact.FactType is FactTypes.WcfServiceReferenceMapping or FactTypes.AsmxServiceReferenceMapping)
            .ToArray();
        var candidateDirectFacts = allFacts
            .Where(fact => fact.FactType is not (FactTypes.WebFormsHandlerResolved or FactTypes.WebFormsEventBindingDeclared))
            .ToArray();
        var directEvidenceIndex = WebFormsDirectEvidenceIndex.Create(candidateDirectFacts);
        var resolutions = facts.Where(fact => fact.FactType == FactTypes.WebFormsHandlerResolved).ToArray();
        foreach (var resolution in resolutions)
        {
            facts.Add(CreateFlowFact(manifest, resolution, directEvidenceIndex, serviceMappings));
            var logicSignal = CreateLogicSignalFact(manifest, resolution, context, directEvidenceIndex, serviceMappings);
            if (logicSignal is not null)
            {
                facts.Add(logicSignal);
            }
        }
        foreach (var resolutionGroup in resolutions
            .GroupBy(resolution => string.Join("|", resolution.Properties.GetValueOrDefault("surfaceIdentity"), resolution.Evidence.FilePath, resolution.Evidence.StartLine, resolution.Evidence.EndLine, resolution.Properties.GetValueOrDefault("handlerName")), StringComparer.Ordinal))
        {
            facts.AddRange(CreateServerBehaviorFacts(manifest, resolutionGroup.ToArray(), context));
        }

        return facts
            .GroupBy(fact => fact.FactId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(fact => fact.FactType, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.TargetSymbol, StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    private static WebFormsContext BuildContext(
        string repoPath,
        IReadOnlyList<FileInventoryItem> inventory,
        IReadOnlyList<CodeFact> existingFacts)
    {
        var inventoryPathIndex = CreateInventoryPathIndex(inventory);
        var assemblyRegistrationResolver = WebFormsAssemblyRegistrationResolver.Create(repoPath, inventory, existingFacts);
        var pages = inventory
            .Where(item => item.Kind == "WebFormsMarkup")
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .Select(item => ParseMarkupFile(repoPath, item, inventory, inventoryPathIndex, assemblyRegistrationResolver))
            .ToArray();
        var linkedVisualBasicPaths = pages
            .SelectMany(page => new[] { page.LinkedCodePath, page.CodeBehindPath, page.CodeFilePath })
            .Where(path => path?.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) == true)
            .Select(path => path!)
            .ToHashSet(CSharpSemanticExtractor.CreateSourcePathComparer(repoPath));
        var codeFiles = inventory
            .Where(item => item.Kind is "WebFormsCodeBehind" or "CSharp" or "VisualBasicCodeBehind"
                || (item.Kind == "VisualBasic" && linkedVisualBasicPaths.Contains(item.RelativePath)))
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .Select(item => ParseCodeFile(repoPath, item.RelativePath))
            .Where(file => file is not null)
            .Select(file => file!)
            .ToArray();
        var allDesigners = inventory
            .Where(item => item.Kind is "WebFormsDesigner" or "VisualBasicDesigner")
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .SelectMany(item => ParseDesignerFile(
                repoPath,
                item.RelativePath,
                ResolveInventoryPath(MarkupPathForDesigner(item.RelativePath), inventoryPathIndex)
                    ?? MarkupPathForDesigner(item.RelativePath)))
            .ToArray();
        var designers = allDesigners
            .Where(field => pages.Any(page => PageTypeMatches(page.PageTypeName, field.PageTypeName, IsVisualBasicPath(field.FilePath))))
            .OrderBy(field => field.FilePath, StringComparer.Ordinal)
            .ThenBy(field => field.Line)
            .ThenBy(field => field.FieldName, StringComparer.Ordinal)
            .ToArray();

        return new WebFormsContext(pages, codeFiles, designers);
    }

    private static WebFormsPage ParseMarkupFile(
        string repoPath,
        FileInventoryItem file,
        IReadOnlyList<FileInventoryItem> inventory,
        InventoryPathIndex inventoryPathIndex,
        WebFormsAssemblyRegistrationResolver assemblyRegistrationResolver)
    {
        var fullPath = Path.Combine(repoPath, file.RelativePath);
        try
        {
            var text = File.ReadAllText(fullPath);
            var source = SourceText.From(text);
            var activeMarkup = MaskServerComments(text);
            var directive = DirectiveRegex().Match(activeMarkup);
            var directiveAttributes = !directive.Success
                ? new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : ParseAttributes(directive.Groups["attrs"].Value);
            var directiveKind = directive.Success ? directive.Groups["kind"].Value : MarkupKind(file.RelativePath);
            var declaredPageTypeName = SafeIdentifier(directiveAttributes.GetValueOrDefault("Inherits"));
            var pageTypeName = declaredPageTypeName
                ?? SafeIdentifier(Path.GetFileNameWithoutExtension(file.RelativePath))
                ?? "unknown";
            var codeBehind = SafeMarkupPath(directiveAttributes.GetValueOrDefault("CodeBehind"));
            var codeFile = SafeMarkupPath(directiveAttributes.GetValueOrDefault("CodeFile"));
            var linkedCodeReference = ResolveLinkedCodePath(file.RelativePath, codeBehind ?? codeFile);
            var linkedCodePath = ResolveInventoryPath(linkedCodeReference, inventoryPathIndex);
            var autoEventWireup = ParseAutoEventWireup(directiveAttributes.GetValueOrDefault("AutoEventWireup"));
            var masterPageValue = directiveAttributes.GetValueOrDefault("MasterPageFile");
            var webApplicationRoot = FindWebApplicationRoot(file.RelativePath, inventory);
            var masterPageReference = ResolveMarkupReferencePath(file.RelativePath, webApplicationRoot, masterPageValue);
            var resolvedMasterPageFile = ResolveInventoryPath(masterPageReference, inventoryPathIndex);
            var masterPageFile = resolvedMasterPageFile is not null
                && Path.GetExtension(resolvedMasterPageFile).Equals(".master", StringComparison.OrdinalIgnoreCase)
                    ? resolvedMasterPageFile
                    : null;
            var titleValue = directiveAttributes.GetValueOrDefault("Title");
            var titleHash = SafeDisplayMetadata(titleValue);
            var registrations = ParseUserControlRegistrations(file.RelativePath, webApplicationRoot, activeMarkup, source, inventoryPathIndex)
                .Concat(ParseConfigControlRegistrations(repoPath, file.RelativePath, webApplicationRoot, inventory, inventoryPathIndex))
                .OrderBy(item => item.DeclarationFilePath, StringComparer.Ordinal)
                .ThenBy(item => item.Line)
                .ThenBy(item => item.TagPrefix, StringComparer.Ordinal)
                .ThenBy(item => item.TagName, StringComparer.Ordinal)
                .ToArray();
            var initialGaps = new List<WebFormsGap>();
            if (!directive.Success)
            {
                initialGaps.Add(new WebFormsGap("MalformedWebFormsDirective", "Unable to parse a WebForms page/control/master directive.", 1));
            }
            else if (declaredPageTypeName is null)
            {
                initialGaps.Add(new WebFormsGap("UnresolvedWebFormsPageType", "The WebForms directive does not contain a supported static Inherits type.", LineAt(source, directive.Index)));
            }

            if (!string.IsNullOrWhiteSpace(titleValue) && titleHash is null)
            {
                initialGaps.Add(new WebFormsGap("UnsupportedWebFormsTitle", "The page title uses an unsupported dynamic or unsafe shape and was omitted.", LineAt(source, directive.Index)));
            }

            if ((codeBehind is not null || codeFile is not null) && linkedCodePath is null)
            {
                initialGaps.Add(new WebFormsGap("MissingWebFormsCodeBehind", "The declared code-behind file is not present in the scan input.", LineAt(source, directive.Index)));
            }

            if (!string.IsNullOrWhiteSpace(masterPageValue) && masterPageReference is null)
            {
                initialGaps.Add(new WebFormsGap("UnsupportedWebFormsMasterPageReference", "The MasterPageFile value is not a supported static repository-relative path.", LineAt(source, directive.Index)));
            }
            else if (masterPageReference is not null && masterPageFile is null)
            {
                initialGaps.Add(new WebFormsGap(
                    resolvedMasterPageFile is null ? "MissingWebFormsMasterPage" : "UnsupportedWebFormsMasterPageTarget",
                    resolvedMasterPageFile is null
                        ? "The declared master page is not present in the scan input."
                        : "The MasterPageFile target is present but is not a supported .master markup surface.",
                    LineAt(source, directive.Index)));
            }

            foreach (var registration in registrations.Where(item => item.RegistrationShape == "unsupported"))
            {
                initialGaps.Add(new WebFormsGap("UnsupportedWebFormsUserControlRegistration", "A control registration does not contain a supported static Src or namespace/assembly shape.", registration.Line, registration.DeclarationFilePath));
            }

            foreach (var registration in registrations.Where(item => item.SourceReference is not null
                && item.SourcePath is null))
            {
                initialGaps.Add(new WebFormsGap("MissingWebFormsUserControl", "The registered user-control source is not present in the scan input.", registration.Line, registration.DeclarationFilePath));
            }

            var page = new WebFormsPage(
                file.RelativePath,
                directiveKind,
                pageTypeName,
                codeBehind,
                codeFile,
                masterPageFile,
                linkedCodePath,
                autoEventWireup,
                !string.IsNullOrWhiteSpace(titleValue),
                titleHash,
                directive.Success ? LineAt(source, directive.Index) : 1,
                registrations,
                [],
                [],
                [],
                [],
                initialGaps) { MarkupSnapshot = text };

            var controls = new List<WebFormsControl>();
            var bindings = new List<WebFormsBinding>();
            var gaps = page.Gaps.ToList();
            var duplicateRegistrationKeys = registrations
                .Where(item => item.RegistrationShape == "src")
                .GroupBy(item => RegistrationKey(item.TagPrefix, item.TagName), StringComparer.OrdinalIgnoreCase)
                .Where(group => group
                    .Select(item => item.SourceReference ?? $"unsupported@{item.Line}")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var duplicate in registrations.Where(item => duplicateRegistrationKeys.Contains(RegistrationKey(item.TagPrefix, item.TagName))))
            {
                gaps.Add(new WebFormsGap("AmbiguousWebFormsUserControlRegistration", "Multiple user-control registrations map the same tag to different static sources; TraceMap did not choose one.", duplicate.Line, duplicate.DeclarationFilePath));
            }

            foreach (Match match in ServerControlRegex().Matches(activeMarkup))
            {
                var attributeText = match.Groups["attrs"].Value;
                var attrs = ParseAttributes(attributeText);
                if (!IsServerControl(attrs))
                {
                    continue;
                }

                var line = LineAt(source, match.Index);
                var controlPrefix = SafeIdentifier(match.Groups["prefix"].Value) ?? "unknown";
                var controlType = SafeIdentifier(match.Groups["type"].Value) ?? "unknown";
                var controlId = SafeIdentifier(attrs.GetValueOrDefault("ID")) ?? $"{controlType}@{line}";
                var registrationKey = RegistrationKey(controlPrefix, controlType);
                var sourceRegistration = duplicateRegistrationKeys.Contains(registrationKey)
                    ? null
                    : registrations.FirstOrDefault(item =>
                    item.RegistrationShape == "src"
                    &&
                    item.TagPrefix.Equals(controlPrefix, StringComparison.OrdinalIgnoreCase)
                    && item.TagName.Equals(controlType, StringComparison.OrdinalIgnoreCase)
                    && item.SourcePath is not null);
                var assemblyResolutions = registrations
                    .Where(item => item.RegistrationShape is "assembly-namespace" or "app-code-namespace"
                        && item.TagPrefix.Equals(controlPrefix, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(item => assemblyRegistrationResolver.ResolveAll(item, controlType, webApplicationRoot))
                    .GroupBy(item => $"{item.TargetSymbol}|{item.TypeFactId}", StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToArray();
                var assemblyResolution = assemblyResolutions.Length == 1 ? assemblyResolutions[0] : null;
                var isRegistered = sourceRegistration is not null || assemblyResolution is not null;
                var rawDataSourceId = attrs.GetValueOrDefault("DataSourceID");
                var dataSourceId = SafeIdentifier(rawDataSourceId);
                var declaresDataSourceId = attrs.ContainsKey("DataSourceID")
                    || Regex.IsMatch(attributeText, @"\bDataSourceID\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (declaresDataSourceId && dataSourceId is null)
                {
                    gaps.Add(new WebFormsGap(
                        "DynamicWebFormsDataSourceId",
                        "A DataSourceID attribute is not a supported static control identifier; TraceMap did not infer or evaluate its source.",
                        line));
                }
                controls.Add(new WebFormsControl(
                    controlPrefix,
                    controlType,
                    controlId,
                    ClassifyControl(controlType, isRegistered),
                    sourceRegistration?.SourcePath,
                    assemblyResolution?.TargetSymbol,
                    assemblyResolution?.TypeFactId,
                    assemblyResolution?.Registration.DeclarationFilePath,
                    assemblyResolution?.Registration.Line,
                    assemblyResolution?.Registration.SnippetHash,
                    SafeIdentifier(attrs.GetValueOrDefault("CommandName")),
                    SafeIdentifier(attrs.GetValueOrDefault("ContentPlaceHolderID")),
                    dataSourceId,
                    line,
                    LineAt(source, match.Index + match.Length - 1),
                    FactFactory.Hash(match.Value, 32),
                    match.Index,
                    match.Index + match.Length));
                if (controlType.Equals("Content", StringComparison.OrdinalIgnoreCase)
                    && SafeIdentifier(attrs.GetValueOrDefault("ContentPlaceHolderID")) is null)
                {
                    gaps.Add(new WebFormsGap("UnresolvedWebFormsContentPlaceholder", "A Content control does not declare a supported static ContentPlaceHolderID.", line));
                }
                else if (controlType.Equals("Content", StringComparison.OrdinalIgnoreCase)
                    && masterPageFile is null)
                {
                    gaps.Add(new WebFormsGap("UnresolvedWebFormsContentMaster", "A Content control declares a placeholder target, but no supported static master-page reference is available.", line));
                }
                if (!isRegistered
                    && !controlPrefix.Equals("asp", StringComparison.OrdinalIgnoreCase)
                    && !controlPrefix.Equals("html", StringComparison.OrdinalIgnoreCase))
                {
                    var assemblyRegistrations = registrations
                        .Where(item => item.RegistrationShape is "assembly-namespace" or "app-code-namespace"
                            && item.TagPrefix.Equals(controlPrefix, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    var assemblyRegistrationPresent = assemblyRegistrations.Length > 0;
                    var appCodeRegistrationOnly = assemblyRegistrationPresent
                        && assemblyRegistrations.All(item => item.RegistrationShape == "app-code-namespace");
                    var assemblyGapKind = assemblyResolutions.Length > 1
                        ? "AmbiguousWebFormsAssemblyControlRegistration"
                        : assemblyRegistrations
                            .Select(item => assemblyRegistrationResolver.ClassifyUnavailable(item, controlType))
                            .OrderBy(item => item == "WebFormsAssemblyTypeUnavailable" ? 0 : 1)
                            .ThenBy(item => item, StringComparer.Ordinal)
                            .FirstOrDefault() ?? "UnresolvedWebFormsAssemblyControlRegistration";
                    gaps.Add(new WebFormsGap(
                        appCodeRegistrationOnly ? "UnresolvedWebFormsControlRegistration" : assemblyRegistrationPresent
                            ? assemblyGapKind
                            : "UnresolvedWebFormsControlRegistration",
                        appCodeRegistrationOnly
                            ? "A namespace-only registration has no unique inventoried App_Code class in the selected web root; no source candidate or assembly identity was inferred."
                            : assemblyRegistrationPresent
                            ? "A namespace/assembly registration could not be matched to one scoped syntax-visible type and project assembly; the categorical gap identifies the failed evidence boundary."
                            : "A prefixed server control has no supported static Register directive in this markup file.",
                        line,
                        Metadata: new SortedDictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["controlPrefix"] = controlPrefix,
                            ["controlType"] = controlType,
                            ["registrationAssembly"] = assemblyRegistrations.Select(item => item.AssemblyName).Where(value => value is not null).Distinct(StringComparer.Ordinal).Count() == 1
                                ? assemblyRegistrations.Select(item => item.AssemblyName).First(value => value is not null)!
                                : string.Empty,
                            ["registrationNamespace"] = assemblyRegistrations.Select(item => item.NamespaceName).Where(value => value is not null).Distinct(StringComparer.Ordinal).Count() == 1
                                ? assemblyRegistrations.Select(item => item.NamespaceName).First(value => value is not null)!
                                : string.Empty,
                            ["registrationState"] = appCodeRegistrationOnly ? "app-code-type-not-unique-or-unavailable"
                                : assemblyRegistrationPresent ? assemblyGapKind : "register-directive-unavailable"
                        }));
                }
                foreach (var (name, value) in attrs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (name.StartsWith("OnClient", StringComparison.OrdinalIgnoreCase))
                    {
                        gaps.Add(new WebFormsGap("ClientWebFormsEventAttribute", "An OnClient-prefixed attribute is outside server-event binding analysis; client execution and binding are unproven.", line));
                    }
                    else if (SupportedEvents.Contains(name) && LooksLikeHandlerName(value))
                    {
                        bindings.Add(new WebFormsBinding(controlType, controlId, name, SafeIdentifier(value)!, file.RelativePath, line, line, FactFactory.Hash(match.Value, 32), WebFormsBindingKind.MarkupAttribute));
                    }
                    else if (IsBoundedStaticEventAttribute(name) && LooksLikeHandlerName(value))
                    {
                        bindings.Add(new WebFormsBinding(controlType, controlId, name, SafeIdentifier(value)!, file.RelativePath, line, line, FactFactory.Hash(match.Value, 32), WebFormsBindingKind.MarkupEventCandidate));
                    }
                    else if (name.StartsWith("On", StringComparison.OrdinalIgnoreCase))
                    {
                        var gapKind = IsBoundedStaticEventAttribute(name)
                            ? "NonIdentifierWebFormsEventValue"
                            : "UnsupportedWebFormsEventAttribute";
                        gaps.Add(new WebFormsGap(gapKind, "An event-like attribute is malformed or has a value outside the bounded identifier-only server-handler shape; its execution language and binding are unproven.", line));
                    }
                }
            }

            var dataBindings = ParseDataBindings(activeMarkup, source, controls, gaps);
            var postBackTargets = ParseMarkupPostBackTargets(file.RelativePath, activeMarkup, source, gaps);

            return page with
            {
                Controls = controls.OrderBy(control => control.Line).ThenBy(control => control.ControlId, StringComparer.Ordinal).ThenBy(control => control.ControlType, StringComparer.Ordinal).ToArray(),
                Bindings = bindings.OrderBy(binding => binding.Line).ThenBy(binding => binding.ControlId, StringComparer.Ordinal).ThenBy(binding => binding.EventName, StringComparer.Ordinal).ThenBy(binding => binding.HandlerName, StringComparer.Ordinal).ToArray(),
                DataBindings = dataBindings,
                PostBackTargets = postBackTargets,
                Gaps = gaps.OrderBy(gap => gap.Line).ThenBy(gap => gap.GapKind, StringComparer.Ordinal).ToArray()
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new WebFormsPage(file.RelativePath, MarkupKind(file.RelativePath), Path.GetFileNameWithoutExtension(file.RelativePath), null, null, null, ResolveLinkedCodePath(file.RelativePath, null), null, false, null, 1, [], [], [], [], [], [new WebFormsGap("UnreadableWebFormsMarkup", "Unable to read WebForms markup for extraction.", 1)]);
        }
    }

    private static WebFormsCodeFile? ParseCodeFile(string repoPath, string relativePath)
    {
        if (Path.GetExtension(relativePath).Equals(".vb", StringComparison.OrdinalIgnoreCase))
        {
            return ParseVisualBasicCodeFile(repoPath, relativePath);
        }

        try
        {
            var text = File.ReadAllText(Path.Combine(repoPath, relativePath));
            var tree = CSharpSyntaxTree.ParseText(SourceText.From(text), path: relativePath);
            var root = tree.GetCompilationUnitRoot();
            var methods = root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Select(method => ToMethodInfo(tree, method))
                .OrderBy(method => method.Line)
                .ThenBy(method => method.MethodName, StringComparer.Ordinal)
                .ToArray();
            var subscriptions = root.DescendantNodes()
                .OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression))
                .Select(assignment => ToEventSubscription(tree, assignment))
                .OrderBy(subscription => subscription.Line)
                .ThenBy(subscription => subscription.ReceiverName, StringComparer.Ordinal)
                .ThenBy(subscription => subscription.EventName, StringComparer.Ordinal)
                .ThenBy(subscription => subscription.HandlerName, StringComparer.Ordinal)
                .ThenBy(subscription => subscription.SyntaxSpanStart)
                .ToArray();
            return new WebFormsCodeFile(relativePath, methods, subscriptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static WebFormsCodeFile? ParseVisualBasicCodeFile(string repoPath, string relativePath)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(repoPath, relativePath));
            var tree = VB.VisualBasicSyntaxTree.ParseText(SourceText.From(text), path: relativePath);
            var root = (VBSyntax.CompilationUnitSyntax)tree.GetRoot();
            var methods = root.DescendantNodes()
                .OfType<VBSyntax.MethodBlockBaseSyntax>()
                .Select(block => ToVisualBasicMethodInfo(tree, block))
                .Where(method => method is not null)
                .Select(method => method!)
                .OrderBy(method => method.Line)
                .ThenBy(method => method.MethodName, StringComparer.Ordinal)
                .ToArray();
            var subscriptions = new List<WebFormsEventSubscription>();
            foreach (var method in root.DescendantNodes().OfType<VBSyntax.MethodBlockBaseSyntax>())
            {
                if (method.BlockStatement is not VBSyntax.MethodStatementSyntax statement || statement.HandlesClause is null)
                {
                    continue;
                }

                foreach (var item in statement.HandlesClause.Events)
                {
                    var span = tree.GetLineSpan(item.Span);
                    subscriptions.Add(new WebFormsEventSubscription(
                        relativePath,
                        VisualBasicQualifiedTypeName(method),
                        VisualBasicReceiverName(item.EventContainer),
                        item.EventMember.Identifier.ValueText,
                        statement.Identifier.ValueText,
                        span.StartLinePosition.Line + 1,
                        FactFactory.Hash(item.ToString(), 32),
                        item.SpanStart,
                        "Handles",
                        true,
                        false));
                }
            }

            foreach (var statement in root.DescendantNodes().OfType<VBSyntax.AddRemoveHandlerStatementSyntax>())
            {
                var span = tree.GetLineSpan(statement.Span);
                var (receiver, eventName) = VisualBasicEventName(statement.EventExpression);
                subscriptions.Add(new WebFormsEventSubscription(
                    relativePath,
                    VisualBasicQualifiedTypeName(statement),
                    receiver,
                    eventName,
                    VisualBasicHandlerName(statement.DelegateExpression),
                    span.StartLinePosition.Line + 1,
                    FactFactory.Hash(statement.ToString(), 32),
                    statement.SpanStart,
                    statement.IsKind(VB.SyntaxKind.AddHandlerStatement) ? "AddHandler" : "RemoveHandler",
                    statement.IsKind(VB.SyntaxKind.AddHandlerStatement),
                    VisualBasicReceiverIsShadowed(statement, receiver)));
            }

            return new WebFormsCodeFile(
                relativePath,
                methods,
                subscriptions.OrderBy(subscription => subscription.Line).ThenBy(subscription => subscription.SyntaxSpanStart).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool VisualBasicReceiverIsShadowed(
        VBSyntax.AddRemoveHandlerStatementSyntax statement,
        string? receiverName)
    {
        if (string.IsNullOrWhiteSpace(receiverName))
        {
            return false;
        }

        var method = statement.Ancestors().OfType<VBSyntax.MethodBlockBaseSyntax>().FirstOrDefault();
        if (method?.BlockStatement is not VBSyntax.MethodStatementSyntax methodStatement)
        {
            return false;
        }

        var pageQualified = statement.EventExpression is VBSyntax.MemberAccessExpressionSyntax eventMember
            && eventMember.Expression is VBSyntax.MemberAccessExpressionSyntax pageMember
            && (pageMember.Expression.ToString().Equals("Me", StringComparison.OrdinalIgnoreCase)
                || pageMember.Expression.ToString().Equals("MyClass", StringComparison.OrdinalIgnoreCase));
        if (pageQualified && !receiverName.Equals("Page", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (methodStatement.ParameterList?.Parameters.Any(parameter =>
                   parameter.Identifier.Identifier.ValueText.Equals(receiverName, StringComparison.OrdinalIgnoreCase)) == true
            || method.DescendantNodes().OfType<VBSyntax.VariableDeclaratorSyntax>()
                .SelectMany(declaration => declaration.Names)
                .Any(name => name.Identifier.ValueText.Equals(receiverName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!receiverName.Equals("Page", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var containingType = method.Ancestors().OfType<VBSyntax.TypeBlockSyntax>().FirstOrDefault();
        return containingType is not null && containingType.DescendantNodes()
            .Where(node => node.Ancestors().OfType<VBSyntax.TypeBlockSyntax>().FirstOrDefault() == containingType)
            .Any(node => node switch
            {
                VBSyntax.FieldDeclarationSyntax field => field.Declarators.SelectMany(declaration => declaration.Names)
                    .Any(name => name.Identifier.ValueText.Equals(receiverName, StringComparison.OrdinalIgnoreCase)),
                VBSyntax.PropertyStatementSyntax property => property.Identifier.ValueText.Equals(receiverName, StringComparison.OrdinalIgnoreCase),
                _ => false
            });
    }

    private static IReadOnlyList<WebFormsDesignerField> ParseDesignerFile(string repoPath, string relativePath, string markupFilePath)
    {
        if (Path.GetExtension(relativePath).Equals(".vb", StringComparison.OrdinalIgnoreCase))
        {
            return ParseVisualBasicDesignerFile(repoPath, relativePath, markupFilePath);
        }

        try
        {
            var text = File.ReadAllText(Path.Combine(repoPath, relativePath));
            var tree = CSharpSyntaxTree.ParseText(SourceText.From(text), path: relativePath);
            var root = tree.GetCompilationUnitRoot();
            var fields = new List<WebFormsDesignerField>();
            foreach (var variable in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
            {
                if (variable.Parent?.Parent is not FieldDeclarationSyntax fieldDeclaration)
                {
                    continue;
                }

                var containingClass = variable.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
                if (containingClass is null)
                {
                    continue;
                }

                var span = tree.GetLineSpan(variable.Span);
                fields.Add(new WebFormsDesignerField(
                    relativePath,
                    markupFilePath,
                    QualifiedClassName(containingClass),
                    variable.Identifier.ValueText,
                    fieldDeclaration.Declaration.Type.ToString(),
                    span.StartLinePosition.Line + 1,
                    Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)));
            }

            return fields
                .OrderBy(field => field.FilePath, StringComparer.Ordinal)
                .ThenBy(field => field.Line)
                .ThenBy(field => field.FieldName, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IReadOnlyList<WebFormsDesignerField> ParseVisualBasicDesignerFile(string repoPath, string relativePath, string markupFilePath)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(repoPath, relativePath));
            var tree = VB.VisualBasicSyntaxTree.ParseText(SourceText.From(text), path: relativePath);
            var root = (VBSyntax.CompilationUnitSyntax)tree.GetRoot();
            var fields = new List<WebFormsDesignerField>();
            foreach (var field in root.DescendantNodes().OfType<VBSyntax.FieldDeclarationSyntax>())
            {
                var containingType = VisualBasicQualifiedTypeName(field);
                foreach (var declarator in field.Declarators)
                {
                    var controlType = declarator.AsClause is VBSyntax.SimpleAsClauseSyntax simpleAs
                        ? simpleAs.Type.ToString()
                        : string.Empty;
                    foreach (var name in declarator.Names)
                    {
                        var span = tree.GetLineSpan(name.Span);
                        fields.Add(new WebFormsDesignerField(
                            relativePath,
                            markupFilePath,
                            containingType,
                            name.Identifier.ValueText,
                            controlType,
                            span.StartLinePosition.Line + 1,
                            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)));
                    }
                }
            }

            return fields.OrderBy(field => field.Line).ThenBy(field => field.FieldName, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static WebFormsMethod ToMethodInfo(SyntaxTree tree, MethodDeclarationSyntax method)
    {
        var span = tree.GetLineSpan(method.Span);
        var containingClass = method.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
        var parameterTypes = method.ParameterList.Parameters
            .Select(parameter => parameter.Type?.ToString() ?? string.Empty)
            .ToArray();
        var hasCommonEventSignature = parameterTypes.Length == 2
            && parameterTypes[0].EndsWith("object", StringComparison.OrdinalIgnoreCase)
            && parameterTypes[1].Contains("EventArgs", StringComparison.Ordinal);
        return new WebFormsMethod(
            tree.FilePath,
            QualifiedClassName(containingClass),
            method.Identifier.ValueText,
            span.StartLinePosition.Line + 1,
            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1),
            hasCommonEventSignature,
            method);
    }

    private static WebFormsEventSubscription ToEventSubscription(SyntaxTree tree, AssignmentExpressionSyntax assignment)
    {
        var span = tree.GetLineSpan(assignment.Span);
        var containingTypeName = QualifiedClassName(assignment.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault());
        var (receiverName, eventName) = assignment.Left switch
        {
            MemberAccessExpressionSyntax memberAccess =>
                (StaticSubscriptionReceiver(memberAccess.Expression) ?? "unsupported-receiver", memberAccess.Name.Identifier.ValueText),
            IdentifierNameSyntax identifier => (null, identifier.Identifier.ValueText),
            _ => (null, string.Empty)
        };
        var handlerName = assignment.Right switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } memberAccess => memberAccess.Name.Identifier.ValueText,
            _ => null
        };
        return new WebFormsEventSubscription(
            tree.FilePath,
            containingTypeName,
            receiverName,
            eventName,
            handlerName,
            span.StartLinePosition.Line + 1,
            FactFactory.Hash(assignment.ToString(), 32),
            assignment.SpanStart,
            "CSharpAddAssignment",
            true);
    }

    private static WebFormsMethod? ToVisualBasicMethodInfo(SyntaxTree tree, VBSyntax.MethodBlockBaseSyntax block)
    {
        if (block.BlockStatement is not VBSyntax.MethodStatementSyntax statement)
        {
            return null;
        }

        var span = tree.GetLineSpan(block.Span);
        var parameters = statement.ParameterList?.Parameters ?? default;
        var hasCommonEventSignature = parameters.Count == 2
            && IsVisualBasicParameterType(parameters[0], "Object")
            && IsVisualBasicParameterType(parameters[1], "EventArgs");
        return new WebFormsMethod(
            tree.FilePath,
            VisualBasicQualifiedTypeName(block),
            statement.Identifier.ValueText,
            span.StartLinePosition.Line + 1,
            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1),
            hasCommonEventSignature,
            block);
    }

    private static bool IsVisualBasicParameterType(VBSyntax.ParameterSyntax parameter, string expectedType)
    {
        if (parameter.AsClause is not VBSyntax.SimpleAsClauseSyntax simple)
        {
            return false;
        }

        var typeName = string.Concat(simple.Type.ToString().Where(character => !char.IsWhiteSpace(character)));
        if (typeName.StartsWith("Global.", StringComparison.OrdinalIgnoreCase))
        {
            typeName = typeName["Global.".Length..];
        }
        if (typeName.StartsWith("System.", StringComparison.OrdinalIgnoreCase))
        {
            typeName = typeName["System.".Length..];
        }
        return typeName.Equals(expectedType, StringComparison.OrdinalIgnoreCase);
    }

    private static string VisualBasicQualifiedTypeName(SyntaxNode node)
    {
        var typeNames = node.AncestorsAndSelf().OfType<VBSyntax.TypeBlockSyntax>()
            .Select(type => type.BlockStatement.Identifier.ValueText)
            .Reverse();
        var namespaces = node.AncestorsAndSelf().OfType<VBSyntax.NamespaceBlockSyntax>()
            .Select(ns => ns.NamespaceStatement.Name.ToString())
            .Reverse();
        return string.Join(".", namespaces.Concat(typeNames));
    }

    private static string VisualBasicReceiverName(VBSyntax.ExpressionSyntax? expression)
    {
        if (expression is null)
        {
            return "unsupported-receiver";
        }
        var text = expression.ToString();
        if (text.Equals("Me", StringComparison.OrdinalIgnoreCase) || text.Equals("MyClass", StringComparison.OrdinalIgnoreCase)) return "this";
        if (text.Equals("MyBase", StringComparison.OrdinalIgnoreCase)) return "base";
        if (expression is VBSyntax.MemberAccessExpressionSyntax { Name: not null } member
            && (member.Expression?.ToString().Equals("Me", StringComparison.OrdinalIgnoreCase) == true
                || member.Expression?.ToString().Equals("MyClass", StringComparison.OrdinalIgnoreCase) == true))
        {
            return member.Name.Identifier.ValueText;
        }
        return SafeIdentifier(text) ?? "unsupported-receiver";
    }

    private static (string? Receiver, string EventName) VisualBasicEventName(VBSyntax.ExpressionSyntax? expression) => expression switch
    {
        VBSyntax.MemberAccessExpressionSyntax member => (VisualBasicReceiverName(member.Expression), member.Name?.Identifier.ValueText ?? string.Empty),
        VBSyntax.IdentifierNameSyntax identifier => (null, identifier.Identifier.ValueText),
        _ => ("unsupported-receiver", string.Empty)
    };

    private static string? VisualBasicHandlerName(VBSyntax.ExpressionSyntax? expression)
    {
        if (expression is not VBSyntax.UnaryExpressionSyntax unary || !unary.IsKind(VB.SyntaxKind.AddressOfExpression))
        {
            return null;
        }
        expression = unary.Operand;

        return expression switch
        {
            VBSyntax.IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            VBSyntax.MemberAccessExpressionSyntax { Name: not null } member
                when member.Expression?.ToString().Equals("Me", StringComparison.OrdinalIgnoreCase) == true
                    || member.Expression?.ToString().Equals("MyClass", StringComparison.OrdinalIgnoreCase) == true => member.Name.Identifier.ValueText,
            _ => null
        };
    }

    private static string? StaticSubscriptionReceiver(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            ThisExpressionSyntax => "this",
            BaseExpressionSyntax => "base",
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax identifier } => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name: IdentifierNameSyntax identifier } => identifier.Identifier.ValueText,
            _ => null
        };
    }

    private static void AddHandlerResolutionFacts(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsBinding binding,
        CodeFact bindingFact,
        WebFormsContext context,
        WebFormsEvidenceIndex evidenceIndex,
        List<CodeFact> facts)
    {
        var candidates = CandidateMethods(page, binding.HandlerName, context, evidenceIndex).ToArray();
        if (candidates.Length == 0)
        {
            var unprovenCrossFile = context.CodeFiles
                .Where(file => page.LinkedCodePath is null || !file.FilePath.Equals(page.LinkedCodePath, StringComparison.Ordinal))
                .SelectMany(file => file.Methods)
                .Any(method => IdentifierEquals(method.MethodName, binding.HandlerName, IsVisualBasicMethod(method))
                    && PageTypeMatches(page.PageTypeName, method.PageTypeName, IsVisualBasicMethod(method)));
            facts.Add(CreateGap(
                manifest,
                binding.FilePath,
                binding.Line,
                unprovenCrossFile ? "UnprovenCrossFileWebFormsHandler" : "MissingWebFormsHandler",
                unprovenCrossFile
                    ? $"A cross-file partial method named `{binding.HandlerName}` is visible, but semantic type and method identity could not be proven."
                    : $"No linked code-behind method matched handler `{binding.HandlerName}`.",
                [bindingFact.FactId]));
            return;
        }

        if (candidates.Length > 1)
        {
            facts.Add(CreateGap(manifest, binding.FilePath, binding.Line, "AmbiguousWebFormsHandler", $"Multiple linked code-behind methods matched handler `{binding.HandlerName}`; TraceMap did not choose one.", [bindingFact.FactId]));
            return;
        }

        var method = candidates[0];
        facts.Add(CreateHandlerFact(
            manifest,
            page,
            binding,
            bindingFact,
            method,
            evidenceIndex,
            isAutoWireup: false,
            hasExplicitSubscription: IsExplicitBinding(binding.BindingKind)));
    }

    private static void AddAutoWireupFacts(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsContext context,
        WebFormsEvidenceIndex evidenceIndex,
        List<CodeFact> facts)
    {
        foreach (var (handlerName, eventName) in new[] { ("Page_Load", "OnLoad"), ("Page_Init", "OnInit") })
        {
            var candidates = CandidateMethods(page, handlerName, context, evidenceIndex).ToArray();
            if (candidates.Length == 0)
            {
                continue;
            }

            var hasExplicitSubscription = HasExplicitEventSubscription(page, handlerName, eventName, context);
            if (hasExplicitSubscription)
            {
                continue;
            }

            if (page.AutoEventWireup != true && !hasExplicitSubscription)
            {
                facts.Add(CreateGap(manifest, page.FilePath, page.DirectiveLine, "AutoEventWireupUnavailable", $"Auto-event-wireup handler `{handlerName}` is visible, but explicit enabled evidence is absent."));
                continue;
            }

            if (candidates.Length > 1)
            {
                facts.Add(CreateGap(manifest, page.FilePath, page.DirectiveLine, "AmbiguousAutoEventWireupHandler", $"Multiple linked code-behind methods matched auto-event-wireup handler `{handlerName}`."));
                continue;
            }

            var syntheticBinding = new WebFormsBinding(page.DirectiveKind, page.PageTypeName, eventName, handlerName, page.FilePath, page.DirectiveLine, null, null, WebFormsBindingKind.AutoEventWireup);
            var bindingFact = CreateEventBindingFact(manifest, page, syntheticBinding, null, ResolveHandlerIdentity(page, syntheticBinding, context, evidenceIndex));
            facts.Add(bindingFact);
            facts.Add(CreateHandlerFact(manifest, page, syntheticBinding, bindingFact, candidates[0], evidenceIndex, isAutoWireup: page.AutoEventWireup == true, hasExplicitSubscription));
        }
    }

    private static IEnumerable<WebFormsMethod> CandidateMethods(
        WebFormsPage page,
        string handlerName,
        WebFormsContext context,
        WebFormsEvidenceIndex evidenceIndex)
    {
        var linkedCodePath = page.LinkedCodePath;
        if (linkedCodePath is null)
        {
            return [];
        }

        var linked = context.CodeFiles
            .Where(file => file.FilePath.Equals(linkedCodePath, StringComparison.Ordinal))
            .SelectMany(file => file.Methods)
            .Where(method => IdentifierEquals(method.MethodName, handlerName, IsVisualBasicMethod(method)))
            .Where(method => PageTypeMatches(page.PageTypeName, method.PageTypeName, IsVisualBasicMethod(method)))
            .OrderBy(method => method.FilePath, StringComparer.Ordinal)
            .ThenBy(method => method.Line)
            .ToArray();
        if (linked.Length > 0)
        {
            return linked;
        }

        var linkedProjectPaths = FindLinkedProjectPaths(page, evidenceIndex);

        return context.CodeFiles
            .Where(file => !file.FilePath.Equals(linkedCodePath, StringComparison.Ordinal))
            .SelectMany(file => file.Methods)
            .Where(method => IdentifierEquals(method.MethodName, handlerName, IsVisualBasicMethod(method)))
            .Where(method => PageTypeMatches(page.PageTypeName, method.PageTypeName, IsVisualBasicMethod(method)))
            .Where(method => FindSemanticHandlerEvidence(method, evidenceIndex.FactsForFile(method.FilePath), linkedProjectPaths) is { } semantic
                && SemanticHandlerTypeMatches(page.PageTypeName, SemanticHandlerSymbol(semantic), method.MethodName, IsVisualBasicMethod(method)))
            .OrderBy(method => method.FilePath, StringComparer.Ordinal)
            .ThenBy(method => method.Line)
            .ToArray();
    }

    private static void AddExplicitControlSubscriptionFacts(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsContext context,
        WebFormsEvidenceIndex evidenceIndex,
        List<CodeFact> facts)
    {
        if (page.LinkedCodePath is null)
        {
            return;
        }

        var subscriptions = context.CodeFiles
            .Where(file => file.FilePath.Equals(page.LinkedCodePath, StringComparison.Ordinal))
            .SelectMany(file => file.Subscriptions)
            .Where(subscription => PageTypeMatches(page.PageTypeName, subscription.ContainingTypeName, IsVisualBasicPath(subscription.FilePath)))
            .ToArray();
        foreach (var subscription in subscriptions)
        {
            if (!subscription.IsAttach)
            {
                continue;
            }

            var isVisualBasic = IsVisualBasicPath(subscription.FilePath);
            if (isVisualBasic && HasRejectingVisualBasicEventGap(subscription, evidenceIndex))
            {
                continue;
            }
            var lifecycleReceiver = subscription.ReceiverName is null
                || IdentifierEquals(subscription.ReceiverName, "this", isVisualBasic)
                || IdentifierEquals(subscription.ReceiverName, "base", isVisualBasic)
                || IdentifierEquals(subscription.ReceiverName, "Page", isVisualBasic);
            var eventAttributeName = "On" + subscription.EventName;
            if (!TryCanonicalSupportedEvent(eventAttributeName, isVisualBasic, out eventAttributeName))
            {
                var hasPlausibleEventHandler = subscription.HandlerName is not null
                    && CandidateMethods(page, subscription.HandlerName, context, evidenceIndex)
                        .Any(method => method.HasCommonEventSignature);
                if (!lifecycleReceiver && hasPlausibleEventHandler)
                {
                    facts.Add(CreateGap(manifest, subscription.FilePath, subscription.Line, "UnsupportedWebFormsEventSubscription", $"Static control subscription event `{subscription.EventName}` is outside the documented representative event set."));
                }

                continue;
            }

            if (subscription.HandlerName is null)
            {
                facts.Add(CreateGap(manifest, subscription.FilePath, subscription.Line, "DynamicWebFormsEventSubscription", "An event subscription uses a lambda, delegate expression, or unsupported dynamic handler shape; TraceMap did not infer a handler."));
                continue;
            }

            if (isVisualBasic && subscription.ReceiverMayBeShadowed)
            {
                facts.Add(CreateGap(manifest, subscription.FilePath, subscription.Line, "AmbiguousVisualBasicWebFormsEventSubscriptionReceiver", "A local or parameter shadows the linked page or control receiver; TraceMap did not project a name-only Web Forms binding."));
                continue;
            }

            if (lifecycleReceiver)
            {
                var lifecycleBinding = new WebFormsBinding(
                    page.DirectiveKind,
                    page.PageTypeName,
                    eventAttributeName,
                    subscription.HandlerName,
                    subscription.FilePath,
                    subscription.Line,
                    null,
                    subscription.SnippetHash,
                    WebFormsBindingKind.ExplicitLifecycleSubscription,
                    subscription.SyntaxSpanStart,
                    subscription.WiringKind);
                var lifecycleBindingFact = CreateEventBindingFact(
                    manifest,
                    page,
                    lifecycleBinding,
                    null,
                    ResolveHandlerIdentity(page, lifecycleBinding, context, evidenceIndex));
                facts.Add(lifecycleBindingFact);
                AddHandlerResolutionFacts(manifest, page, lifecycleBinding, lifecycleBindingFact, context, evidenceIndex, facts);
                continue;
            }

            var controls = page.Controls
                .Where(control => IdentifierEquals(control.ControlId, subscription.ReceiverName, IsVisualBasicPath(subscription.FilePath)))
                .OrderBy(control => control.Line)
                .ToArray();
            if (controls.Length == 0)
            {
                facts.Add(CreateGap(manifest, subscription.FilePath, subscription.Line, "UnknownWebFormsEventSubscriptionReceiver", $"Static event subscription receiver `{subscription.ReceiverName}` could not be matched to one control on the linked markup surface."));
                continue;
            }

            if (controls.Length > 1)
            {
                facts.Add(CreateGap(manifest, subscription.FilePath, subscription.Line, "AmbiguousWebFormsEventSubscriptionReceiver", $"Static event subscription receiver `{subscription.ReceiverName}` matched multiple controls on the linked markup surface; TraceMap did not choose one."));
                continue;
            }

            var control = controls[0];
            if (isVisualBasic && !VisualBasicReceiverMatchesControl(subscription, control, page, context, evidenceIndex))
            {
                facts.Add(CreateGap(manifest, subscription.FilePath, subscription.Line, "MismatchedVisualBasicWebFormsEventSubscriptionReceiver", "The compiler-resolved Visual Basic event receiver type does not match the linked markup control; TraceMap did not project a name-only Web Forms binding."));
                continue;
            }
            var binding = new WebFormsBinding(
                control.ControlType,
                control.ControlId,
                eventAttributeName,
                subscription.HandlerName,
                subscription.FilePath,
                subscription.Line,
                control.Line,
                subscription.SnippetHash,
                WebFormsBindingKind.ExplicitControlSubscription,
                subscription.SyntaxSpanStart,
                subscription.WiringKind);
            var bindingFact = CreateEventBindingFact(manifest, page, binding, null, ResolveHandlerIdentity(page, binding, context, evidenceIndex));
            facts.Add(bindingFact);
            AddHandlerResolutionFacts(manifest, page, binding, bindingFact, context, evidenceIndex, facts);
        }
    }

    private static CodeFact CreatePageFact(ScanManifest manifest, WebFormsPage page)
    {
        var surfaceIdentity = SurfaceIdentity(page.FilePath);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = "bounded-static-webforms-inventory",
            ["directiveKind"] = page.DirectiveKind,
            ["pageTypeName"] = page.PageTypeName,
            ["surfaceIdentity"] = surfaceIdentity,
            ["ruleLimitations"] = "WebForms file inventory is static evidence and does not prove runtime page activation."
        };
        AddOptional(properties, "codeBehindPath", page.CodeBehindPath);
        AddOptional(properties, "codeFilePath", page.CodeFilePath);
        AddOptional(properties, "linkedCodePath", page.LinkedCodePath);
        AddOptional(properties, "masterPageFile", page.MasterPageFile);
        AddOptional(properties, "titleHash", page.TitleHash);
        if (page.TitlePresent)
        {
            properties["titlePresent"] = "True";
        }
        if (page.AutoEventWireup is not null)
        {
            properties["autoEventWireup"] = page.AutoEventWireup.Value.ToString();
        }

        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsPageDeclared,
            RuleIds.LegacyWebFormsInventory,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(page.FilePath, page.DirectiveLine, page.DirectiveLine, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: surfaceIdentity,
            targetSymbol: page.PageTypeName,
            contractElement: Path.GetFileName(page.FilePath),
            properties: properties);
    }

    private static CodeFact CreateControlFact(ScanManifest manifest, WebFormsPage page, WebFormsControl control, CodeFact? designerFact)
    {
        var surfaceIdentity = SurfaceIdentity(page.FilePath);
        var controlIdentity = ControlIdentity(surfaceIdentity, control);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = "bounded-static-webforms-inventory",
            ["controlCategory"] = control.ControlCategory,
            ["controlId"] = control.ControlId,
            ["controlIdentity"] = controlIdentity,
            ["controlPrefix"] = control.ControlPrefix,
            ["controlType"] = control.ControlType,
            ["pageTypeName"] = page.PageTypeName,
            ["surfaceIdentity"] = surfaceIdentity,
            ["ruleLimitations"] = "Markup controls are static declarations and do not prove runtime control tree construction."
        };
        AddOptional(properties, "designerFactId", designerFact?.FactId);
        AddOptional(properties, "registeredSourcePath", control.RegisteredSourcePath);
        AddOptional(properties, "registeredTargetSymbol", control.RegisteredTargetSymbol);
        AddOptional(properties, "registrationTypeFactId", control.RegistrationTypeFactId);
        AddOptional(properties, "registrationDeclarationFilePath", control.RegistrationDeclarationFilePath);
        AddOptional(properties, "registrationSnippetHash", control.RegistrationSnippetHash);
        if (control.RegistrationDeclarationLine is not null)
        {
            properties["registrationDeclarationLine"] = control.RegistrationDeclarationLine.Value.ToString();
        }
        AddOptional(properties, "commandName", control.CommandName);
        AddOptional(properties, "contentPlaceHolderId", control.ContentPlaceHolderId);
        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsControlDeclared,
            RuleIds.LegacyWebFormsInventory,
            EvidenceTiers.Tier2Structural,
            new EvidenceSpan(page.FilePath, control.Line, control.Line, control.SnippetHash, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: surfaceIdentity,
            targetSymbol: controlIdentity,
            contractElement: control.ControlType,
            properties: properties);
    }

    private static CodeFact CreateUserControlRegistrationFact(ScanManifest manifest, WebFormsPage page, WebFormsUserControlRegistration registration)
    {
        var surfaceIdentity = SurfaceIdentity(page.FilePath);
        var registrationIdentity = $"webforms-registration:{FactFactory.Hash($"{surfaceIdentity}|{registration.DeclarationFilePath}|{registration.TagPrefix}|{registration.TagName}|{registration.NamespaceName}|{registration.AssemblyName}|{registration.Line}", 24)}";
        var supportedShape = registration.SourcePath is not null || registration.RegistrationShape is "assembly-namespace" or "app-code-namespace";
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = supportedShape ? "bounded-static-webforms-composition" : "reduced-static-webforms-composition",
            ["declarationKind"] = registration.DeclarationKind,
            ["registrationShape"] = registration.RegistrationShape,
            ["registrationIdentity"] = registrationIdentity,
            ["surfaceIdentity"] = surfaceIdentity,
            ["tagName"] = registration.TagName,
            ["tagPrefix"] = registration.TagPrefix,
            ["ruleLimitations"] = "A static markup or configuration registration does not prove runtime loading, inherited configuration effectiveness, control construction, or use by a rendered page."
        };
        AddOptional(properties, "sourcePath", registration.SourcePath);
        AddOptional(properties, "namespaceName", registration.NamespaceName);
        AddOptional(properties, "assemblyName", registration.AssemblyName);
        if (registration.SourcePath is null)
        {
            AddOptional(properties, "declaredSourcePath", registration.SourceReference);
        }
        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsUserControlRegistered,
            RuleIds.LegacyWebFormsInventory,
            supportedShape ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(registration.DeclarationFilePath, registration.Line, registration.Line, registration.SnippetHash, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: surfaceIdentity,
            targetSymbol: registrationIdentity,
            contractElement: $"{registration.TagPrefix}:{registration.TagName}",
            properties: properties);
    }

    private static IReadOnlyList<CodeFact> CreateCompositionFacts(
        ScanManifest manifest,
        WebFormsPage page,
        CodeFact pageFact,
        IReadOnlyList<CodeFact> registrationFacts,
        IReadOnlyList<CodeFact> controlFacts)
    {
        var facts = new List<CodeFact>();
        var sourceSurfaceIdentity = SurfaceIdentity(page.FilePath);
        if (page.MasterPageFile is not null)
        {
            facts.Add(CreateCompositionFact(
                manifest,
                page.FilePath,
                page.DirectiveLine,
                "UsesMasterPage",
                sourceSurfaceIdentity,
                SurfaceIdentity(page.MasterPageFile),
                page.MasterPageFile,
                [pageFact.FactId]));
        }

        foreach (var controlFact in controlFacts)
        {
            var controlCategory = controlFact.Properties.GetValueOrDefault("controlCategory");
            if (controlCategory == "RegisteredUserControl"
                && controlFact.Properties.GetValueOrDefault("registeredSourcePath") is { } registeredSourcePath)
            {
                var matchingRegistration = registrationFacts.FirstOrDefault(fact =>
                    fact.Properties.GetValueOrDefault("sourcePath") == registeredSourcePath
                    && string.Equals(fact.Properties.GetValueOrDefault("tagPrefix"), controlFact.Properties.GetValueOrDefault("controlPrefix"), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(fact.Properties.GetValueOrDefault("tagName"), controlFact.Properties.GetValueOrDefault("controlType"), StringComparison.OrdinalIgnoreCase));
                facts.Add(CreateCompositionFact(
                    manifest,
                    controlFact.Evidence.FilePath,
                    controlFact.Evidence.StartLine,
                    "UsesRegisteredUserControl",
                    controlFact.TargetSymbol ?? sourceSurfaceIdentity,
                    SurfaceIdentity(registeredSourcePath),
                    registeredSourcePath,
                    new[] { controlFact.FactId, matchingRegistration?.FactId }
                        .Where(value => value is not null)
                        .Select(value => value!)
                        .ToArray()));
            }

            if (controlCategory == "RegisteredUserControl"
                && controlFact.Properties.GetValueOrDefault("registeredTargetSymbol") is { } registeredTargetSymbol
                && controlFact.Properties.GetValueOrDefault("registrationTypeFactId") is { } registrationTypeFactId)
            {
                var matchingRegistration = registrationFacts.FirstOrDefault(fact =>
                    fact.Evidence.FilePath == controlFact.Properties.GetValueOrDefault("registrationDeclarationFilePath")
                    && fact.Evidence.StartLine.ToString() == controlFact.Properties.GetValueOrDefault("registrationDeclarationLine")
                    && fact.Evidence.SnippetHash == controlFact.Properties.GetValueOrDefault("registrationSnippetHash")
                    && string.Equals(fact.Properties.GetValueOrDefault("tagPrefix"),
                        controlFact.Properties.GetValueOrDefault("controlPrefix"), StringComparison.OrdinalIgnoreCase));
                if (matchingRegistration is null)
                {
                    facts.Add(FactFactory.Create(manifest, FactTypes.AnalysisGap, RuleIds.LegacyWebFormsComposition,
                        EvidenceTiers.Tier4Unknown, controlFact.Evidence, properties: new Dictionary<string, string>
                        {
                            ["gapKind"] = "UnresolvedWebFormsControlRegistration",
                            ["coverageLabel"] = "reduced-static-webforms-composition",
                            ["message"] = "Exact selected registration evidence was unavailable; no composition relationship was emitted."
                        }));
                    continue;
                }
                facts.Add(CreateCompositionFact(
                    manifest,
                    controlFact.Evidence.FilePath,
                    controlFact.Evidence.StartLine,
                    matchingRegistration?.Properties.GetValueOrDefault("registrationShape") == "app-code-namespace"
                        ? "UsesRegisteredAppCodeControlCandidate" : "UsesRegisteredAssemblyControl",
                    controlFact.TargetSymbol ?? sourceSurfaceIdentity,
                    registeredTargetSymbol,
                    null,
                    new[] { controlFact.FactId, registrationTypeFactId, matchingRegistration?.FactId }
                        .Where(value => value is not null)
                        .Select(value => value!)
                        .ToArray()));
            }

            if (controlCategory == "MasterContent"
                && page.MasterPageFile is not null
                && controlFact.Properties.GetValueOrDefault("contentPlaceHolderId") is { } contentPlaceHolderId)
            {
                var targetIdentity = $"webforms-placeholder:{FactFactory.Hash($"{SurfaceIdentity(page.MasterPageFile)}|{contentPlaceHolderId}", 24)}";
                facts.Add(CreateCompositionFact(
                    manifest,
                    controlFact.Evidence.FilePath,
                    controlFact.Evidence.StartLine,
                    "FillsMasterPlaceholder",
                    controlFact.TargetSymbol ?? sourceSurfaceIdentity,
                    targetIdentity,
                    page.MasterPageFile,
                    [pageFact.FactId, controlFact.FactId]));
            }
        }

        return facts;
    }

    private static CodeFact CreateCompositionFact(
        ScanManifest manifest,
        string filePath,
        int line,
        string relationshipKind,
        string sourceIdentity,
        string targetIdentity,
        string? targetFilePath,
        IReadOnlyList<string> supportingFactIds)
    {
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = "bounded-static-webforms-composition",
            ["relationshipKind"] = relationshipKind,
            ["supportingFactIds"] = string.Join(",", supportingFactIds.OrderBy(value => value, StringComparer.Ordinal)),
            ["ruleLimitations"] = "Static WebForms composition evidence does not prove runtime loading, rendering, control construction, or navigation."
        };
        AddOptional(properties, "targetFilePath", targetFilePath);
        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsCompositionDeclared,
            RuleIds.LegacyWebFormsComposition,
            relationshipKind == "UsesRegisteredAppCodeControlCandidate" ? EvidenceTiers.Tier3SyntaxOrTextual : EvidenceTiers.Tier2Structural,
            new EvidenceSpan(filePath, line, line, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: sourceIdentity,
            targetSymbol: targetIdentity,
            contractElement: relationshipKind,
            properties: properties);
    }

    private static void AddStaticCompositionFacts(
        ScanManifest manifest,
        WebFormsPage page,
        CodeFact pageFact,
        IReadOnlyList<CodeFact> controlFacts,
        WebFormsContext context,
        List<CodeFact> facts)
    {
        var controlsById = page.Controls
            .GroupBy(control => control.ControlId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var controlFactsByIdentity = controlFacts
            .Where(fact => fact.TargetSymbol is not null)
            .GroupBy(fact => fact.TargetSymbol!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        foreach (var control in page.Controls.Where(control => control.DataSourceId is not null))
        {
            var sourceIdentity = ControlIdentity(SurfaceIdentity(page.FilePath), control);
            var sourceFact = FindControlFact(controlFactsByIdentity, sourceIdentity, control);
            if ((controlsById.GetValueOrDefault(control.ControlId) ?? []).Length != 1)
            {
                facts.Add(CreateGap(
                    manifest,
                    page.FilePath,
                    control.Line,
                    "AmbiguousWebFormsDataBindingSource",
                    "A DataSourceID source control uses a duplicate same-surface ID; TraceMap did not choose one source control."));
                continue;
            }
            var matches = controlsById.GetValueOrDefault(control.DataSourceId!) ?? [];
            if (matches.Length != 1)
            {
                facts.Add(CreateGap(
                    manifest,
                    page.FilePath,
                    control.Line,
                    matches.Length == 0 ? "UnresolvedWebFormsDataSourceId" : "AmbiguousWebFormsDataSourceId",
                    matches.Length == 0
                        ? "A static DataSourceID did not match one control on the same markup surface."
                        : "A static DataSourceID matched multiple controls on the same markup surface; TraceMap did not choose one."));
                continue;
            }

            var target = matches[0];
            var targetIdentity = ControlIdentity(SurfaceIdentity(page.FilePath), target);
            var targetFact = FindControlFact(controlFactsByIdentity, targetIdentity, target);
            facts.Add(CreateStaticCompositionFact(
                manifest,
                FactTypes.WebFormsDataBindingCandidate,
                RuleIds.LegacyWebFormsDataBinding,
                EvidenceTiers.Tier2Structural,
                page.FilePath,
                control.Line,
                control.SnippetHash,
                sourceIdentity,
                targetIdentity,
                "DataSourceID",
                "bounded-static-webforms-data-binding",
                "A same-surface DataSourceID match is a declarative correlation candidate; it does not prove successful binding, returned rows, rendering, or runtime use.",
                new[] { pageFact.FactId, sourceFact?.FactId, targetFact?.FactId },
                endLine: control.EndLine));
        }

        foreach (var binding in page.DataBindings)
        {
            var enclosing = binding.EnclosingControlSyntaxStart is null
                ? null
                : page.Controls.SingleOrDefault(control => control.SyntaxStart == binding.EnclosingControlSyntaxStart);
            var sourceIdentity = enclosing is null
                ? SurfaceIdentity(page.FilePath)
                : ControlIdentity(SurfaceIdentity(page.FilePath), enclosing);
            var sourceFact = enclosing is null
                ? pageFact
                : FindControlFact(controlFactsByIdentity, sourceIdentity, enclosing) ?? pageFact;
            var targetIdentity = $"webforms-binding-field:{binding.FieldHash}";
            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["bindingKind"] = binding.BindingKind,
                ["coverageLabel"] = "bounded-static-webforms-data-binding",
                ["fieldHash"] = binding.FieldHash,
                ["fieldLength"] = binding.FieldLength.ToString(),
                ["supportingFactIds"] = string.Join(",", new[] { pageFact.FactId, sourceFact.FactId }.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal)),
                ["ruleLimitations"] = "Eval/Bind literal evidence is a static field-expression candidate and does not prove a data source, successful evaluation, returned value, rendering, or runtime reachability."
            };
            if (enclosing is not null)
            {
                properties["enclosingControlIdentity"] = sourceIdentity;
                properties["enclosingControlLine"] = enclosing.Line.ToString();
            }
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.WebFormsDataBindingCandidate,
                RuleIds.LegacyWebFormsDataBinding,
                EvidenceTiers.Tier3SyntaxOrTextual,
                new EvidenceSpan(page.FilePath, binding.Line, binding.EndLine, binding.SnippetHash, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
                sourceSymbol: sourceIdentity,
                targetSymbol: targetIdentity,
                contractElement: binding.BindingKind,
                properties: properties));
        }

        foreach (var target in page.PostBackTargets)
        {
            AddPostBackTargetFact(manifest, page, pageFact, controlFactsByIdentity, controlsById, target, facts);
        }

        if (page.LinkedCodePath is null)
        {
            return;
        }

        var methods = context.CodeFiles
            .Where(file => file.FilePath.Equals(page.LinkedCodePath, StringComparison.Ordinal))
            .SelectMany(file => file.Methods)
            .Where(method => PageTypeMatches(page.PageTypeName, method.PageTypeName, IsVisualBasicMethod(method)))
            .OrderBy(method => method.Line)
            .ThenBy(method => method.MethodName, StringComparer.Ordinal)
            .ToArray();
        foreach (var method in methods)
        {
            AddLifecycleContextFacts(manifest, page, method, pageFact, facts);
            AddClientScriptFacts(manifest, page, method, pageFact, controlFactsByIdentity, controlsById, facts);
        }
    }

    private static void AddLifecycleContextFacts(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsMethod method,
        CodeFact pageFact,
        List<CodeFact> facts)
    {
        var isVisualBasic = IsVisualBasicMethod(method);
        if (!(IdentifierEquals(method.MethodName, "Page_Init", isVisualBasic)
              || IdentifierEquals(method.MethodName, "Page_Load", isVisualBasic)
              || IdentifierEquals(method.MethodName, "Page_PreRender", isVisualBasic)))
        {
            return;
        }

        if (method.Declaration is not MethodDeclarationSyntax csharpMethod)
        {
            AddVisualBasicLifecycleContextFacts(manifest, page, method, pageFact, facts);
            return;
        }

        foreach (var statement in csharpMethod.DescendantNodes().OfType<IfStatementSyntax>())
        {
            if (!ContainsIsPostBack(statement.Condition))
            {
                continue;
            }

            var line = statement.SyntaxTree.GetLineSpan(statement.Condition.Span).StartLinePosition.Line + 1;
            if (HasLocalIsPostBackShadow(csharpMethod))
            {
                facts.Add(CreateGap(manifest, method.FilePath, line, "AmbiguousWebFormsIsPostBackReceiver", "A local or parameter shadows IsPostBack in this method; TraceMap did not treat the condition as Page lifecycle evidence."));
                continue;
            }
            var isNotPostBack = IsNotPostBackCondition(statement.Condition);
            if (!isNotPostBack && !IsPositivePostBackCondition(statement.Condition))
            {
                facts.Add(CreateGap(manifest, method.FilePath, line, "UnsupportedWebFormsIsPostBackCondition", "An IsPostBack condition is visible, but it is outside the bounded positive or negated IsPostBack shape."));
                continue;
            }

            var sourceIdentity = StructuralHandlerIdentity(page, method.MethodName, method.FilePath, method.Line);
            var branchKind = isNotPostBack ? "not-is-postback" : "is-postback";
            var targetIdentity = $"webforms-lifecycle-branch:{FactFactory.Hash($"{sourceIdentity}|{branchKind}|{line}", 24)}";
            facts.Add(CreateStaticCompositionFact(
                manifest,
                FactTypes.WebFormsLifecycleBranchCandidate,
                RuleIds.LegacyWebFormsLifecycleContext,
                EvidenceTiers.Tier3SyntaxOrTextual,
                method.FilePath,
                line,
                FactFactory.Hash(statement.Condition.ToString(), 32),
                sourceIdentity,
                targetIdentity,
                isNotPostBack ? "NotIsPostBackBranch" : "IsPostBackBranch",
                "bounded-static-webforms-lifecycle-context",
                isNotPostBack
                    ? "The syntax establishes an enclosing !IsPostBack branch candidate only; it does not prove which branch ran, lifecycle ordering, state availability, or runtime behavior."
                    : "The syntax establishes a positive IsPostBack branch candidate only; it does not prove which branch ran, lifecycle ordering, state availability, or runtime behavior.",
                [pageFact.FactId],
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["branchContext"] = $"{branchKind}-syntax",
                    ["lifecycleMethod"] = method.MethodName
                },
                statement.SyntaxTree.GetLineSpan(statement.Condition.Span).EndLinePosition.Line + 1));
        }
    }

    private static void AddVisualBasicLifecycleContextFacts(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsMethod method,
        CodeFact pageFact,
        List<CodeFact> facts)
    {
        foreach (var condition in method.Declaration.DescendantNodes()
            .Select(node => node switch
            {
                VBSyntax.MultiLineIfBlockSyntax block => block.IfStatement.Condition,
                VBSyntax.SingleLineIfStatementSyntax single => single.Condition,
                _ => null
            })
            .Where(condition => condition is not null)
            .Select(condition => condition!))
        {
            if (!TryClassifyVisualBasicPostBackCondition(condition, out var isNegative, out var isUnqualified))
            {
                if (condition.ToString().Contains("IsPostBack", StringComparison.OrdinalIgnoreCase))
                {
                    var line = condition.SyntaxTree.GetLineSpan(condition.Span).StartLinePosition.Line + 1;
                    facts.Add(CreateGap(manifest, method.FilePath, line, "UnsupportedWebFormsIsPostBackCondition", "A VB IsPostBack condition is visible but outside the bounded positive or negated shape."));
                }
                continue;
            }

            var span = condition.SyntaxTree.GetLineSpan(condition.Span);
            var lineNumber = span.StartLinePosition.Line + 1;
            if (isUnqualified && (HasVisualBasicIsPostBackShadow(method.Declaration)
                || (condition.DescendantNodesAndSelf().OfType<VBSyntax.IdentifierNameSyntax>()
                    .Any(identifier => identifier.Identifier.ValueText.Equals("Page", StringComparison.OrdinalIgnoreCase))
                    && HasVisualBasicIsPostBackShadow(method.Declaration, "Page"))))
            {
                facts.Add(CreateGap(manifest, method.FilePath, lineNumber, "AmbiguousWebFormsIsPostBackReceiver", "A VB local, parameter, or containing-type member shadows unqualified IsPostBack; TraceMap did not treat the condition as Page lifecycle evidence."));
                continue;
            }
            var sourceIdentity = StructuralHandlerIdentity(page, method.MethodName, method.FilePath, method.Line);
            var branchKind = isNegative ? "not-is-postback" : "is-postback";
            facts.Add(CreateStaticCompositionFact(
                manifest,
                FactTypes.WebFormsLifecycleBranchCandidate,
                RuleIds.LegacyWebFormsLifecycleContext,
                EvidenceTiers.Tier3SyntaxOrTextual,
                method.FilePath,
                lineNumber,
                FactFactory.Hash(condition.ToString(), 32),
                sourceIdentity,
                $"webforms-lifecycle-branch:{FactFactory.Hash($"{sourceIdentity}|{branchKind}|{lineNumber}", 24)}",
                isNegative ? "NotIsPostBackBranch" : "IsPostBackBranch",
                "bounded-static-webforms-lifecycle-context",
                "VB syntax establishes only a bounded IsPostBack branch candidate; it does not prove lifecycle execution, ordering, or runtime state.",
                [pageFact.FactId],
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["branchContext"] = $"{branchKind}-syntax",
                    ["lifecycleMethod"] = method.MethodName,
                    ["language"] = "Visual Basic"
                },
                Math.Max(lineNumber, span.EndLinePosition.Line + 1)));
        }
    }

    private static bool TryClassifyVisualBasicPostBackCondition(
        VBSyntax.ExpressionSyntax expression,
        out bool isNegative,
        out bool isUnqualified)
    {
        isNegative = false;
        isUnqualified = false;
        if (expression.ContainsDiagnostics) return false;
        // Only Boolean literal equality/inequality and Not are transparent.
        // Do not infer a branch from compound conditions or arbitrary values.
        for (var depth = 0; depth < 32; depth++)
        {
            if (expression is VBSyntax.ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
                continue;
            }
            if (expression is VBSyntax.UnaryExpressionSyntax unary && unary.IsKind(VB.SyntaxKind.NotExpression))
            {
                isNegative = !isNegative;
                expression = unary.Operand;
                continue;
            }
            if (expression is VBSyntax.BinaryExpressionSyntax binary
                && (binary.IsKind(VB.SyntaxKind.EqualsExpression) || binary.IsKind(VB.SyntaxKind.NotEqualsExpression)))
            {
                var literal = binary.Right as VBSyntax.LiteralExpressionSyntax;
                var operand = binary.Left;
                if (literal is null)
                {
                    literal = binary.Left as VBSyntax.LiteralExpressionSyntax;
                    operand = binary.Right;
                }
                if (literal is null || !(literal.IsKind(VB.SyntaxKind.TrueLiteralExpression)
                    || literal.IsKind(VB.SyntaxKind.FalseLiteralExpression))) return false;
                isNegative ^= literal.IsKind(VB.SyntaxKind.FalseLiteralExpression)
                    ^ binary.IsKind(VB.SyntaxKind.NotEqualsExpression);
                expression = operand;
                continue;
            }
            break;
        }

        if (expression is VBSyntax.IdentifierNameSyntax identifier
            && identifier.Identifier.ValueText.Equals("IsPostBack", StringComparison.OrdinalIgnoreCase))
        {
            isUnqualified = true;
            return true;
        }

        if (expression is VBSyntax.MemberAccessExpressionSyntax
            {
                Expression: VBSyntax.IdentifierNameSyntax receiver,
                Name: VBSyntax.IdentifierNameSyntax pageMember
            } && receiver.Identifier.ValueText.Equals("Page", StringComparison.OrdinalIgnoreCase)
              && pageMember.Identifier.ValueText.Equals("IsPostBack", StringComparison.OrdinalIgnoreCase))
        {
            isUnqualified = true; // Require local/member shadow checks for Page.
            return true;
        }

        return expression is VBSyntax.MemberAccessExpressionSyntax
        {
            Expression: VBSyntax.MeExpressionSyntax or VBSyntax.MyBaseExpressionSyntax,
            Name: VBSyntax.IdentifierNameSyntax member
        } && member.Identifier.ValueText.Equals("IsPostBack", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasVisualBasicIsPostBackShadow(SyntaxNode methodDeclaration, string shadowName = "IsPostBack")
    {
        bool IsPostBack(string name) => name.Equals(shadowName, StringComparison.OrdinalIgnoreCase);

        if (methodDeclaration is VBSyntax.MethodBlockBaseSyntax method
            && method.BlockStatement is VBSyntax.MethodStatementSyntax statement
            && (statement.ParameterList?.Parameters.Any(parameter => IsPostBack(parameter.Identifier.Identifier.ValueText)) ?? false))
        {
            return true;
        }

        if (methodDeclaration.DescendantNodes().OfType<VBSyntax.LocalDeclarationStatementSyntax>()
            .SelectMany(local => local.Declarators)
            .SelectMany(declarator => declarator.Names)
            .Any(name => IsPostBack(name.Identifier.ValueText)))
        {
            return true;
        }

        var containingType = methodDeclaration.Ancestors().OfType<VBSyntax.TypeBlockSyntax>().FirstOrDefault();
        return containingType is not null && containingType.Members.Any(member => member switch
        {
            VBSyntax.FieldDeclarationSyntax field => field.Declarators.SelectMany(declarator => declarator.Names).Any(name => IsPostBack(name.Identifier.ValueText)),
            VBSyntax.PropertyStatementSyntax property => IsPostBack(property.Identifier.ValueText),
            VBSyntax.PropertyBlockSyntax property => IsPostBack(property.PropertyStatement.Identifier.ValueText),
            VBSyntax.MethodStatementSyntax candidate => IsPostBack(candidate.Identifier.ValueText),
            VBSyntax.MethodBlockBaseSyntax candidate when candidate.BlockStatement is VBSyntax.MethodStatementSyntax candidateStatement => IsPostBack(candidateStatement.Identifier.ValueText),
            VBSyntax.EventStatementSyntax eventStatement => IsPostBack(eventStatement.Identifier.ValueText),
            _ => false
        });
    }

    private static void AddClientScriptFacts(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsMethod method,
        CodeFact pageFact,
        IReadOnlyDictionary<string, CodeFact[]> controlFactsByIdentity,
        IReadOnlyDictionary<string, WebFormsControl[]> controlsById,
        List<CodeFact> facts)
    {
        if (method.Declaration is not MethodDeclarationSyntax csharpMethod)
        {
            return;
        }

        foreach (var invocation in method.Declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var methodName = InvocationName(invocation);
            if (!ClientScriptRegistrationMethods.Contains(methodName))
            {
                continue;
            }

            var line = invocation.SyntaxTree.GetLineSpan(invocation.Span).StartLinePosition.Line + 1;
            if (!HasSupportedClientScriptReceiver(invocation, csharpMethod))
            {
                facts.Add(CreateGap(manifest, method.FilePath, line, "AmbiguousWebFormsClientScriptRegistrationReceiver", "A client-script-like method name has no supported Page, ClientScript, or ScriptManager receiver; TraceMap did not classify it as a registration."));
                continue;
            }
            var payloadExpression = ClientScriptPayloadExpression(invocation, methodName);
            if (payloadExpression is not LiteralExpressionSyntax payloadLiteral
                || !payloadLiteral.IsKind(SyntaxKind.StringLiteralExpression))
            {
                facts.Add(CreateGap(manifest, method.FilePath, line, "DynamicWebFormsClientScriptRegistration", "A client-script-like call does not match a supported overload with a literal string payload; TraceMap did not inspect or infer the script."));
                continue;
            }

            var payload = payloadLiteral.Token.ValueText;
            var payloadHash = FactFactory.Hash(payload, 32);
            var sourceIdentity = StructuralHandlerIdentity(page, method.MethodName, method.FilePath, method.Line);
            var targetIdentity = $"webforms-client-script:{payloadHash}";
            var branchContext = IsInsideNotPostBackTrueBranch(invocation, method)
                ? "inside-not-is-postback-syntax"
                : "not-observed";
            facts.Add(CreateStaticCompositionFact(
                manifest,
                FactTypes.WebFormsClientScriptRegistrationCandidate,
                RuleIds.LegacyWebFormsClientScript,
                EvidenceTiers.Tier3SyntaxOrTextual,
                method.FilePath,
                line,
                FactFactory.Hash(invocation.ToString(), 32),
                sourceIdentity,
                targetIdentity,
                methodName,
                "bounded-static-webforms-client-script",
                "A literal registration call is syntax evidence only; TraceMap stores a hash, does not render or execute the script, and does not prove registration success, branch execution, or client behavior.",
                [pageFact.FactId],
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["branchContext"] = branchContext,
                    ["payloadHash"] = payloadHash,
                    ["payloadLength"] = payload.Length.ToString(),
                    ["registrationMethod"] = methodName
                },
                invocation.SyntaxTree.GetLineSpan(invocation.Span).EndLinePosition.Line + 1));

            var literalPostBackStarts = new HashSet<int>();
            foreach (Match match in PostBackLiteralRegex().Matches(payload))
            {
                literalPostBackStarts.Add(match.Index);
                var value = MatchLiteralValue(match);
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }
                AddPostBackTargetFact(
                    manifest,
                    page,
                    pageFact,
                    controlFactsByIdentity,
                    controlsById,
                    new WebFormsPostBackTarget(
                        method.FilePath,
                        FactFactory.Hash(value, 32),
                        value.Length,
                        SafeIdentifier(value),
                        line,
                        invocation.SyntaxTree.GetLineSpan(invocation.Span).EndLinePosition.Line + 1,
                        FactFactory.Hash(invocation.ToString(), 32),
                        "client-script-literal"),
                    facts);
            }

            if (PostBackInvocationRegex().Matches(payload)
                .Any(match => !literalPostBackStarts.Contains(match.Index)))
            {
                facts.Add(CreateGap(
                    manifest,
                    method.FilePath,
                    line,
                    "DynamicWebFormsPostBackTarget",
                    "A literal registered script contains one or more __doPostBack calls without a supported literal first target; TraceMap did not infer those postback targets."));
            }
        }
    }

    private static void AddPostBackTargetFact(
        ScanManifest manifest,
        WebFormsPage page,
        CodeFact pageFact,
        IReadOnlyDictionary<string, CodeFact[]> controlFactsByIdentity,
        IReadOnlyDictionary<string, WebFormsControl[]> controlsById,
        WebFormsPostBackTarget target,
        List<CodeFact> facts)
    {
        var matches = target.StaticTargetId is null ? [] : controlsById.GetValueOrDefault(target.StaticTargetId) ?? [];
        var matchedControl = matches.Length == 1 ? matches[0] : null;
        var targetIdentity = matchedControl is null
            ? $"webforms-postback-target:{target.TargetHash}"
            : ControlIdentity(SurfaceIdentity(page.FilePath), matchedControl);
        var targetFact = matchedControl is null ? null : FindControlFact(controlFactsByIdentity, targetIdentity, matchedControl);
        facts.Add(CreateStaticCompositionFact(
            manifest,
            FactTypes.WebFormsPostBackTargetCandidate,
            RuleIds.LegacyWebFormsPostBackTarget,
            EvidenceTiers.Tier3SyntaxOrTextual,
            target.FilePath,
            target.Line,
            target.SnippetHash,
            SurfaceIdentity(page.FilePath),
            targetIdentity,
            "__doPostBack",
            matchedControl is null ? "reduced-static-webforms-postback-target" : "bounded-static-webforms-postback-target",
            "A literal __doPostBack target is a static candidate only; TraceMap does not execute client script, construct UniqueID values, submit a postback, or prove server-side dispatch.",
            new[] { pageFact.FactId, targetFact?.FactId },
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["sourceKind"] = target.SourceKind,
                ["targetHash"] = target.TargetHash,
                ["targetLength"] = target.TargetLength.ToString(),
                ["targetResolution"] = matchedControl is null ? "unresolved" : "same-surface-control"
            },
            target.EndLine));
        if (matches.Length != 1)
        {
            facts.Add(CreateGap(
                manifest,
                target.FilePath,
                target.Line,
                matches.Length > 1 ? "AmbiguousWebFormsPostBackTarget" : "UnresolvedWebFormsPostBackTarget",
                matches.Length > 1
                    ? "A literal __doPostBack target matched multiple controls on the same surface; TraceMap did not choose one."
                    : "A literal __doPostBack target could not be resolved to one same-surface control."));
        }
    }

    private static CodeFact CreateStaticCompositionFact(
        ScanManifest manifest,
        string factType,
        string ruleId,
        string evidenceTier,
        string filePath,
        int line,
        string? snippetHash,
        string sourceIdentity,
        string targetIdentity,
        string contractElement,
        string coverageLabel,
        string limitations,
        IEnumerable<string?> supportingFactIds,
        SortedDictionary<string, string>? additionalProperties = null,
        int? endLine = null)
    {
        var properties = additionalProperties ?? new SortedDictionary<string, string>(StringComparer.Ordinal);
        properties["coverageLabel"] = coverageLabel;
        properties["supportingFactIds"] = string.Join(",", supportingFactIds.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal));
        properties["ruleLimitations"] = limitations;
        return FactFactory.Create(
            manifest,
            factType,
            ruleId,
            evidenceTier,
            new EvidenceSpan(filePath, line, endLine ?? line, snippetHash, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: sourceIdentity,
            targetSymbol: targetIdentity,
            contractElement: contractElement,
            properties: properties);
    }

    private static void AddInlineClientBehaviorFacts(
        string repoPath,
        ScanManifest manifest,
        IReadOnlyList<FileInventoryItem> inventory,
        WebFormsPage page,
        CodeFact pageFact,
        IReadOnlyList<CodeFact> controlFacts,
        List<CodeFact> facts)
    {
        string markup;
        try
        {
            markup = File.ReadAllText(Path.Combine(repoPath, page.FilePath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var source = SourceText.From(markup);
        foreach (Match script in InlineScriptBlockRegex().Matches(MaskServerComments(markup)))
        {
            var attributes = ParseAttributes(script.Groups["attrs"].Value);
            if (attributes.ContainsKey("src"))
            {
                continue;
            }

            var body = script.Groups["body"];
            var clientEvents = new List<ClientEventContext>();
            foreach (Match binding in JQueryClientEventBindingRegex().Matches(body.Value))
            {
                var selector = binding.Groups["selector"].Value.Trim();
                var eventName = (binding.Groups["onEvent"].Success
                    ? binding.Groups["onEvent"].Value
                    : binding.Groups["shortcutEvent"].Value).ToLowerInvariant();
                var selectorInfo = ClassifyClientSelector(selector, page.Controls);
                var absoluteStart = body.Index + binding.Index;
                var openBrace = body.Index + binding.Index + binding.Length - 1;
                var closeBrace = FindJavascriptBlockEnd(markup, openBrace, body.Index + body.Length);
                var absoluteEnd = closeBrace >= openBrace ? closeBrace : absoluteStart + binding.Length - 1;
                var line = LineAt(source, absoluteStart);
                var endLine = LineAt(source, absoluteEnd);
                var identity = $"webforms-client-event:{FactFactory.Hash($"{SurfaceIdentity(page.FilePath)}|{selector}|{eventName}|{line}", 24)}";
                var matchingControlFacts = selectorInfo.ControlId is null
                    ? []
                    : controlFacts
                        .Where(fact => string.Equals(
                            fact.Properties.GetValueOrDefault("controlId"),
                            selectorInfo.ControlId,
                            StringComparison.OrdinalIgnoreCase))
                        .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
                        .ToArray();
                var matchingControlFact = matchingControlFacts.Length == 1 ? matchingControlFacts[0] : null;
                var expectedServerEvents = ExpectedServerEvents(eventName, selectorInfo.ControlId, page.Controls);
                var matchingServerBindings = selectorInfo.ControlId is null
                    ? []
                    : facts.Where(fact =>
                            fact.FactType == FactTypes.WebFormsEventBindingDeclared
                            && fact.Properties.GetValueOrDefault("surfaceIdentity") == SurfaceIdentity(page.FilePath)
                            && fact.Properties.GetValueOrDefault("controlId")?.Equals(selectorInfo.ControlId, StringComparison.OrdinalIgnoreCase) == true
                            && expectedServerEvents.Contains(fact.Properties.GetValueOrDefault("eventName") ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                        .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
                        .ToArray();
                var matchingServerBinding = matchingServerBindings.Length == 1 ? matchingServerBindings[0] : null;
                var matchingHandler = matchingServerBinding is null
                    ? null
                    : facts.SingleOrDefault(fact => fact.FactType == FactTypes.WebFormsHandlerResolved
                        && fact.Properties.GetValueOrDefault("bindingFactId") == matchingServerBinding.FactId);
                var supportingFactIds = new List<string?> { pageFact.FactId, matchingControlFact?.FactId };
                if (matchingServerBinding is not null)
                {
                    supportingFactIds.Add(matchingServerBinding.FactId);
                    supportingFactIds.Add(matchingHandler?.FactId);
                }

                var bindingProperties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["behaviorKind"] = "client-event-binding",
                    ["clientEventName"] = eventName,
                    ["selectorHash"] = FactFactory.Hash(selector, 32),
                    ["selectorKind"] = selectorInfo.Kind,
                    ["selectorTarget"] = selectorInfo.Target ?? "unavailable",
                    ["targetResolution"] = selectorInfo.Resolution,
                    ["staticTargetCount"] = selectorInfo.StaticTargetCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["serverBindingResolution"] = matchingServerBindings.Length == 0 ? "unavailable" : matchingServerBindings.Length == 1 ? "unique-static-binding" : "ambiguous-static-binding",
                    ["generatedClientIdDependency"] = selectorInfo.GeneratedClientIdDependency.ToString().ToLowerInvariant(),
                    ["surfaceIdentity"] = SurfaceIdentity(page.FilePath)
                };
                AddOptional(bindingProperties, "controlId", selectorInfo.ControlId);
                AddOptional(bindingProperties, "serverEventName", matchingServerBinding?.Properties.GetValueOrDefault("eventName"));
                AddOptional(bindingProperties, "serverHandlerName", matchingHandler?.Properties.GetValueOrDefault("handlerName") ?? matchingServerBinding?.Properties.GetValueOrDefault("handlerName"));
                var bindingFact = CreateStaticCompositionFact(
                    manifest,
                    FactTypes.WebFormsClientEventBindingCandidate,
                    RuleIds.LegacyWebFormsInlineClientBehavior,
                    EvidenceTiers.Tier3SyntaxOrTextual,
                    page.FilePath,
                    line,
                    FactFactory.Hash(binding.Value, 32),
                    SurfaceIdentity(page.FilePath),
                    identity,
                    eventName,
                    "bounded-static-webforms-inline-client-behavior",
                    "A supported inline jQuery event-binding shape is textual evidence only; it does not prove DOM selection, browser execution, event firing, postback, or server-handler execution.",
                    supportingFactIds,
                    bindingProperties,
                    endLine);
                facts.Add(bindingFact);
                clientEvents.Add(new ClientEventContext(identity, bindingFact.FactId, selectorInfo, eventName, openBrace, absoluteEnd));

                var callbackStart = openBrace + 1;
                var callbackLength = Math.Max(0, absoluteEnd - callbackStart);
                if (callbackLength == 0)
                {
                    continue;
                }
                var callback = markup.Substring(callbackStart, callbackLength);
                foreach (Match statement in JQueryStatementRegex().Matches(callback))
                {
                    var methods = JQueryMutationMethodRegex().Matches(statement.Value)
                        .Select(match => ClassifyClientMutation(match.Groups["method"].Value, statement.Value))
                        .Where(value => value is not null)
                        .Select(value => value!)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(value => value, StringComparer.Ordinal)
                        .ToArray();
                    if (methods.Length == 0)
                    {
                        continue;
                    }
                    var mutationSelector = statement.Groups["this"].Success ? "this" : statement.Groups["selector"].Value.Trim();
                    var mutationInfo = mutationSelector == "this"
                        ? new ClientSelector("event-source", "this", selectorInfo.ControlId, false, selectorInfo.ControlId is null ? "dynamic-selector-unresolved" : "event-source-control", selectorInfo.ControlId is null ? 0 : 1)
                        : ClassifyClientSelector(mutationSelector, page.Controls);
                    var mutationStart = callbackStart + statement.Index;
                    var mutationLine = LineAt(source, mutationStart);
                    var mutationEndLine = LineAt(source, mutationStart + statement.Length - 1);
                    var mutationIdentity = $"webforms-client-mutation:{FactFactory.Hash($"{identity}|{mutationSelector}|{string.Join(',', methods)}|{mutationLine}", 24)}";
                    var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["behaviorKind"] = "ui-mutation",
                        ["clientEventId"] = identity,
                        ["mutationKinds"] = string.Join(",", methods),
                        ["selectorHash"] = FactFactory.Hash(mutationSelector, 32),
                        ["selectorKind"] = mutationInfo.Kind,
                        ["selectorTarget"] = mutationInfo.Target ?? "unavailable",
                        ["targetResolution"] = mutationInfo.Resolution,
                        ["surfaceIdentity"] = SurfaceIdentity(page.FilePath)
                    };
                    AddOptional(properties, "controlId", mutationInfo.ControlId);
                    facts.Add(CreateStaticCompositionFact(
                        manifest,
                        FactTypes.WebFormsClientUiMutationCandidate,
                        RuleIds.LegacyWebFormsInlineClientBehavior,
                        EvidenceTiers.Tier3SyntaxOrTextual,
                        page.FilePath,
                        mutationLine,
                        FactFactory.Hash(statement.Value, 32),
                        identity,
                        mutationIdentity,
                        string.Join(",", methods),
                        "bounded-static-webforms-inline-client-behavior",
                        "A supported jQuery mutation call is textual evidence only; argument expressions are not evaluated and runtime DOM effects are not proven.",
                        [pageFact.FactId, matchingControlFact?.FactId],
                        properties,
                        mutationEndLine));
                }

                foreach (Match constraint in ClientMaximumLengthRegex().Matches(body.Value))
                {
                    var constraintStart = body.Index + constraint.Index;
                    var constraintName = constraint.Groups["name"].Value;
                    var insideCallback = constraintStart >= callbackStart && constraintStart < absoluteEnd;
                    var boundedPrecedingDeclaration = constraint.Index < binding.Index
                        && binding.Index - (constraint.Index + constraint.Length) <= 4096
                        && Regex.IsMatch(callback, $@"\b{Regex.Escape(constraintName)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
                    if (!insideCallback && !boundedPrecedingDeclaration)
                    {
                        continue;
                    }
                    var constraintLine = LineAt(source, constraintStart);
                    var constraintIdentity = $"webforms-client-constraint:{FactFactory.Hash($"{identity}|maximum-length|{constraint.Groups["value"].Value}|{constraintLine}", 24)}";
                    facts.Add(CreateStaticCompositionFact(
                        manifest,
                        FactTypes.WebFormsClientValidationConstraintCandidate,
                        RuleIds.LegacyWebFormsInlineClientBehavior,
                        EvidenceTiers.Tier3SyntaxOrTextual,
                        page.FilePath,
                        constraintLine,
                        FactFactory.Hash(constraint.Value, 32),
                        identity,
                        constraintIdentity,
                        "maximum-length",
                        "bounded-static-webforms-inline-client-behavior",
                        "A numeric maximum-length variable declared inside a supported callback or in a bounded preceding script scope and referenced by that callback is a validation/display candidate only; enforcement, user visibility, and business intent are not proven.",
                        [pageFact.FactId, matchingControlFact?.FactId],
                        new SortedDictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["behaviorKind"] = "validation-constraint",
                            ["clientEventId"] = identity,
                            ["constraintKind"] = "maximum-length",
                            ["constraintValue"] = constraint.Groups["value"].Value,
                            ["controlId"] = selectorInfo.ControlId ?? "unresolved",
                            ["selectorKind"] = selectorInfo.Kind,
                            ["selectorTarget"] = selectorInfo.Target ?? "unavailable",
                            ["targetResolution"] = selectorInfo.Resolution,
                            ["surfaceIdentity"] = SurfaceIdentity(page.FilePath)
                        }));
                }
            }

            var scriptType = attributes.GetValueOrDefault("type")?.Trim().ToLowerInvariant();
            var widgetRequests = scriptType is null or "" or "text/javascript" or "application/javascript" or "application/ecmascript" or "text/ecmascript"
                && !string.Equals(attributes.GetValueOrDefault("runat"), "server", StringComparison.OrdinalIgnoreCase)
                ? SortableRequests(body.Value, body.Index, source, manifest, page, pageFact, facts)
                : [];
            AddInlineClientHttpRequestFacts(manifest, inventory, page, pageFact, markup, source, body, clientEvents, widgetRequests, facts);
        }
    }

    private static ClientSelector ClassifyClientSelector(string selector, IReadOnlyList<WebFormsControl> controls)
    {
        string kind;
        string? target;
        if (selector.StartsWith('#') && ClientSelectorTokenRegex().IsMatch(selector[1..]))
        {
            kind = "exact-id";
            target = selector[1..];
        }
        else
        {
            var generatedId = ClientGeneratedIdSelectorRegex().Match(selector);
            if (generatedId.Success)
            {
                kind = generatedId.Groups["operator"].Value == "$" ? "id-suffix" : "id-contains";
                target = generatedId.Groups["target"].Value;
            }
            else if (selector.StartsWith('.') && ClientSelectorTokenRegex().IsMatch(selector[1..]))
            {
                kind = "css-class";
                target = selector[1..];
            }
            else
            {
                return new ClientSelector("unsupported", null, null, false, "dynamic-selector-unresolved", 0);
            }
        }

        var matches = controls.Where(control => kind != "css-class" &&
                (target.Equals(control.ControlId, StringComparison.OrdinalIgnoreCase)
                || kind == "exact-id" && target.EndsWith("_" + control.ControlId, StringComparison.OrdinalIgnoreCase)))
            .Select(control => control.ControlId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var controlId = matches.Length == 1 ? matches[0] : null;
        var generatedIdShape = kind is "id-suffix" or "id-contains"
            || kind == "exact-id" && (controlId is not null && !target.Equals(controlId, StringComparison.OrdinalIgnoreCase)
                || GeneratedWebFormsClientIdRegex().IsMatch(target));
        var resolution = matches.Length == 1
            ? "unique-static-target"
            : matches.Length > 1
                ? "multiple-templated-targets"
                : kind == "css-class"
                    ? "client-dom-selector"
                    : kind == "exact-id"
                        ? "no-static-target-declared"
                        : "dynamic-selector-unresolved";
        return new ClientSelector(kind, target, controlId, generatedIdShape, resolution, matches.Length);
    }

    private static IReadOnlyList<string> ExpectedServerEvents(
        string clientEventName,
        string? controlId,
        IReadOnlyList<WebFormsControl> controls)
    {
        if (clientEventName.Equals("click", StringComparison.OrdinalIgnoreCase))
        {
            return ["OnClick"];
        }
        if (!clientEventName.Equals("change", StringComparison.OrdinalIgnoreCase) || controlId is null)
        {
            return [];
        }
        var controlType = controls.SingleOrDefault(control => control.ControlId.Equals(controlId, StringComparison.OrdinalIgnoreCase))?.ControlType ?? string.Empty;
        if (controlType.Contains("RadioButton", StringComparison.OrdinalIgnoreCase)
            || controlType.Contains("CheckBox", StringComparison.OrdinalIgnoreCase))
        {
            return ["OnCheckedChanged"];
        }
        if (controlType.Contains("List", StringComparison.OrdinalIgnoreCase))
        {
            return ["OnSelectedIndexChanged"];
        }
        if (controlType.Contains("TextBox", StringComparison.OrdinalIgnoreCase))
        {
            return ["OnTextChanged"];
        }
        return [];
    }

    private static void AddInlineClientHttpRequestFacts(
        ScanManifest manifest,
        IReadOnlyList<FileInventoryItem> inventory,
        WebFormsPage page,
        CodeFact pageFact,
        string markup,
        SourceText source,
        Group body,
        IReadOnlyList<ClientEventContext> clientEvents,
        IReadOnlyDictionary<int, SortableRequest> widgetRequests,
        List<CodeFact> facts)
    {
        var handlerFiles = inventory
            .Select(item => FileInventory.NormalizeRelativePath(item.RelativePath))
            .Where(path => path.EndsWith(".ashx", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        foreach (Match ajax in JQueryAjaxStartRegex().Matches(body.Value))
        {
            var absoluteStart = body.Index + ajax.Index;
            var openBrace = body.Index + ajax.Index + ajax.Length - 1;
            var widgetRequest = widgetRequests.GetValueOrDefault(absoluteStart);
            var closeBrace = widgetRequest is null ? FindJavascriptBlockEnd(markup, openBrace, body.Index + body.Length)
                : body.Index + widgetRequest.OptionsEnd - 1;
            if (closeBrace < openBrace)
            {
                continue;
            }
            var rawRequest = markup.Substring(openBrace, closeBrace - openBrace + 1);
            var requestText = widgetRequest is null ? rawRequest
                : widgetRequest.ParsedScript[widgetRequest.OptionsStart..widgetRequest.OptionsEnd];
            var url = JavascriptLiteralProperty(requestText, "url");
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }
            var methodValue = JavascriptLiteralProperty(requestText, "type") ?? JavascriptLiteralProperty(requestText, "method");
            var httpMethod = methodValue?.ToUpperInvariant() ?? "GET";
            var endpointPath = url.Split(['?', '#'], 2)[0].Replace('\\', '/').Trim();
            var normalizedEndpointPath = endpointPath.TrimStart('/');
            var endpointName = Path.GetFileName(endpointPath);
            // A scheme or network-path URL names another origin; a same-named local
            // .ashx file is not evidence for that request's handler.
            var externalEndpoint = endpointPath.StartsWith("//", StringComparison.Ordinal)
                || Regex.IsMatch(endpointPath, "\\A[A-Za-z][A-Za-z0-9+.-]*:", RegexOptions.CultureInvariant);
            var candidates = externalEndpoint ? [] : handlerFiles
                .Where(path => normalizedEndpointPath.Equals(path, StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith("/" + normalizedEndpointPath, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (!externalEndpoint && candidates.Length == 0 && !string.IsNullOrWhiteSpace(endpointName))
            {
                var fileNameMatches = handlerFiles.Where(path => Path.GetFileName(path).Equals(endpointName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (fileNameMatches.Length == 1)
                {
                    candidates = fileNameMatches;
                }
            }
            var targetResolution = externalEndpoint
                ? "external-absolute-url-not-resolved"
                : candidates.Length == 1
                ? "unique-repository-handler-file"
                : candidates.Length > 1
                    ? "ambiguous-repository-handler-file"
                    : "no-static-handler-file-declared";
            var enclosingEvent = widgetRequest?.Trigger ?? clientEvents
                .Where(item => absoluteStart > item.OpenBrace && closeBrace <= item.CloseBrace)
                .OrderBy(item => item.CloseBrace - item.OpenBrace)
                .FirstOrDefault();
            var callbacks = widgetRequest?.CallbackKinds ?? JavascriptCallbackPropertyRegex().Matches(requestText)
                .Select(match => match.Groups["kind"].Value.ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            var contentType = JavascriptLiteralProperty(requestText, "contentType") ?? string.Empty;
            var dataType = JavascriptLiteralProperty(requestText, "dataType") ?? string.Empty;
            var line = LineAt(source, absoluteStart);
            var endLine = LineAt(source, closeBrace);
            var identity = $"webforms-client-http:{FactFactory.Hash($"{SurfaceIdentity(page.FilePath)}|{url}|{httpMethod}|{line}", 24)}";
            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["behaviorKind"] = "client-http-request",
                ["callbackKinds"] = callbacks.Length == 0 ? "none-observed" : string.Join(",", callbacks),
                ["coverageLabel"] = "bounded-static-webforms-inline-client-http",
                ["endpointKind"] = endpointName.EndsWith(".ashx", StringComparison.OrdinalIgnoreCase) ? "ashx" : "literal-url",
                ["endpointName"] = endpointName.Length is > 0 and <= 128 ? endpointName : "unavailable",
                ["endpointPathHash"] = FactFactory.Hash(endpointPath, 32),
                ["httpMethod"] = httpMethod,
                ["eventName"] = $"HTTP {httpMethod}",
                ["eventSourceIdentity"] = identity,
                ["handlerName"] = "ProcessRequest",
                ["requestVerificationTokenCandidate"] = requestText.Contains("__RequestVerificationToken", StringComparison.Ordinal) ? "true" : "false",
                ["surfaceIdentity"] = SurfaceIdentity(page.FilePath),
                ["targetResolution"] = targetResolution
            };
            if (widgetRequest is not null)
                foreach (var operation in widgetRequest.CallbackOperations) properties.Add(operation.Key, operation.Value);
            AddOptional(properties, "contentTypeKind", ClassifyClientContentType(contentType));
            AddOptional(properties, "dataType", SafeClientLiteral(dataType));
            AddOptional(properties, "endpointDeclarationFile", candidates.Length == 1 ? candidates[0] : null);
            AddOptional(properties, "clientEventId", enclosingEvent?.Identity);
            AddOptional(properties, "clientEventName", enclosingEvent?.EventName);
            AddOptional(properties, "selectorKind", enclosingEvent?.Selector.Kind);
            AddOptional(properties, "selectorTarget", enclosingEvent?.Selector.Target);
            AddOptional(properties, "selectorResolution", enclosingEvent?.Selector.Resolution);
            AddOptional(properties, "controlId", enclosingEvent?.Selector.ControlId);
            facts.Add(CreateStaticCompositionFact(
                manifest,
                FactTypes.WebFormsClientHttpRequestCandidate,
                RuleIds.LegacyWebFormsInlineClientHttpRequest,
                EvidenceTiers.Tier3SyntaxOrTextual,
                page.FilePath,
                line,
                FactFactory.Hash(rawRequest, 32),
                enclosingEvent?.Identity ?? SurfaceIdentity(page.FilePath),
                identity,
                endpointName.Length is > 0 and <= 128 ? endpointName : "client-http-request",
                "bounded-static-webforms-inline-client-http",
                "A literal inline jQuery AJAX request is static textual evidence only; it does not prove DOM event association, request execution, routing, handler execution, authentication, authorization, response success, callback execution, or runtime reachability.",
                [pageFact.FactId, enclosingEvent?.FactId],
                properties,
                endLine));
        }
    }

    private static void AddClientHttpHandlerResolutionFacts(
        string repoPath,
        ScanManifest manifest,
        IReadOnlyList<FileInventoryItem> inventory,
        WebFormsContext context,
        IReadOnlyList<CodeFact> existingFacts,
        List<CodeFact> facts)
    {
        var inventoryPaths = inventory.Select(item => FileInventory.NormalizeRelativePath(item.RelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var request in facts.Where(fact => fact.FactType == FactTypes.WebFormsClientHttpRequestCandidate)
                     .Where(fact => fact.Properties.GetValueOrDefault("targetResolution") == "unique-repository-handler-file")
                     .OrderBy(fact => fact.FactId, StringComparer.Ordinal).ToArray())
        {
            var handlerFile = request.Properties.GetValueOrDefault("endpointDeclarationFile");
            if (string.IsNullOrWhiteSpace(handlerFile))
            {
                continue;
            }

            string text;
            try
            {
                text = File.ReadAllText(Path.Combine(repoPath, handlerFile));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                facts.Add(CreateClientHttpHandlerGap(manifest, request, handlerFile, 1,
                    "UnreadableClientHttpHandlerFile", "The uniquely matched .ashx handler file could not be read."));
                continue;
            }

            var directive = WebHandlerDirectiveRegex().Match(text);
            var line = directive.Success ? LineAt(SourceText.From(text), directive.Index) : 1;
            var attributes = directive.Success
                ? ParseAttributes(directive.Groups["attrs"].Value)
                : new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var handlerType = SafeIdentifier(attributes.GetValueOrDefault("Class"));
            if (!directive.Success || handlerType is null)
            {
                facts.Add(CreateClientHttpHandlerGap(manifest, request, handlerFile, line,
                    "ClientHttpHandlerDirectiveUnavailable", "The matched .ashx file has no supported WebHandler Class declaration."));
                continue;
            }

            var directiveProperties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "bounded-structural-webforms-client-http-handler",
                ["handlerSurfaceFile"] = handlerFile,
                ["handlerTypeName"] = handlerType,
                ["ruleLimitations"] = "The WebHandler directive is static declaration evidence only and does not prove deployment mapping, request dispatch, handler construction, or execution.",
                ["supportingFactIds"] = request.FactId,
                ["surfaceIdentity"] = request.Properties.GetValueOrDefault("surfaceIdentity") ?? request.SourceSymbol ?? string.Empty
            };
            var directiveFact = FactFactory.Create(
                manifest,
                FactTypes.WebFormsClientHttpHandlerDeclared,
                RuleIds.LegacyWebFormsClientHttpHandlerResolution,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(handlerFile, line, line, FactFactory.Hash(directive.Value, 32), "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
                sourceSymbol: request.TargetSymbol,
                targetSymbol: handlerType,
                contractElement: Path.GetFileName(handlerFile),
                properties: directiveProperties);
            facts.Add(directiveFact);

            var sourcePaths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var webRoot = FindWebApplicationRoot(handlerFile, inventory);
            foreach (var attributeName in new[] { "CodeBehind", "CodeFile" })
            {
                var resolved = ResolveMarkupReferencePath(handlerFile, webRoot, attributes.GetValueOrDefault(attributeName));
                if (resolved is not null && inventoryPaths.Contains(resolved))
                {
                    sourcePaths.Add(resolved);
                }
            }
            foreach (var declaration in existingFacts.Where(fact => fact.FactType == FactTypes.TypeDeclared)
                         .Where(fact => PageTypeMatches(handlerType, WebFormsDeclarationQualifiedName(fact),
                             attributes.GetValueOrDefault("Language")?.Equals("VB", StringComparison.OrdinalIgnoreCase) == true)))
            {
                if (inventoryPaths.Contains(declaration.Evidence.FilePath))
                {
                    sourcePaths.Add(declaration.Evidence.FilePath);
                }
            }

            var codeFiles = sourcePaths
                .Select(path => context.CodeFiles.FirstOrDefault(file => file.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase))
                    ?? ParseCodeFile(repoPath, path))
                .Where(file => file is not null)
                .Select(file => file!)
                .ToList();
            var inlineHandlerCode = ParseInlineWebHandlerCodeFile(handlerFile, text, attributes.GetValueOrDefault("Language"), directive);
            if (inlineHandlerCode is not null)
            {
                codeFiles.Add(inlineHandlerCode);
            }
            var methods = codeFiles
                .SelectMany(file => file.Methods)
                .Where(method => IdentifierEquals(method.MethodName, "ProcessRequest", IsVisualBasicMethod(method))
                    && PageTypeMatches(handlerType, method.PageTypeName, IsVisualBasicMethod(method)))
                .GroupBy(method => $"{method.FilePath}|{method.Line}|{method.EndLine}", StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(method => method.FilePath, StringComparer.Ordinal)
                .ThenBy(method => method.Line)
                .ToArray();
            if (methods.Length != 1)
            {
                facts.Add(CreateClientHttpHandlerGap(manifest, request, handlerFile, line,
                    methods.Length == 0 ? "ClientHttpProcessRequestUnavailable" : "AmbiguousClientHttpProcessRequest",
                    methods.Length == 0
                        ? "No unique source declaration for the .ashx ProcessRequest entry point was retained."
                        : "Multiple ProcessRequest declarations matched the .ashx handler type."));
                continue;
            }

            var method = methods[0];
            var semantic = FindSemanticHandlerEvidence(method, existingFacts);
            var tier = semantic is null ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier1Semantic;
            var handlerSymbol = SemanticHandlerSymbol(semantic) ?? StructuralHandlerCallSymbol(method);
            var handlerSymbolId = SemanticHandlerSymbolId(semantic)
                ?? $"webforms-http-handler:{FactFactory.Hash($"{handlerFile}|{method.FilePath}|{method.Line}|{handlerSymbol}", 24)}";
            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["bindingFactId"] = request.FactId,
                ["clientHttpRequestFactId"] = request.FactId,
                ["controlId"] = request.Properties.GetValueOrDefault("endpointName") ?? "ashx-handler",
                ["coverageLabel"] = semantic is null ? "bounded-structural-webforms-client-http-handler" : "bounded-semantic-webforms-client-http-handler",
                ["eventName"] = request.Properties.GetValueOrDefault("eventName") ?? "HTTP",
                ["eventSourceIdentity"] = request.Properties.GetValueOrDefault("eventSourceIdentity") ?? request.TargetSymbol ?? request.FactId,
                ["handlerName"] = "ProcessRequest",
                ["handlerSurfaceFile"] = handlerFile,
                ["handlerSymbol"] = handlerSymbol,
                ["handlerSymbolId"] = handlerSymbolId,
                ["linkedCodePath"] = method.FilePath,
                ["markupFile"] = request.Evidence.FilePath,
                ["pageTypeName"] = handlerType,
                ["resolutionKind"] = semantic is null ? "StructuralWebHandlerProcessRequest" : "SemanticWebHandlerProcessRequest",
                ["ruleLimitations"] = "A literal AJAX route, WebHandler directive, and unique ProcessRequest source declaration form a static join only; deployment mapping, runtime request dispatch, authentication, authorization, handler execution, and downstream execution are not proven.",
                ["sourceSymbolId"] = handlerSymbolId,
                ["supportingFactIds"] = string.Join(",", new[] { request.FactId, directiveFact.FactId }.OrderBy(value => value, StringComparer.Ordinal)),
                ["surfaceIdentity"] = request.Properties.GetValueOrDefault("surfaceIdentity") ?? request.SourceSymbol ?? string.Empty
            };
            var resolutionFact = FactFactory.Create(
                manifest,
                FactTypes.WebFormsHandlerResolved,
                RuleIds.LegacyWebFormsClientHttpHandlerResolution,
                tier,
                new EvidenceSpan(method.FilePath, method.Line, method.EndLine, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
                sourceSymbol: properties["eventSourceIdentity"],
                targetSymbol: handlerSymbolId,
                contractElement: "ProcessRequest",
                properties: properties);
            facts.Add(resolutionFact);
            if (method.FilePath.Equals(handlerFile, StringComparison.OrdinalIgnoreCase))
            {
                AddInlineWebHandlerCallFacts(manifest, method, handlerSymbol, resolutionFact, facts);
            }
        }
    }

    private static WebFormsCodeFile? ParseInlineWebHandlerCodeFile(
        string handlerFile,
        string text,
        string? language,
        Match directive)
    {
        var chars = text.ToCharArray();
        for (var index = directive.Index; index < directive.Index + directive.Length; index++)
        {
            if (chars[index] is not ('\r' or '\n')) chars[index] = ' ';
        }
        var source = SourceText.From(new string(chars));
        if (language?.Equals("VB", StringComparison.OrdinalIgnoreCase) == true
            || language?.Equals("VisualBasic", StringComparison.OrdinalIgnoreCase) == true)
        {
            var tree = VB.VisualBasicSyntaxTree.ParseText(source, path: handlerFile);
            var root = (VBSyntax.CompilationUnitSyntax)tree.GetRoot();
            var methods = root.DescendantNodes().OfType<VBSyntax.MethodBlockBaseSyntax>()
                .Select(block => ToVisualBasicMethodInfo(tree, block))
                .Where(method => method is not null)
                .Select(method => method!)
                .OrderBy(method => method.Line)
                .ThenBy(method => method.MethodName, StringComparer.Ordinal)
                .ToArray();
            return methods.Length == 0 ? null : new WebFormsCodeFile(handlerFile, methods, []);
        }

        if (language?.Equals("C#", StringComparison.OrdinalIgnoreCase) == true
            || language?.Equals("CSharp", StringComparison.OrdinalIgnoreCase) == true)
        {
            var tree = CSharpSyntaxTree.ParseText(source, path: handlerFile);
            var root = tree.GetCompilationUnitRoot();
            var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Select(method => ToMethodInfo(tree, method))
                .OrderBy(method => method.Line)
                .ThenBy(method => method.MethodName, StringComparer.Ordinal)
                .ToArray();
            return methods.Length == 0 ? null : new WebFormsCodeFile(handlerFile, methods, []);
        }

        return null;
    }

    private static void AddInlineWebHandlerCallFacts(
        ScanManifest manifest,
        WebFormsMethod method,
        string handlerSymbol,
        CodeFact resolution,
        List<CodeFact> facts)
    {
        const int maxCalls = 256;
        var visualBasicCalls = method.Declaration.DescendantNodes()
            .OfType<VBSyntax.InvocationExpressionSyntax>()
            .Select(invocation => (Node: (SyntaxNode)invocation, Name: VisualBasicInvocationName(invocation.Expression)));
        var csharpCalls = method.Declaration.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Select(invocation => (Node: (SyntaxNode)invocation, Name: (string?)InvocationName(invocation)));
        var calls = visualBasicCalls
            .Concat(csharpCalls)
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .OrderBy(item => item.Node.SpanStart)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToArray();
        foreach (var call in calls.Take(maxCalls))
        {
            var span = call.Node.SyntaxTree.GetLineSpan(call.Node.Span);
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.CallEdge,
                RuleIds.LegacyWebFormsClientHttpHandlerResolution,
                EvidenceTiers.Tier3SyntaxOrTextual,
                new EvidenceSpan(
                    method.FilePath,
                    span.StartLinePosition.Line + 1,
                    Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1),
                    FactFactory.Hash(call.Node.ToString(), 32),
                    "LegacyWebFormsExtractor",
                    ScannerVersions.LegacyWebFormsExtractor),
                sourceSymbol: handlerSymbol,
                targetSymbol: call.Name,
                contractElement: call.Name,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["callKind"] = "InlineWebHandlerSyntaxInvocation",
                    ["calleeName"] = call.Name!,
                    ["callerName"] = handlerSymbol,
                    ["coverageLabel"] = "reduced-static-webforms-client-http-handler-call",
                    ["ruleLimitations"] = "Inline .ashx call evidence is syntax-only and does not prove overload resolution, receiver type, dynamic dispatch, branch feasibility, runtime request handling, or callee execution.",
                    ["supportingFactIds"] = resolution.FactId
                }));
        }
        if (calls.Length > maxCalls)
        {
            facts.Add(CreateClientHttpHandlerGap(manifest, resolution, method.FilePath, method.Line,
                "ClientHttpInlineHandlerCallLimitReached", "Inline .ashx ProcessRequest call extraction reached its bounded per-handler limit."));
        }
    }

    private static string? VisualBasicInvocationName(VBSyntax.ExpressionSyntax? expression) => expression switch
    {
        VBSyntax.IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        VBSyntax.GenericNameSyntax generic => generic.Identifier.ValueText,
        VBSyntax.MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null
    };

    private static CodeFact CreateClientHttpHandlerGap(
        ScanManifest manifest,
        CodeFact request,
        string handlerFile,
        int line,
        string gapKind,
        string message) =>
        FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.LegacyWebFormsClientHttpHandlerResolution,
            EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(handlerFile, line, line, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: request.TargetSymbol,
            targetSymbol: request.FactId,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "reduced-static-webforms-client-http-handler",
                ["gapKind"] = gapKind,
                ["message"] = message,
                ["ruleLimitations"] = "Missing or ambiguous static handler evidence is an analysis gap and is not proof that the request has no runtime handler.",
                ["supportingFactIds"] = request.FactId,
                ["surfaceIdentity"] = request.Properties.GetValueOrDefault("surfaceIdentity") ?? request.SourceSymbol ?? string.Empty
            });

    private static string StructuralHandlerCallSymbol(WebFormsMethod method)
    {
        if (method.Declaration is VBSyntax.MethodBlockBaseSyntax
            {
                BlockStatement: VBSyntax.MethodStatementSyntax statement
            })
        {
            var parameterTypes = statement.ParameterList?.Parameters.Select(parameter =>
                parameter.AsClause is VBSyntax.SimpleAsClauseSyntax simple
                    ? simple.Type.ToString().Trim()
                    : "unavailable") ?? [];
            return $"{method.PageTypeName}.{method.MethodName}({string.Join(",", parameterTypes)})";
        }

        // The C# syntax fallback identifies the containing caller by member name.
        return method.MethodName;
    }

    private static string? ClassifyClientContentType(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Contains("application/json", StringComparison.OrdinalIgnoreCase)) return "json";
        if (value.Contains("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)) return "form-urlencoded";
        return "other-literal";
    }

    private static string? SafeClientLiteral(string value) =>
        value.Length is > 0 and <= 32 && value.All(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            ? value.ToLowerInvariant()
            : null;

    private static string? JavascriptLiteralProperty(string text, string propertyName) =>
        JavascriptLiteralPropertyRegex().Matches(text)
            .FirstOrDefault(match => match.Groups["name"].Value.Equals(propertyName, StringComparison.OrdinalIgnoreCase))?
            .Groups["value"].Value;

    private static void AddInlineServerExpressionFacts(
        string repoPath,
        ScanManifest manifest,
        WebFormsPage page,
        CodeFact pageFact,
        IReadOnlyList<CodeFact> existingFacts,
        List<CodeFact> facts)
    {
        string markup;
        try
        {
            markup = File.ReadAllText(Path.Combine(repoPath, page.FilePath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var declarationFacts = existingFacts
            .Where(fact => fact.FactType == FactTypes.TypeDeclared)
            .Select(fact => (Fact: fact, QualifiedName: WebFormsDeclarationQualifiedName(fact)))
            .Where(item => !string.IsNullOrWhiteSpace(item.QualifiedName))
            .ToArray();
        if (declarationFacts.Length == 0)
        {
            return;
        }

        var source = SourceText.From(markup);
        var directive = DirectiveRegex().Match(MaskServerComments(markup));
        var language = directive.Success ? ParseAttributes(directive.Groups["attrs"].Value).GetValueOrDefault("Language") : null;
        var caseInsensitive = language is not null
            ? language.Equals("VB", StringComparison.OrdinalIgnoreCase) || language.Equals("VisualBasic", StringComparison.OrdinalIgnoreCase)
            : page.LinkedCodePath?.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) == true;
        var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (Match expression in InlineServerExpressionRegex().Matches(MaskServerComments(markup)))
        {
            var expressionBody = expression.Groups["body"];
            // `Eval("Customer.Name")` names a data-item property path, not a type reference.
            foreach (Match reference in QualifiedIdentifierReferenceRegex().Matches(MaskExpressionStringLiterals(expressionBody.Value, caseInsensitive)))
            {
                var matching = declarationFacts
                    .Where(item => reference.Value.Equals(item.QualifiedName, comparison)
                        || reference.Value.StartsWith(item.QualifiedName + ".", comparison))
                    .OrderByDescending(item => item.QualifiedName!.Length)
                    .ThenBy(item => item.Fact.FactId, StringComparer.Ordinal)
                    .ToArray();
                if (matching.Length == 0)
                {
                    continue;
                }
                var longestName = matching[0].QualifiedName!;
                var longest = matching.Where(item => item.QualifiedName!.Equals(longestName, comparison)).ToArray();
                var declarationSites = longest
                    .GroupBy(item => $"{item.Fact.Evidence.FilePath}|{item.Fact.Evidence.StartLine}|{item.QualifiedName}", caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                    .ToArray();
                if (declarationSites.Length != 1)
                {
                    continue;
                }
                var declaration = declarationSites[0]
                    .OrderBy(item => item.Fact.EvidenceTier == EvidenceTiers.Tier1Semantic ? 0 : 1)
                    .ThenBy(item => item.Fact.FactId, StringComparer.Ordinal)
                    .First().Fact;
                var absoluteStart = expressionBody.Index + reference.Index;
                var line = LineAt(source, absoluteStart);
                var endLine = LineAt(source, absoluteStart + reference.Length - 1);
                var memberSuffix = reference.Value.Length > longestName.Length ? reference.Value[(longestName.Length + 1)..] : string.Empty;
                var declarationPath = FileInventory.NormalizeRelativePath(declaration.Evidence.FilePath);
                var pathKind = declarationPath.StartsWith("App_Code/", StringComparison.OrdinalIgnoreCase)
                    || declarationPath.Contains("/App_Code/", StringComparison.OrdinalIgnoreCase)
                        ? "app-code"
                        : "repository-source";
                var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["behaviorKind"] = "inline-server-reference",
                    ["coverageLabel"] = "reduced-static-webforms-inline-server-expression",
                    ["declarationFile"] = declarationPath,
                    ["declarationPathKind"] = pathKind,
                    ["expressionKind"] = expression.Groups["marker"].Value == "#" ? "data-binding-expression" : "render-expression",
                    ["memberPathHash"] = FactFactory.Hash(memberSuffix, 32),
                    ["memberPathSegmentCount"] = string.IsNullOrEmpty(memberSuffix) ? "0" : memberSuffix.Split('.').Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["referencedTypeName"] = longestName,
                    ["referenceHash"] = FactFactory.Hash(reference.Value, 32),
                    ["surfaceIdentity"] = SurfaceIdentity(page.FilePath),
                    ["targetResolution"] = "unique-repository-declaration"
                };
                facts.Add(CreateStaticCompositionFact(
                    manifest,
                    FactTypes.WebFormsInlineServerExpressionReferenceCandidate,
                    RuleIds.LegacyWebFormsInlineServerExpression,
                    EvidenceTiers.Tier3SyntaxOrTextual,
                    page.FilePath,
                    line,
                    FactFactory.Hash(expression.Value, 32),
                    SurfaceIdentity(page.FilePath),
                    declaration.TargetSymbol ?? longestName,
                    longestName,
                    "reduced-static-webforms-inline-server-expression",
                    "A bounded inline server-expression reference joined to one repository declaration is syntax evidence only; it does not prove ASP.NET dynamic compilation, member binding, expression execution, rendered output, or runtime reachability.",
                    [pageFact.FactId, declaration.FactId],
                    properties,
                    endLine));
            }
        }
    }

    private static string? WebFormsDeclarationQualifiedName(CodeFact fact)
    {
        var qualifiedName = fact.Properties.GetValueOrDefault("qualifiedName") ?? fact.TargetSymbol;
        if (fact.EvidenceTier == EvidenceTiers.Tier1Semantic)
        {
            // Compiler qualification is not part of a markup identifier. Preserve
            // actual containing types (including repeated names) and root namespaces.
            return qualifiedName?.StartsWith("Global.", StringComparison.Ordinal) == true ? qualifiedName[7..]
                : qualifiedName?.StartsWith("global::", StringComparison.Ordinal) == true ? qualifiedName[8..] : qualifiedName;
        }
        var name = fact.Properties.GetValueOrDefault("name");
        if (string.IsNullOrWhiteSpace(qualifiedName) || string.IsNullOrWhiteSpace(name))
        {
            return qualifiedName;
        }

        // The projectless VB syntax declaration shape can repeat the declared type
        // because its enclosing TypeBlock also reports the same statement. Normalize
        // only that exact terminal duplication for bounded markup-reference matching.
        var duplicatedSuffix = $".{name}.{name}";
        return qualifiedName.EndsWith(duplicatedSuffix, StringComparison.OrdinalIgnoreCase)
            ? qualifiedName[..^(name.Length + 1)]
            : qualifiedName;
    }

    // Scans only the enclosing inline script body: a callback must not borrow braces,
    // requests, or mutations from later scripts. Comments are skipped so apostrophes
    // in `// don't ...` do not flip string state.
    // Length-preserving: string/char literal contents become spaces so match offsets stay valid.
    private static string MaskExpressionStringLiterals(string text, bool visualBasic)
    {
        var chars = text.ToCharArray();
        if (!visualBasic)
        {
            // Roslyn preserves interpolation expressions as executable syntax,
            // including nested strings, escaped braces and verbatim/raw literals.
            var expression = SyntaxFactory.ParseExpression(text);
            foreach (var node in expression.DescendantNodesAndSelf())
            {
                if (node is LiteralExpressionSyntax literal
                    && (literal.IsKind(SyntaxKind.StringLiteralExpression)
                        || literal.IsKind(SyntaxKind.CharacterLiteralExpression))
                    || node is InterpolatedStringTextSyntax or InterpolationFormatClauseSyntax)
                {
                    for (var masked = node.SpanStart; masked < Math.Min(node.Span.End, chars.Length); masked++)
                        chars[masked] = ' ';
                }
            }
            return new string(chars);
        }
        for (var index = 0; index < chars.Length; index++)
        {
            var quote = chars[index];
            if (quote != '"' && (visualBasic || quote != '\''))
            {
                continue;
            }
            var end = index + 1;
            while (end < chars.Length)
            {
                if (!visualBasic && chars[end] == '\\' && end + 1 < chars.Length) { end += 2; continue; }
                if (chars[end] == quote)
                {
                    if (visualBasic && end + 1 < chars.Length && chars[end + 1] == quote) { end += 2; continue; }
                    break;
                }
                end++;
            }
            var stop = Math.Min(end, chars.Length - 1);
            for (var masked = index; masked <= stop; masked++) chars[masked] = ' ';
            index = stop;
        }
        return new string(chars);
    }

    internal static int FindJavascriptBlockEnd(string text, int openBrace, int limit)
    {
        var depth = 0;
        var quote = '\0';
        var escaped = false;
        var expressionStart = true;
        limit = Math.Min(limit, text.Length);
        for (var index = openBrace; index < limit; index++)
        {
            var current = text[index];
            if (quote != '\0')
            {
                if (escaped) { escaped = false; continue; }
                if (current == '\\') { escaped = true; continue; }
                if (current == quote) { quote = '\0'; expressionStart = false; }
                continue;
            }
            if ((current == '/' && index + 1 < limit && text[index + 1] == '/')
                || (current == '<' && index + 4 <= limit && text.AsSpan(index, 4).SequenceEqual("<!--")))
            {
                var newline = text.IndexOf('\n', index + 2, limit - index - 2);
                if (newline < 0) return -1;
                index = newline;
                continue;
            }
            if (current == '/' && index + 1 < limit && text[index + 1] == '*')
            {
                var close = text.IndexOf("*/", index + 2, limit - index - 2, StringComparison.Ordinal);
                if (close < 0) return -1;
                index = close + 1;
                continue;
            }
            if (current is '\'' or '"' or '`') { quote = current; continue; }
            if (current == '/' && expressionStart)
            {
                var inClass = false;
                var closed = false;
                for (++index; index < limit; index++)
                {
                    current = text[index];
                    if (current is '\r' or '\n') return -1;
                    if (current == '\\') { index++; continue; }
                    if (current == '[') inClass = true;
                    else if (current == ']') inClass = false;
                    else if (current == '/' && !inClass) { closed = true; break; }
                }
                if (!closed) return -1;
                expressionStart = false;
                continue;
            }
            if (char.IsLetter(current) || current is '_' or '$')
            {
                var start = index;
                while (index + 1 < limit && (char.IsLetterOrDigit(text[index + 1]) || text[index + 1] is '_' or '$')) index++;
                expressionStart = text[start..(index + 1)] is "return" or "throw" or "case" or "typeof" or "void" or "delete" or "yield" or "await";
                continue;
            }
            if (char.IsWhiteSpace(current)) continue;
            // A slash after a postfix increment/decrement is division.
            if (current is '+' or '-' && index + 1 < limit && text[index + 1] == current) { index++; continue; }
            if (current == '{') { depth++; expressionStart = true; }
            else if (current == '}') { if (--depth == 0) return index; expressionStart = false; }
            else expressionStart = current is '=' or '(' or '[' or ',' or ':' or ';' or '!' or '?' or '&' or '|' or '+' or '-' or '*' or '/' or '%' or '>' or '<';
        }
        return -1;
    }

    private static string? ClassifyClientMutation(string method, string statement) => method.ToLowerInvariant() switch
    {
        "show" => "show",
        "hide" => "hide",
        "addclass" => "class-add",
        "removeclass" => "class-remove",
        "text" => "text-set",
        "attr" when Regex.IsMatch(statement, "\\.attr\\s*\\(\\s*['\"]value['\"]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) => "value-set",
        "attr" when Regex.IsMatch(statement, "\\.attr\\s*\\(\\s*['\"]disabled['\"]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) => "disabled-attribute-set",
        "prop" when Regex.IsMatch(statement, "\\.prop\\s*\\(\\s*['\"]disabled['\"]\\s*,\\s*true", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) => "disable",
        "prop" when Regex.IsMatch(statement, "\\.prop\\s*\\(\\s*['\"]disabled['\"]\\s*,\\s*false", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) => "enable",
        _ => null
    };

    private static ExpressionSyntax? ClientScriptPayloadExpression(InvocationExpressionSyntax invocation, string methodName)
    {
        var arguments = invocation.ArgumentList.Arguments;
        var signatures = SupportedClientScriptSignatures(invocation, methodName, arguments.Count);
        foreach (var signature in signatures)
        {
            var assignedParameters = new HashSet<string>(StringComparer.Ordinal);
            var valid = true;
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var parameterName = argument.NameColon?.Name.Identifier.ValueText ?? signature[index];
                if (!signature.Contains(parameterName, StringComparer.Ordinal)
                    || !assignedParameters.Add(parameterName))
                {
                    valid = false;
                    break;
                }
            }

            if (!valid)
            {
                continue;
            }

            var payloadParameterName = methodName switch
            {
                "RegisterStartupScript" or "RegisterClientScriptBlock" or "RegisterOnSubmitStatement" => "script",
                "RegisterClientScriptInclude" => "url",
                "RegisterHiddenField" => "initialValue",
                _ => null
            };
            if (payloadParameterName is null)
            {
                return null;
            }

            var namedPayload = arguments.SingleOrDefault(argument =>
                argument.NameColon?.Name.Identifier.ValueText.Equals(payloadParameterName, StringComparison.Ordinal) == true);
            if (namedPayload is not null)
            {
                return namedPayload.Expression;
            }

            var payloadIndex = Array.IndexOf(signature, payloadParameterName);
            if (payloadIndex >= 0 && arguments[payloadIndex].NameColon is null)
            {
                return arguments[payloadIndex].Expression;
            }
        }

        return null;
    }

    private static IReadOnlyList<string[]> SupportedClientScriptSignatures(
        InvocationExpressionSyntax invocation,
        string methodName,
        int argumentCount)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return [];
        }

        var receiver = memberAccess.Expression.ToString();
        var isScriptManager = receiver.Equals("ScriptManager", StringComparison.Ordinal);
        var isLegacyPage = receiver is "Page" or "this.Page";

        if (isScriptManager)
        {
            return (methodName, argumentCount) switch
            {
                ("RegisterStartupScript" or "RegisterClientScriptBlock", 5) =>
                    [["control", "type", "key", "script", "addScriptTags"], ["page", "type", "key", "script", "addScriptTags"]],
                ("RegisterClientScriptInclude", 4) =>
                    [["control", "type", "key", "url"], ["page", "type", "key", "url"]],
                ("RegisterOnSubmitStatement", 4) =>
                    [["control", "type", "key", "script"], ["page", "type", "key", "script"]],
                ("RegisterHiddenField", 3) =>
                    [["control", "hiddenFieldName", "initialValue"], ["page", "hiddenFieldName", "initialValue"]],
                _ => []
            };
        }

        if (isLegacyPage)
        {
            return (methodName, argumentCount) switch
            {
                ("RegisterStartupScript" or "RegisterClientScriptBlock" or "RegisterOnSubmitStatement", 2) => [["key", "script"]],
                ("RegisterHiddenField", 2) => [["hiddenFieldName", "initialValue"]],
                _ => []
            };
        }

        return (methodName, argumentCount) switch
        {
            ("RegisterStartupScript" or "RegisterClientScriptBlock", 3) => [["type", "key", "script"]],
            ("RegisterStartupScript" or "RegisterClientScriptBlock", 4) => [["type", "key", "script", "addScriptTags"]],
            ("RegisterClientScriptInclude", 2) => [["key", "url"]],
            ("RegisterClientScriptInclude", 3) => [["type", "key", "url"]],
            ("RegisterOnSubmitStatement", 3) => [["type", "key", "script"]],
            ("RegisterHiddenField", 2) => [["hiddenFieldName", "initialValue"]],
            _ => []
        };
    }

    private static bool HasSupportedClientScriptReceiver(InvocationExpressionSyntax invocation, MethodDeclarationSyntax method)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        var receiver = memberAccess.Expression.ToString();
        var shadowableReceiver = receiver switch
        {
            "ClientScript" or "this.ClientScript" => "ClientScript",
            "ScriptManager" => "ScriptManager",
            "Page" or "this.Page" or "Page.ClientScript" => "Page",
            _ => null
        };
        if (shadowableReceiver is not null
            && (HasLocalNameShadow(method, shadowableReceiver)
                || HasContainingMemberShadow(method, shadowableReceiver)
                || HasFileScopedTypeShadow(method, shadowableReceiver)))
        {
            return false;
        }

        return receiver.Equals("ClientScript", StringComparison.Ordinal)
            || receiver.Equals("ScriptManager", StringComparison.Ordinal)
            || receiver.Equals("Page", StringComparison.Ordinal)
            || receiver.Equals("this.Page", StringComparison.Ordinal)
            || receiver.Equals("this.ClientScript", StringComparison.Ordinal)
            || receiver.Equals("base.ClientScript", StringComparison.Ordinal)
            || receiver.Equals("Page.ClientScript", StringComparison.Ordinal);
    }

    private static bool HasLocalNameShadow(MethodDeclarationSyntax method, string name) =>
        method.ParameterList.Parameters.Any(parameter => parameter.Identifier.ValueText == name)
        || method.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Any(variable => variable.Identifier.ValueText == name)
        || method.DescendantNodes().OfType<LocalFunctionStatementSyntax>()
            .Any(local => local.Identifier.ValueText == name);

    private static bool HasContainingMemberShadow(MethodDeclarationSyntax method, string name)
    {
        var containingType = method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        return containingType?.Members.Any(member => member switch
        {
            FieldDeclarationSyntax field => field.Declaration.Variables.Any(variable => variable.Identifier.ValueText == name),
            EventFieldDeclarationSyntax eventField => eventField.Declaration.Variables.Any(variable => variable.Identifier.ValueText == name),
            PropertyDeclarationSyntax property => property.Identifier.ValueText == name,
            EventDeclarationSyntax @event => @event.Identifier.ValueText == name,
            _ => false
        }) == true;
    }

    private static bool HasFileScopedTypeShadow(MethodDeclarationSyntax method, string name)
    {
        var root = method.SyntaxTree.GetCompilationUnitRoot();
        return root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(usingDirective =>
                usingDirective.Alias?.Name.Identifier.ValueText.Equals(name, StringComparison.Ordinal) == true)
            || root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
                .Any(declaration => declaration.Identifier.ValueText.Equals(name, StringComparison.Ordinal))
            || root.DescendantNodes().OfType<DelegateDeclarationSyntax>()
                .Any(declaration => declaration.Identifier.ValueText.Equals(name, StringComparison.Ordinal));
    }

    private static CodeFact? FindControlFact(
        IReadOnlyDictionary<string, CodeFact[]> controlFactsByIdentity,
        string identity,
        WebFormsControl control)
    {
        var candidates = controlFactsByIdentity.GetValueOrDefault(identity) ?? [];
        var exact = candidates
            .Where(fact => fact.Evidence.StartLine == control.Line
                && fact.Evidence.SnippetHash == control.SnippetHash)
            .ToArray();
        return exact.Length == 1 ? exact[0] : null;
    }

    private static string ResolveHandlerIdentity(
        WebFormsPage page,
        WebFormsBinding binding,
        WebFormsContext context,
        WebFormsEvidenceIndex evidenceIndex)
    {
        var candidates = CandidateMethods(page, binding.HandlerName, context, evidenceIndex).ToArray();
        if (candidates.Length != 1)
        {
            return StructuralHandlerIdentity(page, binding.HandlerName);
        }

        var method = candidates[0];
        return SemanticHandlerSymbolId(FindSemanticHandlerEvidence(method, evidenceIndex.FactsForFile(method.FilePath), FindLinkedProjectPaths(page, evidenceIndex)))
            ?? StructuralHandlerIdentity(page, method.MethodName, method.FilePath, method.Line);
    }

    private static CodeFact CreateEventBindingFact(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsBinding binding,
        CodeFact? designerFact,
        string handlerIdentity)
    {
        var surfaceIdentity = SurfaceIdentity(page.FilePath);
        var control = page.Controls.FirstOrDefault(candidate =>
            IdentifierEquals(candidate.ControlId, binding.ControlId, IsVisualBasicPath(binding.FilePath))
            && candidate.ControlType.Equals(binding.ControlType, StringComparison.Ordinal)
            && candidate.Line == binding.ControlLine);
        var sourceIdentity = control is null
            ? surfaceIdentity
            : ControlIdentity(surfaceIdentity, control);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["bindingKind"] = binding.BindingKind.ToString(),
            ["coverageLabel"] = binding.BindingKind == WebFormsBindingKind.MarkupEventCandidate
                ? "bounded-static-webforms-event-candidate"
                : "bounded-static-webforms-event",
            ["controlId"] = binding.ControlId,
            ["controlType"] = binding.ControlType,
            ["eventSourceIdentity"] = sourceIdentity,
            ["eventName"] = binding.EventName,
            ["handlerName"] = binding.HandlerName,
            ["handlerSymbolId"] = handlerIdentity,
            ["pageTypeName"] = page.PageTypeName,
            ["surfaceIdentity"] = surfaceIdentity,
            ["ruleLimitations"] = "Static WebForms event bindings do not prove that an event fires, a postback occurs, validation succeeds, or a handler executes at runtime."
        };
        if (control is not null)
        {
            properties["controlIdentity"] = sourceIdentity;
        }
        AddOptional(properties, "designerFactId", designerFact?.FactId);
        if (binding.SyntaxSpanStart is not null)
        {
            properties["syntaxSpanStart"] = binding.SyntaxSpanStart.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(binding.WiringKind))
        {
            properties["wiringKind"] = binding.WiringKind;
        }

        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsEventBindingDeclared,
            RuleIds.LegacyWebFormsEventBinding,
            binding.BindingKind == WebFormsBindingKind.MarkupAttribute ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier3SyntaxOrTextual,
            new EvidenceSpan(binding.FilePath, binding.Line, binding.Line, binding.SnippetHash, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: sourceIdentity,
            targetSymbol: handlerIdentity,
            contractElement: binding.HandlerName,
            properties: properties);
    }

    private static CodeFact CreateDesignerFact(ScanManifest manifest, WebFormsDesignerField field)
    {
        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsDesignerControlDeclared,
            RuleIds.LegacyWebFormsDesignerControl,
            EvidenceTiers.Tier3SyntaxOrTextual,
            new EvidenceSpan(field.FilePath, field.Line, field.EndLine, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: field.PageTypeName,
            targetSymbol: field.FieldName,
            contractElement: field.FieldName,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "bounded-static-webforms-designer",
                ["controlType"] = field.ControlType,
                ["fieldName"] = field.FieldName,
                ["pageTypeName"] = field.PageTypeName,
                ["ruleLimitations"] = "Designer fields can be generated, missing, or stale and are supporting evidence only."
            });
    }

    private static CodeFact CreateHandlerFact(
        ScanManifest manifest,
        WebFormsPage page,
        WebFormsBinding binding,
        CodeFact bindingFact,
        WebFormsMethod method,
        WebFormsEvidenceIndex evidenceIndex,
        bool isAutoWireup,
        bool hasExplicitSubscription = false)
    {
        var semanticEvidence = FindSemanticHandlerEvidence(
            method,
            evidenceIndex.FactsForFile(method.FilePath),
            FindLinkedProjectPaths(page, evidenceIndex));
        var tier = semanticEvidence is not null
            ? EvidenceTiers.Tier1Semantic
            : method.HasCommonEventSignature && PageTypeMatches(page.PageTypeName, method.PageTypeName, IsVisualBasicMethod(method))
                ? EvidenceTiers.Tier2Structural
                : EvidenceTiers.Tier3SyntaxOrTextual;
        var handlerSymbol = SemanticHandlerSymbol(semanticEvidence)
            ?? (IsVisualBasicMethod(method)
                ? StructuralHandlerCallSymbol(method)
                : $"{method.PageTypeName}.{method.MethodName}");
        var handlerSymbolId = SemanticHandlerSymbolId(semanticEvidence)
            ?? StructuralHandlerIdentity(page, method.MethodName, method.FilePath, method.Line);
        var eventSourceIdentity = bindingFact.SourceSymbol ?? SurfaceIdentity(page.FilePath);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["bindingFactId"] = bindingFact.FactId,
            ["coverageLabel"] = binding.BindingKind == WebFormsBindingKind.MarkupEventCandidate
                ? "reduced-static-webforms-event-candidate-handler"
                : tier == EvidenceTiers.Tier1Semantic ? "bounded-static-webforms-handler" : "reduced-static-webforms-handler",
            ["controlId"] = binding.ControlId,
            ["eventName"] = binding.EventName,
            ["eventSourceIdentity"] = eventSourceIdentity,
            ["handlerName"] = binding.HandlerName,
            ["handlerSymbol"] = handlerSymbol,
            ["handlerSymbolId"] = handlerSymbolId,
            ["linkedCodePath"] = method.FilePath,
            ["markupFile"] = page.FilePath,
            ["pageTypeName"] = page.PageTypeName,
            ["resolutionKind"] = semanticEvidence is not null ? "SemanticSourceSymbol" : tier == EvidenceTiers.Tier2Structural ? "StructuralLinkedPartialMethod" : "SyntaxLinkedMethod",
            ["ruleLimitations"] = binding.BindingKind == WebFormsBindingKind.MarkupEventCandidate
                ? "The linked method is statically resolved, but the unfamiliar On-prefixed server attribute remains an event candidate; this does not prove framework event semantics, binding, or runtime execution."
                : "Handler resolution is static evidence and does not prove runtime event execution.",
            ["sourceSymbolId"] = handlerSymbolId,
            ["supportingFactIds"] = bindingFact.FactId,
            ["surfaceIdentity"] = SurfaceIdentity(page.FilePath)
        };
        AddOptional(properties, "controlIdentity", bindingFact.Properties.GetValueOrDefault("controlIdentity"));
        if (isAutoWireup)
        {
            properties["autoEventWireup"] = "True";
        }

        if (hasExplicitSubscription)
        {
            properties["explicitEventSubscription"] = "True";
        }

        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsHandlerResolved,
            RuleIds.LegacyWebFormsHandlerResolution,
            tier,
            new EvidenceSpan(method.FilePath, method.Line, method.EndLine, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: eventSourceIdentity,
            targetSymbol: handlerSymbolId,
            contractElement: binding.HandlerName,
            properties: properties);
    }

    private static CodeFact CreateFlowFact(
        ScanManifest manifest,
        CodeFact resolution,
        WebFormsDirectEvidenceIndex directEvidenceIndex,
        IReadOnlyList<CodeFact> serviceMappings)
    {
        var handlerName = resolution.Properties.GetValueOrDefault("handlerName") ?? resolution.ContractElement ?? string.Empty;
        var handlerSymbol = resolution.Properties.GetValueOrDefault("handlerSymbol") ?? resolution.TargetSymbol ?? handlerName;
        var directFacts = directEvidenceIndex.Candidates(resolution.Evidence.FilePath, handlerName, handlerSymbol)
            .Where(fact => IsDirectHandlerEvidence(fact, resolution))
            .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var terminals = directFacts
            .Where(IsTerminalSurfaceFact)
            .Concat(ServiceMappingsForCalls(serviceMappings, directFacts))
            .DistinctBy(fact => fact.FactId)
            .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var supportingFacts = directFacts
            .Concat(terminals)
            .Append(resolution)
            .DistinctBy(fact => fact.FactId)
            .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var hasReducedCoverage = manifest.BuildStatus != "Succeeded";
        var classification = terminals.Length > 0
            ? resolution.EvidenceTier == EvidenceTiers.Tier1Semantic && terminals.Any(fact => fact.EvidenceTier == EvidenceTiers.Tier1Semantic)
                ? "StrongStaticEventFlow"
                : resolution.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                    ? "NeedsReviewEventFlow"
                    : "ProbableStaticEventFlow"
            : hasReducedCoverage ? "UnknownAnalysisGap" : "NoBackendEvidence";
        var terminal = terminals.FirstOrDefault();
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["controlId"] = resolution.Properties.GetValueOrDefault("controlId") ?? string.Empty,
            ["coverage"] = hasReducedCoverage ? "Reduced" : "Full",
            ["coverageLabel"] = hasReducedCoverage ? "reduced-static-webforms-flow" : "bounded-static-webforms-flow",
            ["eventName"] = resolution.Properties.GetValueOrDefault("eventName") ?? string.Empty,
            ["evidenceTiers"] = string.Join(",", supportingFacts.Select(fact => fact.EvidenceTier).Append(resolution.EvidenceTier).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal)),
            ["flowClassification"] = classification,
            ["handlerName"] = handlerName,
            ["handlerSymbolId"] = resolution.Properties.GetValueOrDefault("handlerSymbolId") ?? string.Empty,
            ["markupFile"] = resolution.Properties.GetValueOrDefault("markupFile") ?? string.Empty,
            ["pageTypeName"] = resolution.Properties.GetValueOrDefault("pageTypeName") ?? resolution.SourceSymbol ?? string.Empty,
            ["ruleIds"] = string.Join(",", supportingFacts.Select(fact => fact.RuleId).Append(RuleIds.LegacyWebFormsEventFlow).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal)),
            ["ruleLimitations"] = "Direct support is bounded to the handler file/span; semantic support requires canonical source identity. Syntax name/span support does not prove assembly identity or distinguish overlapping same-line declarations. Event-flow projection does not prove runtime execution, branch feasibility, dynamic dispatch, event bubbling, generated-code freshness, service reachability, or SQL execution.",
            ["sourceSymbolId"] = resolution.Properties.GetValueOrDefault("sourceSymbolId") ?? string.Empty,
            ["supportingEdgeIds"] = string.Join(",", directFacts.Where(fact => fact.FactType == FactTypes.CallEdge).Select(fact => fact.FactId).OrderBy(value => value, StringComparer.Ordinal)),
            ["supportingFactIds"] = string.Join(",", supportingFacts.Select(fact => fact.FactId).OrderBy(value => value, StringComparer.Ordinal)),
            ["terminalSurfaceKind"] = terminal is null ? string.Empty : TerminalSurfaceKind(terminal),
            ["terminalSurfaceNameHash"] = terminal is null ? string.Empty : FactFactory.Hash(DisplayTerminalName(terminal), 32)
        };

        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsEventFlowProjected,
            RuleIds.LegacyWebFormsEventFlow,
            WeakestTier(supportingFacts.Select(fact => fact.EvidenceTier).Append(resolution.EvidenceTier)),
            resolution.Evidence,
            sourceSymbol: handlerSymbol,
            targetSymbol: terminal?.TargetSymbol,
            contractElement: handlerName,
            properties: properties);
    }

    private static CodeFact? CreateLogicSignalFact(
        ScanManifest manifest,
        CodeFact resolution,
        WebFormsContext context,
        WebFormsDirectEvidenceIndex directEvidenceIndex,
        IReadOnlyList<CodeFact> serviceMappings)
    {
        var handlerName = resolution.Properties.GetValueOrDefault("handlerName") ?? resolution.ContractElement ?? string.Empty;
        var methodPath = resolution.Evidence.FilePath;
        var method = context.CodeFiles.FirstOrDefault(file => file.FilePath.Equals(methodPath, StringComparison.Ordinal))?.Methods.FirstOrDefault(method => IdentifierEquals(method.MethodName, handlerName, IsVisualBasicMethod(method))
            && method.Line == resolution.Evidence.StartLine && method.EndLine == resolution.Evidence.EndLine);
        if (method is null)
        {
            return null;
        }

        var directFacts = directEvidenceIndex.Candidates(resolution.Evidence.FilePath, handlerName, resolution.TargetSymbol ?? handlerName)
            .Where(fact => IsDirectHandlerEvidence(fact, resolution))
            .ToArray();
        var hasBackend = directFacts.Any(IsTerminalSurfaceFact) || ServiceMappingsForCalls(serviceMappings, directFacts).Any();
        var hasLogic = hasBackend;
        var hasUiOnly = false;
        if (method.Declaration is MethodDeclarationSyntax csharpMethod)
        {
            hasLogic = hasLogic
                || csharpMethod.DescendantNodes().Any(node => node is IfStatementSyntax or SwitchStatementSyntax or ConditionalExpressionSyntax)
                || csharpMethod.DescendantNodes().OfType<BinaryExpressionSyntax>().Any(binary => binary.IsKind(SyntaxKind.MultiplyExpression) || binary.IsKind(SyntaxKind.DivideExpression) || binary.IsKind(SyntaxKind.ModuloExpression))
                || csharpMethod.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(creation => !LooksLikeUiType(creation.Type.ToString()));
            hasUiOnly = csharpMethod.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(IsUiAssignment)
                || csharpMethod.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation => InvocationName(invocation).Equals("DataBind", StringComparison.Ordinal));
        }
        else
        {
            hasLogic = hasLogic || method.Declaration.DescendantNodes().Any(node => node is VBSyntax.IfStatementSyntax or VBSyntax.SelectBlockSyntax);
            hasUiOnly = method.Declaration.DescendantNodes().OfType<VBSyntax.AssignmentStatementSyntax>().Any(assignment =>
                    assignment.Left is VBSyntax.MemberAccessExpressionSyntax member && UiMemberNames.Any(name => name.Equals(member.Name.Identifier.ValueText, StringComparison.OrdinalIgnoreCase)))
                || method.Declaration.DescendantNodes().OfType<VBSyntax.InvocationExpressionSyntax>().Any(invocation =>
                    invocation.Expression is VBSyntax.IdentifierNameSyntax identifier && identifier.Identifier.ValueText.Equals("DataBind", StringComparison.OrdinalIgnoreCase)
                    || invocation.Expression is VBSyntax.MemberAccessExpressionSyntax member && member.Name.Identifier.ValueText.Equals("DataBind", StringComparison.OrdinalIgnoreCase));
        }
        if (!hasLogic && !hasUiOnly)
        {
            return null;
        }

        var signalKind = hasLogic ? "StaticLogicSignal" : "UiBoilerplateSignal";
        return FactFactory.Create(
            manifest,
            FactTypes.WebFormsLogicSignalDetected,
            RuleIds.LegacyWebFormsLogicSignal,
            EvidenceTiers.Tier3SyntaxOrTextual,
            new EvidenceSpan(method.FilePath, method.Line, method.EndLine, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: resolution.TargetSymbol,
            targetSymbol: signalKind,
            contractElement: handlerName,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "bounded-static-webforms-logic-signal",
                ["handlerName"] = handlerName,
                ["pageTypeName"] = resolution.Properties.GetValueOrDefault("pageTypeName") ?? string.Empty,
                ["signalKind"] = signalKind,
                ["staticLogicSignal"] = hasLogic.ToString(),
                ["uiBoilerplateSignal"] = hasUiOnly.ToString(),
                ["ruleLimitations"] = "Logic signals are deterministic static heuristics, not proof of business logic or code quality."
            });
    }

    private static IReadOnlyList<CodeFact> CreateServerBehaviorFacts(
        ScanManifest manifest,
        IReadOnlyList<CodeFact> resolutions,
        WebFormsContext context)
    {
        var resolution = resolutions.OrderBy(fact => fact.FactId, StringComparer.Ordinal).First();
        var handlerName = resolution.Properties.GetValueOrDefault("handlerName") ?? resolution.ContractElement ?? string.Empty;
        var markupFile = resolution.Properties.GetValueOrDefault("markupFile") ?? string.Empty;
        var page = context.Pages.FirstOrDefault(candidate => candidate.FilePath.Equals(markupFile, StringComparison.Ordinal));
        var method = context.CodeFiles.FirstOrDefault(file => file.FilePath.Equals(resolution.Evidence.FilePath, StringComparison.Ordinal))?.Methods
            .FirstOrDefault(candidate => IdentifierEquals(candidate.MethodName, handlerName, IsVisualBasicMethod(candidate))
                && candidate.Line == resolution.Evidence.StartLine && candidate.EndLine == resolution.Evidence.EndLine);
        if (page is null || method?.Declaration is not VBSyntax.MethodBlockBaseSyntax visualBasicMethod)
        {
            return [];
        }

        var facts = new List<CodeFact>();
        var surfaceIdentity = SurfaceIdentity(page.FilePath);
        var supportingFactIds = string.Join(",", resolutions.Select(fact => fact.FactId).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal));
        foreach (var invocation in visualBasicMethod.DescendantNodes().OfType<VBSyntax.InvocationExpressionSyntax>())
        {
            var invocationName = invocation.Expression switch
            {
                VBSyntax.IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                VBSyntax.MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                _ => string.Empty
            };
            if (invocationName.Equals("Redirect", StringComparison.OrdinalIgnoreCase)
                && invocation.Expression is VBSyntax.MemberAccessExpressionSyntax redirectMember
                && redirectMember.Expression.ToString().EndsWith("Response", StringComparison.OrdinalIgnoreCase))
            {
                var arguments = invocation.ArgumentList?.Arguments.OfType<VBSyntax.SimpleArgumentSyntax>().ToArray() ?? [];
                var targetExpression = arguments.FirstOrDefault()?.Expression;
                var literalTarget = targetExpression is VBSyntax.LiteralExpressionSyntax literal && literal.IsKind(VB.SyntaxKind.StringLiteralExpression)
                    ? literal.Token.ValueText
                    : null;
                var properties = ServerBehaviorProperties(surfaceIdentity, page, handlerName, supportingFactIds, "navigation");
                properties["navigationKind"] = "response-redirect";
                properties["targetResolution"] = literalTarget is null ? "dynamic-or-unsupported" : "static-string-literal";
                if (targetExpression is not null)
                {
                    properties["targetExpressionHash"] = FactFactory.Hash(targetExpression.ToString(), 32);
                }
                if (literalTarget is not null)
                {
                    properties["targetValueHash"] = FactFactory.Hash(literalTarget, 32);
                    properties["targetValueLength"] = literalTarget.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                properties["endResponse"] = arguments.Length > 1 && arguments[1].Expression.IsKind(VB.SyntaxKind.FalseLiteralExpression)
                    ? "false"
                    : arguments.Length > 1 && arguments[1].Expression.IsKind(VB.SyntaxKind.TrueLiteralExpression) ? "true" : "unknown";
                facts.Add(CreateServerBehaviorFact(manifest, FactTypes.WebFormsServerNavigationCandidate, invocation, method.FilePath, surfaceIdentity, handlerName, properties));
            }
            else if (invocationName.Equals("CompleteRequest", StringComparison.OrdinalIgnoreCase)
                && invocation.Expression is VBSyntax.MemberAccessExpressionSyntax completeRequestMember
                && completeRequestMember.Expression.ToString().EndsWith("ApplicationInstance", StringComparison.OrdinalIgnoreCase))
            {
                var properties = ServerBehaviorProperties(surfaceIdentity, page, handlerName, supportingFactIds, "request-lifecycle");
                properties["lifecycleOperation"] = "complete-request";
                facts.Add(CreateServerBehaviorFact(manifest, FactTypes.WebFormsRequestLifecycleCandidate, invocation, method.FilePath, surfaceIdentity, handlerName, properties));
            }
        }

        foreach (var assignment in visualBasicMethod.DescendantNodes().OfType<VBSyntax.AssignmentStatementSyntax>())
        {
            if (assignment.Left is not VBSyntax.MemberAccessExpressionSyntax member
                || !ServerControlStateMemberNames.Contains(member.Name.Identifier.ValueText))
            {
                continue;
            }
            var receiver = VisualBasicReceiverName(member.Expression);
            var controls = page.Controls.Where(control => control.ControlId.Equals(receiver, StringComparison.OrdinalIgnoreCase)).ToArray();
            var targetResolution = controls.Length == 1 ? "same-surface-control" : controls.Length == 0 ? "unresolved" : "ambiguous";
            var targetIdentity = controls.Length == 1 ? ControlIdentity(surfaceIdentity, controls[0]) : null;
            var properties = ServerBehaviorProperties(surfaceIdentity, page, handlerName, supportingFactIds, "control-state-mutation");
            properties["controlId"] = SafeIdentifier(receiver) ?? "unresolved";
            properties["stateMember"] = member.Name.Identifier.ValueText.ToLowerInvariant();
            properties["targetResolution"] = targetResolution;
            properties["valueExpressionHash"] = FactFactory.Hash(assignment.Right.ToString(), 32);
            AddVisualBasicBranchContext(properties, assignment);
            facts.Add(CreateServerBehaviorFact(manifest, FactTypes.WebFormsServerControlStateMutationCandidate, assignment, method.FilePath, surfaceIdentity, targetIdentity ?? handlerName, properties));
        }
        return facts;
    }

    private static SortedDictionary<string, string> ServerBehaviorProperties(
        string surfaceIdentity,
        WebFormsPage page,
        string handlerName,
        string supportingFactIds,
        string behaviorKind) => new(StringComparer.Ordinal)
    {
        ["behaviorKind"] = behaviorKind,
        ["coverageLabel"] = "reduced-static-webforms-server-behavior",
        ["handlerName"] = handlerName,
        ["markupFile"] = page.FilePath,
        ["pageTypeName"] = page.PageTypeName,
        ["ruleLimitations"] = "Projectless VB server behavior is syntax evidence only and does not prove framework receiver identity, branch feasibility, event execution, navigation, request termination, rendered control state, or runtime ordering.",
        ["supportingFactIds"] = supportingFactIds,
        ["surfaceIdentity"] = surfaceIdentity
    };

    private static CodeFact CreateServerBehaviorFact(
        ScanManifest manifest,
        string factType,
        SyntaxNode node,
        string filePath,
        string sourceSymbol,
        string targetSymbol,
        SortedDictionary<string, string> properties)
    {
        var span = node.SyntaxTree.GetLineSpan(node.Span);
        return FactFactory.Create(
            manifest,
            factType,
            RuleIds.LegacyWebFormsServerBehavior,
            EvidenceTiers.Tier3SyntaxOrTextual,
            new EvidenceSpan(filePath, span.StartLinePosition.Line + 1, Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1), FactFactory.Hash(node.ToString(), 32), "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            sourceSymbol: sourceSymbol,
            targetSymbol: targetSymbol,
            contractElement: properties.GetValueOrDefault("stateMember") ?? properties.GetValueOrDefault("navigationKind") ?? properties.GetValueOrDefault("lifecycleOperation"),
            properties: properties);
    }

    private static void AddVisualBasicBranchContext(SortedDictionary<string, string> properties, SyntaxNode node)
    {
        var elseIf = node.Ancestors().OfType<VBSyntax.ElseIfBlockSyntax>().FirstOrDefault();
        if (elseIf is not null)
        {
            properties["branchContext"] = "else-if";
            properties["conditionHash"] = FactFactory.Hash(elseIf.ElseIfStatement.Condition.ToString(), 32);
            return;
        }
        if (node.Ancestors().OfType<VBSyntax.ElseBlockSyntax>().Any())
        {
            properties["branchContext"] = "else";
            return;
        }
        var multiLineIf = node.Ancestors().OfType<VBSyntax.MultiLineIfBlockSyntax>().FirstOrDefault();
        if (multiLineIf is not null)
        {
            properties["branchContext"] = "if";
            properties["conditionHash"] = FactFactory.Hash(multiLineIf.IfStatement.Condition.ToString(), 32);
            return;
        }
        var singleLineIf = node.Ancestors().OfType<VBSyntax.SingleLineIfStatementSyntax>().FirstOrDefault();
        if (singleLineIf is not null)
        {
            properties["branchContext"] = "single-line-if";
            properties["conditionHash"] = FactFactory.Hash(singleLineIf.Condition.ToString(), 32);
            return;
        }
        properties["branchContext"] = "unconditional";
    }

    private static bool IsDirectHandlerEvidence(CodeFact fact, CodeFact resolution)
    {
        if (fact.FactType is FactTypes.WebFormsHandlerResolved or FactTypes.WebFormsEventBindingDeclared)
        {
            return false;
        }

        // A member name is only an index hint, never proof of handler ownership.
        var handlerName = resolution.Properties.GetValueOrDefault("handlerName") ?? resolution.ContractElement ?? string.Empty;
        var handlerSymbol = resolution.Properties.GetValueOrDefault("handlerSymbol") ?? string.Empty;
        var comparison = IdentifierComparison(IsVisualBasicPath(resolution.Evidence.FilePath));
        var sameFile = fact.Evidence.FilePath.Equals(resolution.Evidence.FilePath, StringComparison.Ordinal);
        if (!sameFile || fact.Evidence.StartLine < resolution.Evidence.StartLine
            || fact.Evidence.EndLine > resolution.Evidence.EndLine)
        {
            return false;
        }

        var sourceId = fact.Properties.GetValueOrDefault("sourceSymbolId");
        if (fact.EvidenceTier == EvidenceTiers.Tier1Semantic)
        {
            return resolution.EvidenceTier == EvidenceTiers.Tier1Semantic
                && !string.IsNullOrWhiteSpace(sourceId)
                && sourceId.Equals(resolution.Properties.GetValueOrDefault("handlerSymbolId"), StringComparison.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(fact.SourceSymbol))
        {
            if (fact.SourceSymbol.Equals(handlerSymbol, comparison)
                || fact.SourceSymbol.Equals(handlerName, comparison)
                || IsVisualBasicPath(resolution.Evidence.FilePath)
                    && VisualBasicSyntaxHandlerIdentityEquals(fact.SourceSymbol, handlerSymbol, handlerName))
            {
                return true;
            }
        }

        if (fact.Properties.GetValueOrDefault("callerSymbol")?.Equals(handlerSymbol, comparison) ?? false)
        {
            return true;
        }

        var callerName = fact.Properties.GetValueOrDefault("callerName");
        return sameFile
            && ((callerName?.Equals(handlerName, comparison) ?? false)
                || IsVisualBasicPath(resolution.Evidence.FilePath)
                    && VisualBasicSyntaxHandlerIdentityEquals(callerName, handlerSymbol, handlerName)
                || (fact.Properties.GetValueOrDefault("containingMember")?.Equals(handlerName, comparison) ?? false)
                || (fact.Properties.GetValueOrDefault("containingMethod")?.Equals(handlerName, comparison) ?? false));
    }

    private static bool VisualBasicSyntaxHandlerIdentityEquals(string? candidate, string handlerSymbol, string handlerName)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        if (candidate.Equals(handlerSymbol, StringComparison.OrdinalIgnoreCase)
            || candidate.Equals(handlerName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalized = RemoveVisualBasicParameterCountSuffix(candidate);
        var handlerHasSignature = handlerSymbol.IndexOf('(', StringComparison.Ordinal) > 0;
        return !handlerHasSignature
            && VisualBasicMemberIdentityHead(normalized).Equals(
                VisualBasicMemberIdentityHead(handlerSymbol),
                StringComparison.OrdinalIgnoreCase);
    }

    private static string VisualBasicMemberIdentityHead(string value)
    {
        var normalized = RemoveVisualBasicParameterCountSuffix(value);
        var signatureStart = normalized.IndexOf('(', StringComparison.Ordinal);
        return signatureStart > 0 ? normalized[..signatureStart] : normalized;
    }

    private static string RemoveVisualBasicParameterCountSuffix(string value)
    {
        var separator = value.LastIndexOf('/');
        return separator > 0
            && separator + 1 < value.Length
            && value.AsSpan(separator + 1).IndexOfAnyExceptInRange('0', '9') < 0
                ? value[..separator]
                : value;
    }

    private static bool IsTerminalSurfaceFact(CodeFact fact)
    {
        return fact.FactType is FactTypes.WcfServiceReferenceMapping
            or FactTypes.AsmxServiceReferenceMapping
            or FactTypes.DatabaseOperationCandidate
            or FactTypes.SqlTextUsed
            or FactTypes.QueryPatternDetected
            or FactTypes.SqlCommandDetected
            or FactTypes.DapperCallDetected
            or FactTypes.HttpCallDetected
            or FactTypes.DependencyResolved
            or FactTypes.DependencyRegistered
            or FactTypes.ConfigBinding;
    }

    private static bool HasExplicitEventSubscription(WebFormsPage page, string handlerName, string eventName, WebFormsContext context)
    {
        var eventMemberName = eventName switch
        {
            "OnLoad" => "Load",
            "OnInit" => "Init",
            _ => eventName.StartsWith("On", StringComparison.Ordinal) ? eventName[2..] : eventName
        };
        return context.CodeFiles
            .Where(file => page.LinkedCodePath is null || file.FilePath.Equals(page.LinkedCodePath, StringComparison.Ordinal))
            .SelectMany(file => file.Subscriptions)
            .Where(subscription => PageTypeMatches(page.PageTypeName, subscription.ContainingTypeName, IsVisualBasicPath(subscription.FilePath)))
            .Any(subscription => EventSubscriptionMatches(subscription, eventMemberName, handlerName));
    }

    private static bool EventSubscriptionMatches(WebFormsEventSubscription subscription, string eventMemberName, string handlerName)
    {
        if (!subscription.IsAttach || subscription.ReceiverMayBeShadowed)
        {
            return false;
        }

        var left = subscription.EventName;
        var right = subscription.HandlerName;
        var isVisualBasic = IsVisualBasicPath(subscription.FilePath);
        if (right is null || subscription.ReceiverName is not null
            && !IdentifierEquals(subscription.ReceiverName, "this", isVisualBasic)
            && !IdentifierEquals(subscription.ReceiverName, "base", isVisualBasic)
            && !IdentifierEquals(subscription.ReceiverName, "Page", isVisualBasic))
        {
            return false;
        }
        var comparison = IdentifierComparison(isVisualBasic);
        return (left.Equals(eventMemberName, comparison)
                || left.EndsWith("." + eventMemberName, comparison))
            && (right.Equals(handlerName, comparison)
                || right.EndsWith("." + handlerName, comparison));
    }

    private static bool HasRejectingVisualBasicEventGap(
        WebFormsEventSubscription subscription,
        WebFormsEvidenceIndex evidenceIndex)
    {
        return evidenceIndex.FactsForFile(subscription.FilePath).Any(fact =>
            fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.VisualBasicSemanticEventWiring
            && fact.Evidence.StartLine == subscription.Line
            && fact.Properties.GetValueOrDefault("siteHash")?.Equals(subscription.SnippetHash, StringComparison.Ordinal) == true
            && fact.Properties.GetValueOrDefault("gapKind") is "UnsupportedVisualBasicEventHandlerDelegate" or "InvalidVisualBasicHandlesBinding");
    }

    private static bool VisualBasicReceiverMatchesControl(
        WebFormsEventSubscription subscription,
        WebFormsControl control,
        WebFormsPage page,
        WebFormsContext context,
        WebFormsEvidenceIndex evidenceIndex)
    {
        var semanticBinding = evidenceIndex.FactsForFile(subscription.FilePath).FirstOrDefault(fact =>
            fact.FactType == FactTypes.VisualBasicEventBindingDeclared
            && fact.RuleId == RuleIds.VisualBasicSemanticEventWiring
            && fact.Evidence.StartLine == subscription.Line
            && fact.Evidence.SnippetHash?.Equals(subscription.SnippetHash, StringComparison.Ordinal) == true);
        var receiverTypeName = semanticBinding?.Properties.GetValueOrDefault("receiverTypeName");
        if (string.IsNullOrWhiteSpace(receiverTypeName))
        {
            return true;
        }

        var designerTypes = context.Designers
            .Where(field => field.MarkupFilePath.Equals(page.FilePath, StringComparison.Ordinal)
                && IdentifierEquals(field.FieldName, control.ControlId, true))
            .Select(field => field.ControlType)
            .Where(type => !string.IsNullOrWhiteSpace(type))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (designerTypes.Length == 1)
        {
            var receiverTypeDisplayName = semanticBinding!.Properties.GetValueOrDefault("receiverTypeDisplayName") ?? receiverTypeName;
            return VisualBasicTypeNameMatches(receiverTypeDisplayName, designerTypes[0]);
        }

        return IdentifierEquals(receiverTypeName, control.ControlType, true);
    }

    private static bool VisualBasicTypeNameMatches(string left, string right)
    {
        static string Normalize(string value) => value.StartsWith("Global.", StringComparison.OrdinalIgnoreCase)
            ? value["Global.".Length..]
            : value;
        left = Normalize(left);
        right = Normalize(right);
        return left.Equals(right, StringComparison.OrdinalIgnoreCase)
            || (!left.Contains('.', StringComparison.Ordinal)
                && left.Equals(right[(right.LastIndexOf('.') + 1)..], StringComparison.OrdinalIgnoreCase))
            || (!right.Contains('.', StringComparison.Ordinal)
                && right.Equals(left[(left.LastIndexOf('.') + 1)..], StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<CodeFact> ServiceMappingsForCalls(IReadOnlyList<CodeFact> serviceMappings, IReadOnlyList<CodeFact> directFacts)
    {
        var clientSymbols = directFacts
            .Where(fact => fact.FactType == FactTypes.CallEdge)
            .SelectMany(fact => new[]
            {
                fact.ContractElement,
                fact.TargetSymbol,
                fact.Properties.GetValueOrDefault("calleeName")
            })
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToHashSet(StringComparer.Ordinal);

        return serviceMappings.Where(fact => !string.IsNullOrWhiteSpace(fact.SourceSymbol)
            && clientSymbols.Contains(fact.SourceSymbol));
    }

    private static CodeFact? FindSemanticHandlerEvidence(
        WebFormsMethod method,
        IReadOnlyList<CodeFact> existingFacts,
        IReadOnlySet<string>? allowedProjectPaths = null)
    {
        var comparison = IdentifierComparison(IsVisualBasicMethod(method));
        return existingFacts
            .Where(fact => fact.EvidenceTier == EvidenceTiers.Tier1Semantic
                && fact.Evidence.FilePath.Equals(method.FilePath, StringComparison.Ordinal)
                && (allowedProjectPaths is null
                    || (!string.IsNullOrWhiteSpace(fact.ProjectPath) && allowedProjectPaths.Contains(fact.ProjectPath)))
                && fact.Evidence.StartLine >= method.Line
                && fact.Evidence.StartLine <= method.EndLine
                && !string.IsNullOrWhiteSpace(SemanticHandlerSymbol(fact))
                && !string.IsNullOrWhiteSpace(SemanticHandlerSymbolId(fact))
                && (SemanticHandlerSymbol(fact)!.EndsWith("." + method.MethodName, comparison)
                    || SemanticHandlerSymbol(fact)!.Contains("." + method.MethodName + "(", comparison)))
            .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static string? SemanticHandlerSymbol(CodeFact? fact) => fact is null
        ? null
        : fact.FactType == FactTypes.MethodDeclared ? fact.TargetSymbol : fact.SourceSymbol;

    private static string? SemanticHandlerSymbolId(CodeFact? fact) => fact is null
        ? null
        : fact.FactType == FactTypes.MethodDeclared
            ? fact.Properties.GetValueOrDefault("targetSymbolId")
            : fact.Properties.GetValueOrDefault("sourceSymbolId");

    private static IReadOnlySet<string> FindLinkedProjectPaths(
        WebFormsPage page,
        WebFormsEvidenceIndex evidenceIndex)
    {
        if (page.LinkedCodePath is null)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        return evidenceIndex.ProjectPathsForFile(page.LinkedCodePath);
    }

    private static CodeFact CreateGap(
        ScanManifest manifest,
        string filePath,
        int line,
        string gapKind,
        string message,
        IReadOnlyList<string>? supportingFactIds = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = "reduced-static-webforms-evidence",
            ["gapKind"] = gapKind,
            ["message"] = message,
            ["ruleLimitations"] = "WebForms gaps preserve reduced static evidence and are not proof of absence."
        };
        if (supportingFactIds is { Count: > 0 })
            properties["supportingFactIds"] = string.Join(",", supportingFactIds.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal));
        foreach (var item in metadata ?? new Dictionary<string, string>())
        {
            if (!string.IsNullOrWhiteSpace(item.Value)) properties[item.Key] = item.Value;
        }

        return FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIdForGapKind(gapKind),
            EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(filePath, line, line, null, "LegacyWebFormsExtractor", ScannerVersions.LegacyWebFormsExtractor),
            properties: properties);
    }

    private static string RuleIdForGapKind(string gapKind)
    {
        return gapKind switch
        {
            "IncompleteWebFormsSortableAnalysis" => RuleIds.LegacyWebFormsInlineClientBehavior,
            "MalformedWebFormsDirective" or "UnreadableWebFormsMarkup" or "UnresolvedWebFormsPageType"
                or "MissingWebFormsCodeBehind" or "UnsupportedWebFormsTitle" => RuleIds.LegacyWebFormsInventory,
            "UnsupportedWebFormsMasterPageReference" or "MissingWebFormsMasterPage" or "UnsupportedWebFormsMasterPageTarget"
                or "UnsupportedWebFormsUserControlRegistration" or "MissingWebFormsUserControl"
                or "UnresolvedWebFormsContentPlaceholder" or "UnresolvedWebFormsContentMaster"
                or "UnresolvedWebFormsControlRegistration" or "AmbiguousWebFormsUserControlRegistration"
                or "UnresolvedWebFormsAssemblyControlRegistration" or "AmbiguousWebFormsAssemblyControlRegistration"
                or "WebFormsAssemblyTypeUnavailable" or "WebFormsAssemblyProjectUnavailable" => RuleIds.LegacyWebFormsComposition,
            "UnsupportedWebFormsEventAttribute" or "ClientWebFormsEventAttribute" or "NonIdentifierWebFormsEventValue" or "DynamicWebFormsEventSubscription"
                or "UnsupportedWebFormsEventSubscription" or "UnknownWebFormsEventSubscriptionReceiver"
                or "AmbiguousWebFormsEventSubscriptionReceiver"
                or "AmbiguousVisualBasicWebFormsEventSubscriptionReceiver" => RuleIds.LegacyWebFormsEventBinding,
            "UnsupportedWebFormsIsPostBackCondition" or "AmbiguousWebFormsIsPostBackReceiver" => RuleIds.LegacyWebFormsLifecycleContext,
            "DynamicWebFormsClientScriptRegistration" or "AmbiguousWebFormsClientScriptRegistrationReceiver" => RuleIds.LegacyWebFormsClientScript,
            "UnresolvedWebFormsPostBackTarget" or "AmbiguousWebFormsPostBackTarget"
                or "DynamicWebFormsPostBackTarget" => RuleIds.LegacyWebFormsPostBackTarget,
            "UnresolvedWebFormsDataSourceId" or "AmbiguousWebFormsDataSourceId" or "AmbiguousWebFormsDataBindingSource"
                or "DynamicWebFormsDataSourceId"
                or "DynamicWebFormsDataBindingExpression" => RuleIds.LegacyWebFormsDataBinding,
            _ => RuleIds.LegacyWebFormsHandlerResolution
        };
    }

    private static IReadOnlyList<WebFormsDataBinding> ParseDataBindings(
        string markup,
        SourceText source,
        IReadOnlyList<WebFormsControl> controls,
        List<WebFormsGap> gaps)
    {
        var results = new List<WebFormsDataBinding>();
        var literalStarts = new HashSet<int>();
        foreach (Match match in DataBindingLiteralRegex().Matches(markup))
        {
            literalStarts.Add(match.Index);
            var value = MatchLiteralValue(match);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }
            var enclosing = controls
                .Where(control => control.SyntaxStart <= match.Index && control.OpeningSyntaxEnd >= match.Index + match.Length)
                .OrderByDescending(control => control.SyntaxStart)
                .ThenBy(control => control.OpeningSyntaxEnd)
                .FirstOrDefault();
            results.Add(new WebFormsDataBinding(
                match.Groups["kind"].Value,
                FactFactory.Hash(value, 32),
                value.Length,
                enclosing?.ControlId,
                enclosing?.SyntaxStart,
                LineAt(source, match.Index),
                LineAt(source, match.Index + match.Length - 1),
                FactFactory.Hash(match.Value, 32)));
        }

        foreach (Match match in DataBindingInvocationRegex().Matches(markup))
        {
            if (!literalStarts.Contains(match.Index))
            {
                gaps.Add(new WebFormsGap("DynamicWebFormsDataBindingExpression", "An Eval/Bind expression does not use a supported literal first argument; TraceMap did not infer a field.", LineAt(source, match.Index)));
            }
        }

        return results
            .OrderBy(item => item.Line)
            .ThenBy(item => item.BindingKind, StringComparer.Ordinal)
            .ThenBy(item => item.FieldHash, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<WebFormsPostBackTarget> ParseMarkupPostBackTargets(
        string filePath,
        string markup,
        SourceText source,
        List<WebFormsGap> gaps)
    {
        var results = new List<WebFormsPostBackTarget>();
        var literalStarts = new HashSet<int>();
        foreach (Match match in PostBackLiteralRegex().Matches(markup))
        {
            literalStarts.Add(match.Index);
            var value = MatchLiteralValue(match);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }
            results.Add(new WebFormsPostBackTarget(
                filePath,
                FactFactory.Hash(value, 32),
                value.Length,
                SafeIdentifier(value),
                LineAt(source, match.Index),
                LineAt(source, match.Index + match.Length - 1),
                FactFactory.Hash(match.Value, 32),
                "markup-literal"));
        }

        foreach (Match match in PostBackInvocationRegex().Matches(markup))
        {
            if (!literalStarts.Contains(match.Index))
            {
                gaps.Add(new WebFormsGap("DynamicWebFormsPostBackTarget", "A __doPostBack call has no supported literal first target; TraceMap did not infer a postback target.", LineAt(source, match.Index)));
            }
        }

        return results
            .OrderBy(item => item.Line)
            .ThenBy(item => item.TargetHash, StringComparer.Ordinal)
            .ToArray();
    }

    private static string MatchLiteralValue(Match match) =>
        match.Groups["dq"].Success ? match.Groups["dq"].Value : match.Groups["sq"].Value;

    private static bool ContainsIsPostBack(ExpressionSyntax expression) =>
        expression.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(identifier => identifier.Identifier.ValueText == "IsPostBack");

    private static bool HasLocalIsPostBackShadow(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters.Any(parameter => parameter.Identifier.ValueText == "IsPostBack")
        || method.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Any(variable => variable.Identifier.ValueText == "IsPostBack")
        || method.DescendantNodes().OfType<LocalFunctionStatementSyntax>()
            .Any(local => local.Identifier.ValueText == "IsPostBack");

    private static bool IsInsideNotPostBackTrueBranch(SyntaxNode node, WebFormsMethod method)
    {
        if (method.Declaration is not MethodDeclarationSyntax csharpMethod
            || HasLocalIsPostBackShadow(csharpMethod))
        {
            return false;
        }

        foreach (var statement in node.Ancestors().OfType<IfStatementSyntax>())
        {
            if (!IsNotPostBackCondition(statement.Condition))
            {
                continue;
            }

            return statement.Statement.Span.Contains(node.Span);
        }

        return false;
    }

    private static bool IsNotPostBackCondition(ExpressionSyntax expression)
    {
        expression = expression is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : expression;
        if (expression is not PrefixUnaryExpressionSyntax prefix
            || !prefix.IsKind(SyntaxKind.LogicalNotExpression))
        {
            return false;
        }
        var operand = prefix.Operand is ParenthesizedExpressionSyntax operandParenthesized
            ? operandParenthesized.Expression
            : prefix.Operand;
        return operand is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == "IsPostBack"
            || operand is MemberAccessExpressionSyntax
            {
                Expression: ThisExpressionSyntax,
                Name: IdentifierNameSyntax member
            } && member.Identifier.ValueText == "IsPostBack";
    }

    private static bool IsPositivePostBackCondition(ExpressionSyntax expression)
    {
        expression = expression is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : expression;
        return expression is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == "IsPostBack"
            || expression is MemberAccessExpressionSyntax
            {
                Expression: ThisExpressionSyntax,
                Name: IdentifierNameSyntax member
            } && member.Identifier.ValueText == "IsPostBack";
    }

    private static SortedDictionary<string, string> ParseAttributes(string text)
    {
        var attributes = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributeRegex().Matches(text).Cast<Match>())
        {
            var value = match.Groups["dq"].Success ? match.Groups["dq"].Value : match.Groups["sq"].Value;
            attributes[match.Groups["name"].Value] = value;
        }

        return attributes;
    }

    private static bool IsServerControl(IReadOnlyDictionary<string, string> attributes)
    {
        return attributes.TryGetValue("runat", out var runat)
            && runat.Equals("server", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeHandlerName(string? value)
    {
        return SafeIdentifier(value) is not null;
    }

    private static bool IsBoundedStaticEventAttribute(string name)
    {
        return !name.StartsWith("OnClient", StringComparison.OrdinalIgnoreCase)
            && BoundedStaticEventAttributeRegex().IsMatch(name);
    }

    private static string? SafeIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return SafeIdentifierRegex().IsMatch(trimmed) ? trimmed : null;
    }

    private static string? SafeMarkupPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim().Replace('\\', '/');
        if (trimmed.Contains("://", StringComparison.Ordinal)
            || trimmed.Contains(':', StringComparison.Ordinal)
            || trimmed.StartsWith("/", StringComparison.Ordinal)
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains('$', StringComparison.Ordinal)
            || trimmed.Contains('%', StringComparison.Ordinal))
        {
            return null;
        }

        return FileInventory.NormalizeRelativePath(trimmed.TrimStart('~', '/'));
    }

    private static string? ResolveLinkedCodePath(string markupPath, string? directivePath)
    {
        var directory = FileInventory.NormalizeRelativePath(Path.GetDirectoryName(markupPath) ?? ".");
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = ".";
        }
        var fileName = directivePath ?? Path.GetFileName(markupPath) + ".cs";
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var combined = directory is "." ? fileName : $"{directory}/{fileName}";
        return FileInventory.NormalizeRelativePath(combined);
    }

    private static string MarkupKind(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".ascx", StringComparison.OrdinalIgnoreCase) ? "Control"
            : extension.Equals(".master", StringComparison.OrdinalIgnoreCase) ? "Master"
            : "Page";
    }

    private static bool? ParseAutoEventWireup(string? value)
    {
        return bool.TryParse(value, out var parsed) ? parsed : null;
    }

    private static int LineAt(SourceText source, int position)
    {
        return source.Lines.GetLineFromPosition(position).LineNumber + 1;
    }

    private static bool PageTypeMatches(string pageTypeName, string? methodTypeName, bool visualBasic = false)
    {
        if (string.IsNullOrWhiteSpace(methodTypeName))
        {
            return true;
        }

        pageTypeName = pageTypeName.StartsWith("global::", StringComparison.Ordinal) ? pageTypeName[8..] : pageTypeName;
        methodTypeName = methodTypeName.StartsWith("global::", StringComparison.Ordinal) ? methodTypeName[8..] : methodTypeName;
        if (visualBasic)
        {
            pageTypeName = pageTypeName.StartsWith("Global.", StringComparison.OrdinalIgnoreCase) ? pageTypeName[7..] : pageTypeName;
            methodTypeName = methodTypeName.StartsWith("Global.", StringComparison.OrdinalIgnoreCase) ? methodTypeName[7..] : methodTypeName;
        }

        var comparison = IdentifierComparison(visualBasic);
        return methodTypeName.Equals(pageTypeName, comparison)
            || methodTypeName.EndsWith("." + pageTypeName, comparison)
            || pageTypeName.EndsWith("." + methodTypeName, comparison);
    }

    private static bool SemanticHandlerTypeMatches(string pageTypeName, string? sourceSymbol, string methodName, bool visualBasic = false)
    {
        if (string.IsNullOrWhiteSpace(sourceSymbol))
        {
            return false;
        }

        var marker = "." + methodName + "(";
        var markerIndex = sourceSymbol.LastIndexOf(marker, IdentifierComparison(visualBasic));
        return markerIndex > 0 && PageTypeMatches(pageTypeName, sourceSymbol[..markerIndex], visualBasic);
    }

    private static bool IsVisualBasicMethod(WebFormsMethod method) => method.Declaration is VBSyntax.MethodBlockBaseSyntax;

    private static bool IsVisualBasicPath(string path) => Path.GetExtension(path).Equals(".vb", StringComparison.OrdinalIgnoreCase);

    private static bool IsVisualBasicPage(WebFormsPage page) =>
        new[] { page.LinkedCodePath, page.CodeBehindPath, page.CodeFilePath }
            .Any(path => path is not null && IsVisualBasicPath(path));

    private static StringComparison IdentifierComparison(bool visualBasic) =>
        visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IdentifierEquals(string? left, string? right, bool visualBasic) =>
        left is not null && right is not null && left.Equals(right, IdentifierComparison(visualBasic));

    private static bool TryCanonicalSupportedEvent(string candidate, bool visualBasic, out string canonical)
    {
        canonical = visualBasic
            ? SupportedEvents.SingleOrDefault(item => item.Equals(candidate, StringComparison.OrdinalIgnoreCase)) ?? string.Empty
            : SupportedEvents.Contains(candidate) ? candidate : string.Empty;
        return canonical.Length > 0;
    }

    private static string QualifiedClassName(ClassDeclarationSyntax? classDeclaration)
    {
        if (classDeclaration is null)
        {
            return string.Empty;
        }

        var names = new Stack<string>();
        names.Push(classDeclaration.Identifier.ValueText);
        foreach (var ancestor in classDeclaration.Ancestors())
        {
            if (ancestor is ClassDeclarationSyntax parentClass)
            {
                names.Push(parentClass.Identifier.ValueText);
            }
            else if (ancestor is NamespaceDeclarationSyntax namespaceDeclaration)
            {
                names.Push(namespaceDeclaration.Name.ToString());
            }
            else if (ancestor is FileScopedNamespaceDeclarationSyntax fileScopedNamespace)
            {
                names.Push(fileScopedNamespace.Name.ToString());
            }
        }

        return string.Join(".", names);
    }

    private static string SurfaceFieldKey(string markupFilePath, string fieldName, bool visualBasic = false)
    {
        return $"{SurfaceIdentity(markupFilePath)}|{(visualBasic ? fieldName.ToUpperInvariant() : fieldName)}";
    }

    private static string SurfaceIdentity(string markupFilePath)
    {
        return $"webforms-surface:{FactFactory.Hash(FileInventory.NormalizeRelativePath(markupFilePath), 24)}";
    }

    private static string ControlIdentity(string surfaceIdentity, WebFormsControl control)
    {
        return $"webforms-control:{FactFactory.Hash($"{surfaceIdentity}|{control.ControlId}|{control.Line}", 24)}";
    }

    private static string StructuralHandlerIdentity(
        WebFormsPage page,
        string handlerName,
        string? filePath = null,
        int? line = null)
    {
        var location = filePath ?? page.LinkedCodePath ?? page.FilePath;
        return $"webforms-handler:{FactFactory.Hash($"{SurfaceIdentity(page.FilePath)}|{FileInventory.NormalizeRelativePath(location)}|{page.PageTypeName}|{handlerName}|{line?.ToString() ?? "unresolved"}", 24)}";
    }

    private static bool IsExplicitBinding(WebFormsBindingKind bindingKind)
    {
        return bindingKind is WebFormsBindingKind.ExplicitControlSubscription
            or WebFormsBindingKind.ExplicitLifecycleSubscription;
    }

    private static string MarkupPathForDesigner(string designerPath)
    {
        var suffix = designerPath.EndsWith(".designer.vb", StringComparison.OrdinalIgnoreCase)
            ? ".designer.vb"
            : ".designer.cs";
        return designerPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? designerPath[..^suffix.Length] : designerPath;
    }

    private static IReadOnlyList<WebFormsUserControlRegistration> ParseUserControlRegistrations(
        string markupFilePath,
        string webApplicationRoot,
        string text,
        SourceText source,
        InventoryPathIndex inventoryPathIndex)
    {
        return RegisterDirectiveRegex()
            .Matches(text)
            .Cast<Match>()
            .Select(match =>
            {
                var attributes = ParseAttributes(match.Groups["attrs"].Value);
                var sourceReference = ResolveMarkupReferencePath(markupFilePath, webApplicationRoot, attributes.GetValueOrDefault("Src"));
                var namespaceName = SafeIdentifier(attributes.GetValueOrDefault("Namespace"));
                var assemblyName = SafeIdentifier(attributes.GetValueOrDefault("Assembly"));
                return new WebFormsUserControlRegistration(
                    SafeIdentifier(attributes.GetValueOrDefault("TagPrefix")) ?? "unknown",
                    SafeIdentifier(attributes.GetValueOrDefault("TagName")) ?? "unknown",
                    sourceReference,
                    ResolveInventoryPath(sourceReference, inventoryPathIndex),
                    namespaceName,
                    assemblyName,
                    markupFilePath,
                    "markup-directive",
                    LineAt(source, match.Index),
                    FactFactory.Hash(match.Value, 32),
                    !attributes.ContainsKey("Src") && !attributes.ContainsKey("Assembly"));
            })
            .OrderBy(item => item.Line)
            .ThenBy(item => item.TagPrefix, StringComparer.Ordinal)
            .ThenBy(item => item.TagName, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<WebFormsUserControlRegistration> ParseConfigControlRegistrations(
        string repoPath,
        string markupFilePath,
        string webApplicationRoot,
        IReadOnlyList<FileInventoryItem> inventory,
        InventoryPathIndex inventoryPathIndex)
    {
        var markupDirectory = RelativeDirectory(markupFilePath);
        var configs = inventory
            .Where(item => Path.GetFileName(item.RelativePath).Equals("web.config", StringComparison.OrdinalIgnoreCase))
            .Where(item =>
            {
                var directory = RelativeDirectory(item.RelativePath);
                return IsSameOrAncestor(webApplicationRoot, directory) && IsSameOrAncestor(directory, markupDirectory);
            })
            .OrderBy(item => item.RelativePath.Count(character => character == '/'))
            .ThenBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var registrations = new List<WebFormsUserControlRegistration>();
        foreach (var config in configs)
        {
            try
            {
                using var stream = File.OpenRead(Path.Combine(repoPath, config.RelativePath));
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
                var document = XDocument.Load(reader, LoadOptions.SetLineInfo);
                var controls = document.Descendants()
                    .Where(element => element.Name.LocalName == "controls")
                    .Where(element => element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "pages"))
                    .Where(element => element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "system.web"))
                    .Where(element => ConfigLocationsApply(element, config.RelativePath, markupFilePath));
                foreach (var element in controls.SelectMany(control => control.Elements()))
                {
                    if (element.Name.LocalName == "clear")
                    {
                        registrations.Clear();
                        continue;
                    }

                    if (element.Name.LocalName == "remove")
                    {
                        ApplyConfigControlRegistrationRemoval(registrations, element);
                        continue;
                    }

                    if (element.Name.LocalName != "add")
                    {
                        continue;
                    }

                    var tagPrefix = SafeIdentifier(ConfigAttribute(element, "tagPrefix")) ?? "unknown";
                    var tagName = SafeIdentifier(ConfigAttribute(element, "tagName")) ?? "unknown";
                    var sourceReference = ResolveMarkupReferencePath(config.RelativePath, webApplicationRoot, ConfigAttribute(element, "src"));
                    var namespaceName = SafeIdentifier(ConfigAttribute(element, "namespace"));
                    var assemblyName = SafeIdentifier(ConfigAttribute(element, "assembly"));
                    var line = element is IXmlLineInfo lineInfo && lineInfo.HasLineInfo() ? Math.Max(1, lineInfo.LineNumber) : 1;
                    registrations.Add(new WebFormsUserControlRegistration(
                        tagPrefix,
                        tagName,
                        sourceReference,
                        ResolveInventoryPath(sourceReference, inventoryPathIndex),
                        namespaceName,
                        assemblyName,
                        config.RelativePath,
                        "configuration",
                        line,
                        FactFactory.Hash(element.ToString(SaveOptions.DisableFormatting), 32),
                        ConfigAttribute(element, "src") is null && ConfigAttribute(element, "assembly") is null));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
            {
                // Malformed or unreadable configuration remains covered by the config extractor.
            }
        }

        return registrations;
    }

    private static bool ConfigLocationsApply(XElement element, string configPath, string markupPath)
    {
        return element.Ancestors()
            .Where(ancestor => ancestor.Name.LocalName == "location")
            .All(location => ConfigLocationApplies(location, configPath, markupPath));
    }

    private static bool ConfigLocationApplies(XElement location, string configPath, string markupPath)
    {
        var declaredPath = ConfigAttribute(location, "path");
        var safePath = SafeMarkupPath(declaredPath);
        if (safePath is null)
        {
            return false;
        }

        var configDirectory = RelativeDirectory(configPath);
        var locationPath = safePath == "."
            ? configDirectory
            : FileInventory.NormalizeRelativePath(configDirectory == "." ? safePath : $"{configDirectory}/{safePath}");
        return locationPath == "."
            || markupPath.Equals(locationPath, StringComparison.OrdinalIgnoreCase)
            || markupPath.StartsWith(locationPath + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyConfigControlRegistrationRemoval(
        List<WebFormsUserControlRegistration> registrations,
        XElement element)
    {
        var tagPrefix = SafeIdentifier(ConfigAttribute(element, "tagPrefix"));
        var tagName = SafeIdentifier(ConfigAttribute(element, "tagName"));
        var namespaceName = SafeIdentifier(ConfigAttribute(element, "namespace"));
        var assemblyName = SafeIdentifier(ConfigAttribute(element, "assembly"));
        if (tagPrefix is null && tagName is null && namespaceName is null && assemblyName is null)
        {
            return;
        }

        registrations.RemoveAll(registration =>
            (tagPrefix is null || registration.TagPrefix.Equals(tagPrefix, StringComparison.OrdinalIgnoreCase))
            && (tagName is null || registration.TagName.Equals(tagName, StringComparison.OrdinalIgnoreCase))
            && (namespaceName is null || string.Equals(registration.NamespaceName, namespaceName, StringComparison.Ordinal))
            && (assemblyName is null || string.Equals(registration.AssemblyName, assemblyName, StringComparison.OrdinalIgnoreCase)));
    }

    private static string? ConfigAttribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string MaskServerComments(string text)
    {
        return ServerCommentRegex().Replace(text, match =>
            new string(match.Value.Select(character => character is '\r' or '\n' ? character : ' ').ToArray()));
    }

    private static InventoryPathIndex CreateInventoryPathIndex(IReadOnlyList<FileInventoryItem> inventory)
    {
        var exact = inventory
            .Select(item => item.RelativePath)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(path => path, path => path, StringComparer.Ordinal);
        var caseInsensitive = inventory
            .Select(item => item.RelativePath)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Take(2).Count() == 1 ? group.First() : null,
                StringComparer.OrdinalIgnoreCase);
        return new InventoryPathIndex(exact, caseInsensitive);
    }

    private static string? ResolveInventoryPath(string? referencePath, InventoryPathIndex inventoryPathIndex)
    {
        if (referencePath is null)
        {
            return null;
        }

        if (inventoryPathIndex.Exact.TryGetValue(referencePath, out var exact))
        {
            return exact;
        }

        return inventoryPathIndex.CaseInsensitive.TryGetValue(referencePath, out var caseInsensitive)
            ? caseInsensitive
            : null;
    }

    private static string RegistrationKey(string tagPrefix, string tagName)
    {
        return $"{tagPrefix}|{tagName}";
    }

    private static string FindWebApplicationRoot(string markupPath, IReadOnlyList<FileInventoryItem> inventory)
    {
        var markupDirectory = RelativeDirectory(markupPath);
        var projectCandidates = inventory
            .Where(item => item.Kind == "Project")
            .Select(item => RelativeDirectory(item.RelativePath))
            .Where(directory => IsSameOrAncestor(directory, markupDirectory))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(directory => directory.Length)
            .ThenBy(directory => directory, StringComparer.Ordinal)
            .ToArray();
        if (projectCandidates.Length > 0)
        {
            return projectCandidates[0];
        }

        var webConfigCandidates = inventory
            .Where(item => Path.GetFileName(item.RelativePath).Equals("Web.config", StringComparison.OrdinalIgnoreCase))
            .Select(item => RelativeDirectory(item.RelativePath))
            .Where(directory => IsSameOrAncestor(directory, markupDirectory))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(directory => directory.Count(character => character == '/'))
            .ThenBy(directory => directory.Length)
            .ThenBy(directory => directory, StringComparer.Ordinal)
            .ToArray();
        return webConfigCandidates.FirstOrDefault() ?? ".";
    }

    private static string RelativeDirectory(string relativePath)
    {
        var directory = FileInventory.NormalizeRelativePath(Path.GetDirectoryName(relativePath) ?? ".");
        return string.IsNullOrWhiteSpace(directory) ? "." : directory;
    }

    private static bool IsSameOrAncestor(string candidate, string path)
    {
        return candidate == "."
            || path.Equals(candidate, StringComparison.Ordinal)
            || path.StartsWith(candidate + "/", StringComparison.Ordinal);
    }

    private static string? ResolveMarkupReferencePath(string markupPath, string webApplicationRoot, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim().Replace('\\', '/');
        var rootedAtScan = trimmed.StartsWith("~/", StringComparison.Ordinal);
        var safePath = SafeMarkupPath(trimmed);
        if (safePath is null)
        {
            return null;
        }

        if (rootedAtScan)
        {
            return webApplicationRoot == "."
                ? safePath
                : FileInventory.NormalizeRelativePath($"{webApplicationRoot}/{safePath}");
        }

        var directory = FileInventory.NormalizeRelativePath(Path.GetDirectoryName(markupPath) ?? ".");
        if (string.IsNullOrEmpty(directory)) directory = ".";
        var combined = directory is "." ? safePath : $"{directory}/{safePath}";
        return FileInventory.NormalizeRelativePath(combined);
    }

    private static string? SafeDisplayMetadata(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Contains("<%", StringComparison.Ordinal)
            || trimmed.Contains("%>", StringComparison.Ordinal)
            || trimmed.Contains("$(", StringComparison.Ordinal)
            ? null
            : FactFactory.Hash(trimmed, 32);
    }

    private static string ClassifyControl(string controlType, bool isRegisteredUserControl)
    {
        if (isRegisteredUserControl)
        {
            return "RegisteredUserControl";
        }

        if (controlType.Equals("Content", StringComparison.OrdinalIgnoreCase))
        {
            return "MasterContent";
        }

        if (controlType.Equals("ContentPlaceHolder", StringComparison.OrdinalIgnoreCase))
        {
            return "MasterPlaceholder";
        }

        if (controlType.EndsWith("Validator", StringComparison.OrdinalIgnoreCase)
            || controlType.Equals("ValidationSummary", StringComparison.OrdinalIgnoreCase))
        {
            return "Validator";
        }

        if (controlType.EndsWith("DataSource", StringComparison.OrdinalIgnoreCase))
        {
            return "DataSource";
        }

        return "ServerControl";
    }

    private static void AddOptional(IDictionary<string, string> properties, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            properties[key] = value;
        }
    }

    private static string TerminalSurfaceKind(CodeFact fact)
    {
        var operationKind = fact.Properties.GetValueOrDefault("operationKind");
        return fact.FactType switch
        {
            FactTypes.WcfServiceReferenceMapping => "wcf-operation",
            FactTypes.AsmxServiceReferenceMapping => "asmx-client",
            FactTypes.DatabaseOperationCandidate when operationKind is "data-adapter-fill" or "select-candidate" or "scalar-candidate" => "sql-query",
            FactTypes.DatabaseOperationCandidate when operationKind is "insert-candidate" or "update-candidate" or "delete-candidate"
                or "execute-candidate" or "save-boundary" or "transaction-begin" or "transaction-commit" or "transaction-rollback" => "sql-persistence",
            FactTypes.SqlTextUsed or FactTypes.QueryPatternDetected or FactTypes.SqlCommandDetected or FactTypes.DapperCallDetected => "sql-query",
            FactTypes.HttpCallDetected => "http-client",
            _ => "dependency-surface"
        };
    }

    private static string DisplayTerminalName(CodeFact fact)
    {
        return fact.ContractElement
            ?? fact.TargetSymbol
            ?? fact.Properties.GetValueOrDefault("operationName")
            ?? fact.Properties.GetValueOrDefault("queryShapeHash")
            ?? fact.FactId;
    }

    private static string WeakestTier(IEnumerable<string> tiers)
    {
        var values = tiers.ToArray();
        if (values.Contains(EvidenceTiers.Tier4Unknown, StringComparer.Ordinal))
        {
            return EvidenceTiers.Tier4Unknown;
        }

        if (values.Contains(EvidenceTiers.Tier3SyntaxOrTextual, StringComparer.Ordinal))
        {
            return EvidenceTiers.Tier3SyntaxOrTextual;
        }

        if (values.Contains(EvidenceTiers.Tier2Structural, StringComparer.Ordinal))
        {
            return EvidenceTiers.Tier2Structural;
        }

        return EvidenceTiers.Tier1Semantic;
    }

    private static bool IsUiAssignment(AssignmentExpressionSyntax assignment)
    {
        return assignment.Left is MemberAccessExpressionSyntax member
            && UiMemberNames.Contains(member.Name.Identifier.ValueText);
    }

    private static string InvocationName(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => invocation.Expression.ToString()
        };
    }

    private static bool LooksLikeUiType(string value)
    {
        return value.EndsWith("Label", StringComparison.Ordinal)
            || value.EndsWith("Button", StringComparison.Ordinal)
            || value.EndsWith("TextBox", StringComparison.Ordinal)
            || value.Contains("System.Web.UI.WebControls", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"<%@\s*(?<kind>Page|Control|Master)\b(?<attrs>.*?)%>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DirectiveRegex();

    [GeneratedRegex(@"<%@\s*WebHandler\b(?<attrs>.*?)%>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex WebHandlerDirectiveRegex();

    [GeneratedRegex(@"<%@\s*Register\b(?<attrs>.*?)%>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex RegisterDirectiveRegex();

    [GeneratedRegex(@"<%--.*?--%>", RegexOptions.Singleline)]
    private static partial Regex ServerCommentRegex();

    [GeneratedRegex(@"<(?<prefix>[A-Za-z][\w.-]*):(?<type>[A-Za-z][\w.-]*)\b(?<attrs>[^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ServerControlRegex();

    [GeneratedRegex(@"(?<name>[A-Za-z_:][\w:.-]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)')", RegexOptions.Singleline)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*$")]
    private static partial Regex SafeIdentifierRegex();

    [GeneratedRegex(@"^On[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.IgnoreCase)]
    private static partial Regex BoundedStaticEventAttributeRegex();

    [GeneratedRegex("""<%#\s*(?<kind>Eval|Bind)\s*\(\s*(?:"(?<dq>[^"]+)"|'(?<sq>[^']+)')\s*(?=,|\))""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DataBindingLiteralRegex();

    [GeneratedRegex(@"<%#\s*(?<kind>Eval|Bind)\s*\(", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DataBindingInvocationRegex();

    [GeneratedRegex("""(?<![A-Za-z0-9_$.])__doPostBack\s*\(\s*(?:"(?<dq>[^"]+)"|'(?<sq>[^']+)')\s*(?=,)""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PostBackLiteralRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_$.])__doPostBack\s*\(", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PostBackInvocationRegex();

    [GeneratedRegex("""<script\b(?<attrs>[^>]*)>(?<body>.*?)</script\s*>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex InlineScriptBlockRegex();

    [GeneratedRegex("""\$\(\s*(?<quote>["'])(?<selector>[^"'\r\n]{1,256})\k<quote>\s*\)\s*\.(?:(?:on)\s*\(\s*(?<eventQuote>["'])(?<onEvent>click|keyup|change|input|submit)\k<eventQuote>\s*,|(?<shortcutEvent>click|keyup|change|input|submit)\s*\()\s*function\s*\(\s*(?:[A-Za-z_$][A-Za-z0-9_$]*)?\s*\)\s*\{""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex JQueryClientEventBindingRegex();

    [GeneratedRegex("""\$\(\s*(?:(?<this>this)|(?<quote>["'])(?<selector>[^"'\r\n]{1,256})\k<quote>)\s*\)(?<calls>[^;\r\n]{0,1024});""", RegexOptions.IgnoreCase)]
    private static partial Regex JQueryStatementRegex();

    [GeneratedRegex(@"\.(?<method>show|hide|addClass|removeClass|prop|attr|text)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex JQueryMutationMethodRegex();

    [GeneratedRegex(@"\b(?:var|let|const)\s+(?<name>max(?:imum)?length)\s*=\s*(?<value>[1-9][0-9]{0,5})\s*;", RegexOptions.IgnoreCase)]
    private static partial Regex ClientMaximumLengthRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_:\-]{0,127}$")]
    private static partial Regex ClientSelectorTokenRegex();

    [GeneratedRegex(@"<%(?<marker>=|#)\s*(?<body>.*?)%>", RegexOptions.Singleline)]
    private static partial Regex InlineServerExpressionRegex();

    [GeneratedRegex(@"\b[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+\b")]
    private static partial Regex QualifiedIdentifierReferenceRegex();

    [GeneratedRegex(@"\$\s*\.\s*ajax\s*\(\s*\{", RegexOptions.IgnoreCase)]
    private static partial Regex JQueryAjaxStartRegex();

    [GeneratedRegex("""(?<name>type|method|url|contentType|dataType)\s*:\s*(?<quote>["'])(?<value>[^"'\r\n]{0,512})\k<quote>""", RegexOptions.IgnoreCase)]
    private static partial Regex JavascriptLiteralPropertyRegex();

    [GeneratedRegex(@"\b(?<kind>success|error|fail|complete)\s*:\s*function\b", RegexOptions.IgnoreCase)]
    private static partial Regex JavascriptCallbackPropertyRegex();

    [GeneratedRegex(@"^(?:ctl[0-9]+_)+|ContentPlaceHolder", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedWebFormsClientIdRegex();

    [GeneratedRegex("""^\[\s*id\s*(?<operator>[*$])=\s*(?:["'])?(?<target>[A-Za-z_][A-Za-z0-9_:\-]{0,127})(?:["'])?\s*\]$""", RegexOptions.IgnoreCase)]
    private static partial Regex ClientGeneratedIdSelectorRegex();

    private sealed class WebFormsEvidenceIndex(
        IReadOnlyDictionary<string, IReadOnlyList<CodeFact>> factsByFile,
        IReadOnlyDictionary<string, IReadOnlySet<string>> projectPathsByFile)
    {
        public static WebFormsEvidenceIndex Create(IReadOnlyList<CodeFact> facts)
        {
            var factsByFile = facts
                .GroupBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<CodeFact>)group.ToArray(),
                    StringComparer.Ordinal);
            var projectPathsByFile = facts
                .Where(fact => !string.IsNullOrWhiteSpace(fact.ProjectPath))
                .GroupBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlySet<string>)group.Select(fact => fact.ProjectPath!).ToHashSet(StringComparer.Ordinal),
                    StringComparer.Ordinal);
            return new WebFormsEvidenceIndex(factsByFile, projectPathsByFile);
        }

        public IReadOnlyList<CodeFact> FactsForFile(string filePath) =>
            factsByFile.GetValueOrDefault(filePath) ?? [];

        public IReadOnlySet<string> ProjectPathsForFile(string filePath) =>
            projectPathsByFile.GetValueOrDefault(filePath) ?? new HashSet<string>(StringComparer.Ordinal);
    }

    private sealed class WebFormsDirectEvidenceIndex(
        IReadOnlyDictionary<string, IReadOnlyList<CodeFact>> factsByFile,
        IReadOnlyDictionary<string, IReadOnlyList<CodeFact>> factsBySourceSymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CodeFact>> factsBySourceMember,
        IReadOnlyDictionary<string, IReadOnlyList<CodeFact>> factsByCallerSymbol)
    {
        public static WebFormsDirectEvidenceIndex Create(IReadOnlyList<CodeFact> facts) => new(
            GroupFacts(facts, fact => fact.Evidence.FilePath),
            GroupFacts(facts, fact => fact.SourceSymbol),
            GroupFacts(facts, fact => SourceMemberName(fact.SourceSymbol)),
            GroupFacts(facts, fact => fact.Properties.GetValueOrDefault("callerSymbol")));

        public IEnumerable<CodeFact> Candidates(string filePath, string handlerName, string handlerSymbol) =>
            (factsByFile.GetValueOrDefault(filePath) ?? [])
                .Concat(factsBySourceSymbol.GetValueOrDefault(handlerSymbol) ?? [])
                .Concat(factsBySourceMember.GetValueOrDefault(handlerName) ?? [])
                .Concat(factsByCallerSymbol.GetValueOrDefault(handlerSymbol) ?? [])
                .DistinctBy(fact => fact.FactId);

        private static IReadOnlyDictionary<string, IReadOnlyList<CodeFact>> GroupFacts(
            IReadOnlyList<CodeFact> facts,
            Func<CodeFact, string?> keySelector) =>
            facts.Select(fact => (Fact: fact, Key: keySelector(fact)))
                .Where(item => !string.IsNullOrWhiteSpace(item.Key))
                .GroupBy(item => item.Key!, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<CodeFact>)group.Select(item => item.Fact).ToArray(),
                    StringComparer.Ordinal);

        private static string? SourceMemberName(string? sourceSymbol)
        {
            if (string.IsNullOrWhiteSpace(sourceSymbol))
            {
                return null;
            }

            sourceSymbol = RemoveVisualBasicParameterCountSuffix(sourceSymbol);
            var signatureStart = sourceSymbol.IndexOf('(', StringComparison.Ordinal);
            var memberEnd = signatureStart >= 0 ? signatureStart : sourceSymbol.Length;
            if (memberEnd == 0)
            {
                // Symbol text that begins with its own signature (for example a
                // Visual Basic anonymous-method display of "()") has no derivable
                // member name; it joins only by its full symbol text.
                return null;
            }

            var separator = sourceSymbol.LastIndexOf('.', memberEnd - 1, memberEnd);
            return separator >= 0 && separator + 1 < memberEnd
                ? sourceSymbol[(separator + 1)..memberEnd]
                : sourceSymbol[..memberEnd];
        }
    }

    private sealed record WebFormsContext(
        IReadOnlyList<WebFormsPage> Pages,
        IReadOnlyList<WebFormsCodeFile> CodeFiles,
        IReadOnlyList<WebFormsDesignerField> Designers);

    private sealed record WebFormsPage(
        string FilePath,
        string DirectiveKind,
        string PageTypeName,
        string? CodeBehindPath,
        string? CodeFilePath,
        string? MasterPageFile,
        string? LinkedCodePath,
        bool? AutoEventWireup,
        bool TitlePresent,
        string? TitleHash,
        int DirectiveLine,
        IReadOnlyList<WebFormsUserControlRegistration> Registrations,
        IReadOnlyList<WebFormsControl> Controls,
        IReadOnlyList<WebFormsBinding> Bindings,
        IReadOnlyList<WebFormsDataBinding> DataBindings,
        IReadOnlyList<WebFormsPostBackTarget> PostBackTargets,
        IReadOnlyList<WebFormsGap> Gaps)
    {
        internal string? MarkupSnapshot { get; init; }
    }

    private sealed record WebFormsControl(
        string ControlPrefix,
        string ControlType,
        string ControlId,
        string ControlCategory,
        string? RegisteredSourcePath,
        string? RegisteredTargetSymbol,
        string? RegistrationTypeFactId,
        string? RegistrationDeclarationFilePath,
        int? RegistrationDeclarationLine,
        string? RegistrationSnippetHash,
        string? CommandName,
        string? ContentPlaceHolderId,
        string? DataSourceId,
        int Line,
        int EndLine,
        string? SnippetHash,
        int SyntaxStart,
        int OpeningSyntaxEnd);

    private sealed record WebFormsDataBinding(
        string BindingKind,
        string FieldHash,
        int FieldLength,
        string? EnclosingControlId,
        int? EnclosingControlSyntaxStart,
        int Line,
        int EndLine,
        string SnippetHash);

    private sealed record WebFormsPostBackTarget(
        string FilePath,
        string TargetHash,
        int TargetLength,
        string? StaticTargetId,
        int Line,
        int EndLine,
        string SnippetHash,
        string SourceKind);

    private sealed record WebFormsUserControlRegistration(
        string TagPrefix,
        string TagName,
        string? SourceReference,
        string? SourcePath,
        string? NamespaceName,
        string? AssemblyName,
        string DeclarationFilePath,
        string DeclarationKind,
        int Line,
        string? SnippetHash,
        bool NamespaceOnly = false)
    {
        public string RegistrationShape => SourceReference is not null
            ? "src"
            : NamespaceName is not null && AssemblyName is not null
                ? "assembly-namespace"
                : NamespaceOnly && NamespaceName is not null && TagPrefix != "unknown"
                    ? "app-code-namespace" : "unsupported";
    }

    private sealed record InventoryPathIndex(
        IReadOnlyDictionary<string, string> Exact,
        IReadOnlyDictionary<string, string?> CaseInsensitive);

    private sealed record WebFormsAssemblyControlResolution(
        WebFormsUserControlRegistration Registration,
        string TargetSymbol,
        string TypeFactId);

    private sealed class WebFormsAssemblyRegistrationResolver(
        IReadOnlyList<WebFormsAssemblyTypeCandidate> candidates,
        IReadOnlySet<string> projectAssemblyNames,
        IReadOnlyList<CodeFact> appCodeTypes)
    {
        public static WebFormsAssemblyRegistrationResolver Create(
            string repoPath,
            IReadOnlyList<FileInventoryItem> inventory,
            IReadOnlyList<CodeFact> existingFacts)
        {
            var projects = inventory
                .Where(item => item.Kind is "Project" or "VisualBasicProject")
                .Select(item => ReadProject(repoPath, item.RelativePath))
                .Where(item => item is not null)
                .Select(item => item!)
                .ToArray();
            var inventoriedSources = inventory.Where(file => file.RelativePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase)
                    || file.RelativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Select(file => file.RelativePath).ToHashSet(StringComparer.Ordinal);
            var declaredTypes = existingFacts.Where(fact => fact.FactType == FactTypes.TypeDeclared).ToArray();
            var candidates = declaredTypes
                .Select(fact =>
                {
                    var qualifiedName = fact.EvidenceTier == EvidenceTiers.Tier1Semantic
                        ? WebFormsDeclarationQualifiedName(fact) : fact.Properties.GetValueOrDefault("qualifiedName");
                    if (string.IsNullOrWhiteSpace(qualifiedName))
                    {
                        var namespaceName = fact.Properties.GetValueOrDefault("namespace");
                        var name = fact.Properties.GetValueOrDefault("name");
                        qualifiedName = string.IsNullOrWhiteSpace(namespaceName) ? name : $"{namespaceName}.{name}";
                    }
                    var owningProjects = projects
                        .Where(item => item.OwnsSource(fact.Evidence.FilePath)
                            && (item.ProjectPath.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
                                == fact.Evidence.FilePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
                            && (fact.EvidenceTier != EvidenceTiers.Tier1Semantic
                                || item.ProjectPath == fact.ProjectPath
                                    && item.AssemblyName == fact.Properties.GetValueOrDefault("targetSymbolAssemblyName")))
                        .OrderByDescending(item => item.ProjectDirectory.Length).ToArray();
                    var nearest = owningProjects.Where(item => item.ProjectDirectory.Length == owningProjects[0].ProjectDirectory.Length).ToArray();
                    var project = nearest.Length == 1 ? nearest[0] : null;
                    return string.IsNullOrWhiteSpace(qualifiedName) || project is null
                        ? null
                        : new WebFormsAssemblyTypeCandidate(qualifiedName, project.AssemblyName, fact.FactId, fact.Evidence.FilePath);
                })
                .Where(item => item is not null)
                .Select(item => item!)
                .GroupBy(item => $"{item.QualifiedName}|{item.AssemblyName}|{item.FilePath}", StringComparer.Ordinal)
                .Select(group => group.OrderBy(item => item.TypeFactId, StringComparer.Ordinal).First())
                .OrderBy(item => item.QualifiedName, StringComparer.Ordinal)
                .ThenBy(item => item.AssemblyName, StringComparer.Ordinal)
                .ThenBy(item => item.FilePath, StringComparer.Ordinal)
                .ToArray();
            return new WebFormsAssemblyRegistrationResolver(
                candidates,
                projects.Select(item => item.AssemblyName).ToHashSet(StringComparer.OrdinalIgnoreCase),
                declaredTypes.Where(fact => fact.EvidenceTier is EvidenceTiers.Tier1Semantic or EvidenceTiers.Tier3SyntaxOrTextual
                    && inventoriedSources.Contains(fact.Evidence.FilePath)
                    && string.Equals(fact.Properties.GetValueOrDefault("kind")
                        ?? fact.Properties.GetValueOrDefault("typeKind"), "class", StringComparison.OrdinalIgnoreCase))
                    .ToArray());
        }

        public IReadOnlyList<WebFormsAssemblyControlResolution> ResolveAll(WebFormsUserControlRegistration registration, string controlType, string webRoot)
        {
            if (registration.RegistrationShape == "app-code-namespace")
            {
                var prefix = webRoot == "." ? "App_Code/" : webRoot + "/App_Code/";
                return appCodeTypes.Where(fact => fact.Evidence.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && fact.Properties.GetValueOrDefault("namespace") == registration.NamespaceName
                        && AppCodeQualifiedName(fact) is { } name
                        && MatchesMarkupType(name, registration.NamespaceName!, controlType))
                    .GroupBy(fact => fact.FactId, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
                    .Select(fact => new WebFormsAssemblyControlResolution(registration,
                        AppCodeQualifiedName(fact)!, fact.FactId)).ToArray();
            }
            if (registration.NamespaceName is null || registration.AssemblyName is null)
            {
                return [];
            }

            var matches = candidates
                .Where(item => MatchesMarkupType(item.QualifiedName, registration.NamespaceName, controlType)
                    && item.AssemblyName.Equals(registration.AssemblyName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            return matches
                .Select(item => new WebFormsAssemblyControlResolution(registration, item.QualifiedName, item.TypeFactId))
                .ToArray();
        }

        public string ClassifyUnavailable(WebFormsUserControlRegistration registration, string controlType)
        {
            if (registration.NamespaceName is null || registration.AssemblyName is null)
            {
                return "UnresolvedWebFormsAssemblyControlRegistration";
            }

            if (!projectAssemblyNames.Contains(registration.AssemblyName))
            {
                return "WebFormsAssemblyProjectUnavailable";
            }

            return candidates.Any(item =>
                item.AssemblyName.Equals(registration.AssemblyName, StringComparison.OrdinalIgnoreCase)
                && MatchesMarkupType(item.QualifiedName, registration.NamespaceName, controlType))
                    ? "AmbiguousWebFormsAssemblyControlRegistration"
                    : "WebFormsAssemblyTypeUnavailable";
        }

        private static string? AppCodeQualifiedName(CodeFact fact)
        {
            if (fact.Properties.GetValueOrDefault("qualifiedName") is { } syntaxName) return syntaxName;
            // Preserve the compiler's containing-type and root-namespace identity.
            // Rebuilding namespace + short name would incorrectly admit nested types.
            if (fact.EvidenceTier != EvidenceTiers.Tier1Semantic || fact.TargetSymbol is null) return null;
            return WebFormsDeclarationQualifiedName(fact);
        }

        private static bool MatchesMarkupType(string qualifiedName, string namespaceName, string controlType)
        {
            var prefix = namespaceName + ".";
            return qualifiedName.StartsWith(prefix, StringComparison.Ordinal)
                && qualifiedName.AsSpan(prefix.Length).Equals(controlType.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        private static WebFormsProjectScope? ReadProject(string repoPath, string projectPath)
        {
            try
            {
                using var stream = File.OpenRead(Path.Combine(repoPath, projectPath));
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var document = XDocument.Load(reader);
                var assemblyName = document.Descendants()
                    .FirstOrDefault(element => element.Name.LocalName == "AssemblyName")?.Value.Trim();
                assemblyName = SafeIdentifier(assemblyName) ?? SafeIdentifier(Path.GetFileNameWithoutExtension(projectPath));
                if (assemblyName is null)
                {
                    return null;
                }
                var projectDirectory = RelativeDirectory(projectPath);
                var sourcePathComparer = CSharpSemanticExtractor.CreateSourcePathComparer(repoPath);
                var compileItems = document.Descendants()
                    .Where(element => element.Name.LocalName == "Compile")
                    .ToArray();
                var explicitSources = compileItems
                    .Where(element => !HasConditionalProjectContext(element))
                    .Select(element => ConfigAttribute(element, "Include"))
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => ResolveProjectSource(repoPath, projectDirectory, value!))
                    .Where(value => value is not null)
                    .Select(value => value!)
                    .ToHashSet(sourcePathComparer);
                var sdkStyle = document.Root?.Attribute("Sdk") is not null;
                var defaultCompileItemElements = document.Descendants()
                    .Where(element => element.Name.LocalName == "EnableDefaultCompileItems")
                    .ToArray();
                var enableDefaultCompileItems = defaultCompileItemElements
                    .Where(element => !HasConditionalProjectContext(element))
                    .Select(element => element.Value.Trim())
                    .LastOrDefault();
                var defaultCompileItemsEnabled = sdkStyle
                    && !defaultCompileItemElements.Any(HasConditionalProjectContext)
                    && (enableDefaultCompileItems is null
                        || string.Equals(enableDefaultCompileItems, "true", StringComparison.OrdinalIgnoreCase));
                var removeValues = compileItems
                    .Where(element => !HasConditionalProjectContext(element))
                    .Select(element => ConfigAttribute(element, "Remove"))
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .ToArray();
                var excludedSources = removeValues
                    .Select(value => ResolveProjectSource(repoPath, projectDirectory, value!))
                    .Where(value => value is not null)
                    .Select(value => value!)
                    .ToHashSet(sourcePathComparer);
                var hasUnsupportedRemovals = compileItems.Any(element =>
                        HasConditionalProjectContext(element)
                        && !string.IsNullOrWhiteSpace(ConfigAttribute(element, "Remove")))
                    || removeValues.Any(value => ResolveProjectSource(repoPath, projectDirectory, value!) is null);
                return new WebFormsProjectScope(
                    projectPath,
                    projectDirectory,
                    assemblyName,
                    explicitSources,
                    excludedSources,
                    defaultCompileItemsEnabled && !hasUnsupportedRemovals);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
            {
                return null;
            }
        }

        private static bool HasConditionalProjectContext(XElement element)
        {
            return element.AncestorsAndSelf()
                .TakeWhile(ancestor => ancestor.Name.LocalName != "Project")
                .Any(ancestor => !string.IsNullOrWhiteSpace(ConfigAttribute(ancestor, "Condition")));
        }

        private static string? ResolveProjectSource(string repoPath, string projectDirectory, string include)
        {
            if (include.Contains("$(", StringComparison.Ordinal)
                || include.Contains("@(", StringComparison.Ordinal)
                || include.Contains("%(", StringComparison.Ordinal)
                || include.Contains('*')
                || include.Contains('?')
                || include.Contains(';'))
            {
                return null;
            }
            try
            {
                var fullPath = Path.GetFullPath(Path.Combine(repoPath, projectDirectory, include.Replace('\\', Path.DirectorySeparatorChar)));
                var root = Path.GetFullPath(repoPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    ? FileInventory.NormalizeRelativePath(Path.GetRelativePath(repoPath, fullPath))
                    : null;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }

    private sealed record WebFormsAssemblyTypeCandidate(
        string QualifiedName,
        string AssemblyName,
        string TypeFactId,
        string FilePath);

    private sealed record WebFormsProjectScope(
        string ProjectPath,
        string ProjectDirectory,
        string AssemblyName,
        IReadOnlySet<string> ExplicitSources,
        IReadOnlySet<string> ExcludedSources,
        bool DefaultCompileItemsEnabled)
    {
        public bool OwnsSource(string filePath) => !ExcludedSources.Contains(filePath)
            && (ExplicitSources.Contains(filePath)
                || (DefaultCompileItemsEnabled && IsSameOrAncestor(ProjectDirectory, RelativeDirectory(filePath))));
    }

    private sealed record WebFormsBinding(
        string ControlType,
        string ControlId,
        string EventName,
        string HandlerName,
        string FilePath,
        int Line,
        int? ControlLine,
        string? SnippetHash,
        WebFormsBindingKind BindingKind,
        int? SyntaxSpanStart = null,
        string? WiringKind = null);

    private enum WebFormsBindingKind
    {
        MarkupAttribute,
        MarkupEventCandidate,
        AutoEventWireup,
        ExplicitLifecycleSubscription,
        ExplicitControlSubscription
    }

    private sealed record WebFormsGap(
        string GapKind,
        string Message,
        int Line,
        string? FilePath = null,
        IReadOnlyDictionary<string, string>? Metadata = null);

    private sealed record WebFormsCodeFile(
        string FilePath,
        IReadOnlyList<WebFormsMethod> Methods,
        IReadOnlyList<WebFormsEventSubscription> Subscriptions);

    private sealed record WebFormsEventSubscription(
        string FilePath,
        string ContainingTypeName,
        string? ReceiverName,
        string EventName,
        string? HandlerName,
        int Line,
        string SnippetHash,
        int SyntaxSpanStart,
        string WiringKind,
        bool IsAttach,
        bool ReceiverMayBeShadowed = false);

    private sealed record WebFormsMethod(
        string FilePath,
        string PageTypeName,
        string MethodName,
        int Line,
        int EndLine,
        bool HasCommonEventSignature,
        SyntaxNode Declaration);

    private sealed record ClientSelector(
        string Kind,
        string? Target,
        string? ControlId,
        bool GeneratedClientIdDependency,
        string Resolution,
        int StaticTargetCount);

    private sealed record ClientEventContext(
        string Identity,
        string FactId,
        ClientSelector Selector,
        string EventName,
        int OpenBrace,
        int CloseBrace);

    private sealed record WebFormsDesignerField(
        string FilePath,
        string MarkupFilePath,
        string PageTypeName,
        string FieldName,
        string ControlType,
        int Line,
        int EndLine);
}
