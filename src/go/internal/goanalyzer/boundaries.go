package goanalyzer

import (
	"fmt"
	"go/ast"
	"go/token"
	"go/types"
	"strconv"
	"strings"

	"github.com/joefeser/tracemap/src/go/internal/model"
	"github.com/joefeser/tracemap/src/go/internal/route"
	"github.com/joefeser/tracemap/src/go/internal/safety"
	"github.com/joefeser/tracemap/src/go/internal/sqlshape"
)

func emitCallAndBoundaryFacts(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	paramNames map[string]string,
	varPkgTypes map[string]string,
	callRule, tier, extID, extVer string,
	fileSemantic bool,
	res *AnalysisResult,
) {
	start, end := nodeLines(fset, call)
	projPtr := model.StrPtr(u.modFileRel)

	// Builtin new(T) -> ObjectCreated
	if ident, ok := call.Fun.(*ast.Ident); ok && ident.Name == "new" && len(call.Args) == 1 {
		createdDisp := exprTypeString(call.Args[0], u.info, fileSemantic)
		createdSymID := typeSymbolID(u.importPath, createdDisp)
		if fileSemantic && u.info != nil {
			if tv, ok := u.info.Types[call.Args[0]]; ok && tv.Type != nil {
				if named := unwrapNamed(tv.Type); named != nil && named.Obj() != nil {
					p := u.importPath
					if named.Obj().Pkg() != nil {
						p = named.Obj().Pkg().Path()
					}
					createdDisp = p + "." + named.Obj().Name()
					createdSymID = typeSymbolID(p, named.Obj().Name())
				}
			}
		}
		res.Facts = append(res.Facts, model.NewFact(
			manifest,
			model.FactObjectCreated,
			callRule,
			tier,
			model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
			projPtr,
			model.StrPtr(callerDisplay),
			model.StrPtr(createdDisp),
			model.StrPtr(createdDisp),
			safety.SanitizeProperties(map[string]string{
				"createdType":             createdDisp,
				"creationKind":            "builtin-new",
				"sourceSymbolId":          callerSymID,
				"sourceSymbolLanguage":    "go",
				"sourceSymbolKind":        "function",
				"sourceSymbolDisplayName": callerDisplay,
				"targetSymbolId":          createdSymID,
				"targetSymbolLanguage":    "go",
				"targetSymbolKind":        "type",
				"targetSymbolDisplayName": createdDisp,
			}),
		))
		return
	}

	resolved := resolveCallTarget(u, pf, call, fileSemantic)
	if resolved.isTypeConversion {
		return
	}

	if resolved.isDynamicFuncValue {
		res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("DynamicFunctionValueDispatch: %s at %s:%d", resolved.shortName, pf.item.RelativePath, start))
		res.Facts = append(res.Facts, model.NewFact(
			manifest,
			model.FactAnalysisGap,
			model.RuleAnalysisGap,
			model.Tier4Unknown,
			model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
			projPtr,
			model.StrPtr(callerDisplay),
			model.StrPtr(resolved.shortName),
			nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":    "dynamic-function-value-dispatch",
				"calleeExpr": resolved.shortName,
				"reason":     "function-value-target-not-statically-proven",
			}),
		))
		return
	}

	// Emit CallEdge
	if resolved.display != "" {
		callProps := map[string]string{
			"methodName":              resolved.shortName,
			"containingType":          resolved.containingType,
			"calleeContainingType":    resolved.containingType,
			"callKind":                resolved.callKind,
			"sourceSymbolId":          callerSymID,
			"sourceSymbolLanguage":    "go",
			"sourceSymbolKind":        "function",
			"sourceSymbolDisplayName": callerDisplay,
			"targetSymbolId":          resolved.symID,
			"targetSymbolLanguage":    "go",
			"targetSymbolKind":        resolved.symKind,
			"targetSymbolDisplayName": resolved.display,
		}
		if resolved.selectionReceiver != "" {
			callProps["selectionReceiver"] = resolved.selectionReceiver
		}
		if resolved.isInterfaceCall {
			callProps["dispatchKind"] = "interface"
		} else {
			callProps["dispatchKind"] = "direct"
		}
		res.Facts = append(res.Facts, model.NewFact(
			manifest,
			model.FactCallEdge,
			callRule,
			tier,
			model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
			projPtr,
			model.StrPtr(callerDisplay),
			model.StrPtr(resolved.display),
			model.StrPtr(resolved.shortName),
			safety.SanitizeProperties(callProps),
		))

		// Explicit Tier4Unknown gap for ambiguous interface method dispatch!
		if resolved.isInterfaceCall {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("AmbiguousInterfaceDispatch: %s at %s:%d", resolved.display, pf.item.RelativePath, start))
			res.Facts = append(res.Facts, model.NewFact(
				manifest,
				model.FactAnalysisGap,
				model.RuleAnalysisGap,
				model.Tier4Unknown,
				model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
				projPtr,
				model.StrPtr(callerDisplay),
				model.StrPtr(resolved.display),
				nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":         "ambiguous-interface-dispatch",
					"interfaceMethod": resolved.display,
					"interfaceType":   resolved.containingType,
					"reason":          "concrete-receiver-not-statically-proven",
				}),
			))
		}

		// Emit ArgumentPassed facts for direct arguments (never storing raw literals/secrets!)
		emitArgumentFlows(manifest, fset, u, pf, call, callerDisplay, callerSymID, paramNames, resolved, callRule, tier, extID, extVer, fileSemantic, res)
	}

	// Bounded enterprise boundary extractors
	checkHTTPBoundaries(manifest, fset, u, pf, call, callerDisplay, callerSymID, resolved, res)
	checkSQLBoundaries(manifest, fset, u, pf, call, callerDisplay, callerSymID, resolved, res)
	checkGRPCBoundaries(manifest, fset, u, pf, call, callerDisplay, callerSymID, resolved, res)
	checkConfigBoundaries(manifest, fset, u, pf, call, callerDisplay, callerSymID, resolved, res)
	checkMessageBoundaries(manifest, fset, u, pf, call, callerDisplay, callerSymID, varPkgTypes, resolved, fileSemantic, res)
}

type callResolution struct {
	pkgPath            string
	containingType     string
	shortName          string
	display            string
	symID              string
	symKind            string
	callKind           string
	selectionReceiver  string
	isInterfaceCall    bool
	isTypeConversion   bool
	isDynamicFuncValue bool
	sig                *types.Signature
}

func resolveCallTarget(u *packageUnit, pf *parsedGoFile, call *ast.CallExpr, fileSemantic bool) callResolution {
	if fileSemantic && u.info != nil {
		// Type conversions (e.g., ID("x"), []byte(s), (*T)(p)) are not function calls.
		if tv, ok := u.info.Types[call.Fun]; ok && tv.IsType() {
			return callResolution{isTypeConversion: true}
		}

		switch fun := call.Fun.(type) {
		case *ast.Ident:
			if obj, ok := u.info.Uses[fun]; ok && obj != nil {
				if _, isBuiltin := obj.(*types.Builtin); isBuiltin {
					return callResolution{}
				}
				if fn, ok := obj.(*types.Func); ok {
					pkgPath := u.importPath
					if fn.Pkg() != nil {
						pkgPath = fn.Pkg().Path()
					}
					sig, _ := fn.Type().(*types.Signature)
					return callResolution{
						pkgPath:        pkgPath,
						containingType: pkgPath,
						shortName:      fn.Name(),
						display:        pkgPath + "." + fn.Name(),
						symID:          funcSymbolID(pkgPath, fn.Name()),
						symKind:        "function",
						callKind:       "direct-function",
						sig:            sig,
					}
				}
			}
			// Function parameter or variable invocation — never fabricate a package-level function target!
			return callResolution{
				isDynamicFuncValue: true,
				shortName:          fun.Name,
			}

		case *ast.SelectorExpr:
			if sel, ok := u.info.Selections[fun]; ok && sel != nil {
				if fn, ok := sel.Obj().(*types.Func); ok {
					sig, _ := fn.Type().(*types.Signature)
					selRecv := sel.Recv()
					// Target identity MUST come from the declaring function's package and signature receiver,
					// NOT sel.Recv() (which differs for pointer-to-value-receiver calls and promoted embedded methods).
					declRecvType := selRecv
					if sig != nil && sig.Recv() != nil && sig.Recv().Type() != nil {
						declRecvType = sig.Recv().Type()
					}
					isIface := types.IsInterface(selRecv) || types.IsInterface(declRecvType)
					recvPkg := u.importPath
					if fn.Pkg() != nil {
						recvPkg = fn.Pkg().Path()
					}
					recvName := formatDeclaredReceiver(declRecvType, &recvPkg)
					selRecvPkg := u.importPath
					selRecvName := formatDeclaredReceiver(selRecv, &selRecvPkg)
					selRecvLabel := ""
					if selRecvName != recvName || selRecvPkg != recvPkg {
						selRecvLabel = selRecvPkg + "." + selRecvName
					}
					containing := recvPkg + "." + strings.TrimPrefix(recvName, "*")
					display := fmt.Sprintf("%s.(%s).%s", recvPkg, recvName, fn.Name())
					callKind := "direct-method"
					if isIface {
						callKind = "interface-method"
					}
					return callResolution{
						pkgPath:           recvPkg,
						containingType:    containing,
						shortName:         fn.Name(),
						display:           display,
						symID:             methodSymbolID(recvPkg, recvName, fn.Name()),
						symKind:           "method",
						callKind:          callKind,
						selectionReceiver: selRecvLabel,
						isInterfaceCall:   isIface,
						sig:               sig,
					}
				}
				// Field selection of a function-typed value (e.g., s.callback()).
				return callResolution{
					isDynamicFuncValue: true,
					shortName:          exprDisplay(fun),
				}
			}
			// Package-qualified function call: pkg.Func(...)
			if obj, ok := u.info.Uses[fun.Sel]; ok && obj != nil {
				if fn, ok := obj.(*types.Func); ok {
					pkgPath := ""
					if fn.Pkg() != nil {
						pkgPath = fn.Pkg().Path()
					}
					sig, _ := fn.Type().(*types.Signature)
					return callResolution{
						pkgPath:        pkgPath,
						containingType: pkgPath,
						shortName:      fn.Name(),
						display:        pkgPath + "." + fn.Name(),
						symID:          funcSymbolID(pkgPath, fn.Name()),
						symKind:        "function",
						callKind:       "qualified-function",
						sig:            sig,
					}
				}
			}
			// Package-level function variable (e.g., pkg.HandlerVar()).
			return callResolution{
				isDynamicFuncValue: true,
				shortName:          exprDisplay(fun),
			}

		default:
			// Closure literal, indexed function value, or call-returned function value.
			return callResolution{
				isDynamicFuncValue: true,
				shortName:          exprDisplay(call.Fun),
			}
		}
	}

	// Syntax fallback resolution (only when fileSemantic is false — never claims Tier1!)
	switch fun := call.Fun.(type) {
	case *ast.Ident:
		if isGoBuiltin(fun.Name) {
			return callResolution{}
		}
		return callResolution{
			pkgPath:        u.importPath,
			containingType: u.importPath,
			shortName:      fun.Name,
			display:        u.importPath + "." + fun.Name,
			symID:          funcSymbolID(u.importPath, fun.Name),
			symKind:        "function",
			callKind:       "syntax-function",
		}
	case *ast.SelectorExpr:
		if id, ok := fun.X.(*ast.Ident); ok {
			if impPath, isImp := pf.importAliases[id.Name]; isImp {
				return callResolution{
					pkgPath:        impPath,
					containingType: impPath,
					shortName:      fun.Sel.Name,
					display:        impPath + "." + fun.Sel.Name,
					symID:          funcSymbolID(impPath, fun.Sel.Name),
					symKind:        "function",
					callKind:       "syntax-qualified-function",
				}
			}
			recvDisp := id.Name
			return callResolution{
				pkgPath:        u.importPath,
				containingType: u.importPath + "." + recvDisp,
				shortName:      fun.Sel.Name,
				display:        fmt.Sprintf("%s.(%s).%s", u.importPath, recvDisp, fun.Sel.Name),
				symID:          methodSymbolID(u.importPath, recvDisp, fun.Sel.Name),
				symKind:        "method",
				callKind:       "syntax-method",
			}
		}
		return callResolution{
			pkgPath:        u.importPath,
			containingType: u.importPath,
			shortName:      fun.Sel.Name,
			display:        u.importPath + "." + fun.Sel.Name,
			symID:          funcSymbolID(u.importPath, fun.Sel.Name),
			symKind:        "method",
			callKind:       "syntax-selector",
		}
	}
	return callResolution{}
}

func emitArgumentFlows(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	paramNames map[string]string,
	resolved callResolution,
	callRule, tier, extID, extVer string,
	fileSemantic bool,
	res *AnalysisResult,
) {
	// Skip argument flow emission on sql.Open to ensure DSN arguments are never hashed or recorded.
	if resolved.pkgPath == "database/sql" && resolved.shortName == "Open" {
		return
	}
	start, end := nodeLines(fset, call)
	for i, arg := range call.Args {
		paramName := fmt.Sprintf("arg%d", i)
		paramType := ""
		paramSymID := resolved.symID + "::param:" + paramName
		if resolved.sig != nil && resolved.sig.Params() != nil {
			params := resolved.sig.Params()
			idx := i
			if idx >= params.Len() && resolved.sig.Variadic() && params.Len() > 0 {
				idx = params.Len() - 1
			}
			if idx < params.Len() {
				p := params.At(idx)
				if p.Name() != "" {
					paramName = p.Name()
				}
				if p.Type() != nil {
					paramType = p.Type().String()
				}
				paramSymID = resolved.symID + "::param:" + paramName
			}
		}

		argKind := "expression"
		argSymbol := ""
		argSymbolKind := ""
		argSymID := ""
		argType := exprTypeString(arg, u.info, fileSemantic)
		switch a := arg.(type) {
		case *ast.Ident:
			argKind = "identifier"
			argSymbol = a.Name
			if _, isParam := paramNames[a.Name]; isParam {
				argSymbolKind = "parameter"
			} else {
				argSymbolKind = "local"
			}
			argSymID = callerSymID + "::var:" + a.Name
		case *ast.BasicLit:
			argKind = "literal"
		case *ast.SelectorExpr:
			argKind = "selector"
			argSymbol = exprDisplay(a)
			argSymbolKind = "field"
		case *ast.CallExpr:
			argKind = "call"
		case *ast.FuncLit:
			argKind = "closure"
		}

		// Never persist raw literal values; store expression kind only (and hash only for non-secret identifiers).
		props := map[string]string{
			"callKind":                resolved.callKind,
			"parameterOrdinal":        strconv.Itoa(i),
			"parameterName":           paramName,
			"argumentOrdinal":         strconv.Itoa(i),
			"argumentExpressionKind":  argKind,
			"sourceSymbolId":          callerSymID,
			"sourceSymbolLanguage":    "go",
			"sourceSymbolKind":        "function",
			"sourceSymbolDisplayName": callerDisplay,
			"targetSymbolId":          resolved.symID,
			"targetSymbolLanguage":    "go",
			"targetSymbolKind":        resolved.symKind,
			"targetSymbolDisplayName": resolved.display,
			"parameterSymbolId":       paramSymID,
			"parameterSymbolLanguage": "go",
			"parameterSymbolKind":     "parameter",
			"parameterSymbolDisplayName": resolved.display + "(" + paramName + ")",
		}
		if paramType != "" {
			props["parameterType"] = paramType
		}
		if argSymbol != "" {
			props["argumentSymbol"] = argSymbol
			props["argumentSymbolKind"] = argSymbolKind
		}
		if argSymID != "" {
			props["argumentSymbolId"] = argSymID
			props["argumentSymbolLanguage"] = "go"
			props["argumentSymbolDisplayName"] = callerDisplay + "(" + argSymbol + ")"
		}
		if argType != "" && argType != "expr" {
			props["argumentType"] = argType
		}
		res.Facts = append(res.Facts, model.NewFact(
			manifest,
			model.FactArgumentPassed,
			callRule,
			tier,
			model.NewEvidence(pf.item.RelativePath, start, end, extID, extVer),
			model.StrPtr(u.modFileRel),
			model.StrPtr(callerDisplay),
			model.StrPtr(resolved.display),
			model.StrPtr(paramName),
			safety.SanitizeProperties(props),
		))
	}
}

func checkHTTPBoundaries(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	resolved callResolution,
	res *AnalysisResult,
) {
	if resolved.pkgPath != "net/http" {
		return
	}
	start, end := nodeLines(fset, call)
	projPtr := model.StrPtr(u.modFileRel)
	ev := model.NewEvidence(pf.item.RelativePath, start, end, "GoHttpBoundaryExtractor", model.ExtractorVersionBoundary)

	switch resolved.shortName {
	case "HandleFunc", "Handle":
		if len(call.Args) < 2 {
			return
		}
		rawPat, ok := staticStringExpr(call.Args[0], u.info)
		if !ok {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("DynamicHttpRoute: %s:%d", pf.item.RelativePath, start))
			res.Facts = append(res.Facts, model.NewFact(
				manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
				projPtr, model.StrPtr(callerDisplay), model.StrPtr("net/http."+resolved.shortName), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":       "dynamic-http-boundary",
					"boundaryRole":  "server-route",
					"registration":  resolved.shortName,
				}),
			))
			return
		}
		httpMethod, rawPath := route.ParseGoServeMuxPattern(rawPat)
		if httpMethod == "" {
			httpMethod = "ANY"
		}
		tpl, normKey := route.NormalizePathKey(rawPath)
		if safety.IsUnsafeRouteValue(tpl) || safety.IsUnsafeRouteValue(normKey) {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("UnsafeHttpRouteRedacted: %s:%d", pf.item.RelativePath, start))
			res.Facts = append(res.Facts, model.NewFact(
				manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
				projPtr, model.StrPtr(callerDisplay), model.StrPtr("net/http."+resolved.shortName), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":   "unsafe-http-route-redacted",
					"routeHash": model.SHA256Hex(rawPat, 32),
				}),
			))
			return
		}
		handlerSym := exprDisplay(call.Args[1])
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactHttpRouteBinding, model.RuleHttpServer, model.Tier2Structural, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr(normKey), model.StrPtr(normKey),
			safety.SanitizeProperties(map[string]string{
				"httpMethod":              httpMethod,
				"routeTemplate":           tpl,
				"normalizedPathTemplate":  tpl,
				"normalizedPathKey":       normKey,
				"handlerExpression":       handlerSym,
				"methodName":              resolved.shortName,
				"frameworkFamily":         "net/http",
				"sourceSymbolId":          callerSymID,
				"sourceSymbolLanguage":    "go",
				"sourceSymbolKind":        "function",
				"sourceSymbolDisplayName": callerDisplay,
			}),
		))

	case "Get", "Post", "PostForm", "Head", "NewRequest", "NewRequestWithContext":
		var method string
		var urlArg ast.Expr
		switch resolved.shortName {
		case "Get":
			method = "GET"
			if len(call.Args) >= 1 {
				urlArg = call.Args[0]
			}
		case "Post", "PostForm":
			method = "POST"
			if len(call.Args) >= 1 {
				urlArg = call.Args[0]
			}
		case "Head":
			method = "HEAD"
			if len(call.Args) >= 1 {
				urlArg = call.Args[0]
			}
		case "NewRequest":
			if len(call.Args) >= 2 {
				if m, ok := staticStringExpr(call.Args[0], u.info); ok {
					method = strings.ToUpper(m)
				} else {
					method = "UNKNOWN"
				}
				urlArg = call.Args[1]
			}
		case "NewRequestWithContext":
			if len(call.Args) >= 3 {
				if m, ok := staticStringExpr(call.Args[1], u.info); ok {
					method = strings.ToUpper(m)
				} else {
					method = "UNKNOWN"
				}
				urlArg = call.Args[2]
			}
		}
		if urlArg == nil {
			return
		}
		rawURL, ok := staticStringExpr(urlArg, u.info)
		if !ok {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("DynamicHttpClientUrl: %s:%d", pf.item.RelativePath, start))
			res.Facts = append(res.Facts, model.NewFact(
				manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
				projPtr, model.StrPtr(callerDisplay), model.StrPtr("net/http."+resolved.shortName), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":      "dynamic-http-boundary",
					"boundaryRole": "client-call",
					"httpMethod":   method,
					"methodName":   resolved.shortName,
				}),
			))
			return
		}
		// Never persist raw URLs (especially credentialed URLs) — extract path-only normalizedPathKey!
		hadCreds := safety.UnsafeCategory(rawURL) == "credential-url"
		tpl, normKey := route.NormalizePathKey(rawURL)
		if hadCreds || safety.IsUnsafeRouteValue(tpl) || safety.IsUnsafeRouteValue(normKey) {
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("UnsafeHttpClientUrlRedacted: %s:%d", pf.item.RelativePath, start))
			res.Facts = append(res.Facts, model.NewFact(
				manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
				projPtr, model.StrPtr(callerDisplay), model.StrPtr("net/http."+resolved.shortName), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":      "unsafe-http-url-redacted",
					"boundaryRole": "client-call",
					"httpMethod":   method,
				}),
			))
			return
		}
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactHttpCallDetected, model.RuleHttpClient, model.Tier2Structural, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr(normKey), model.StrPtr(normKey),
			safety.SanitizeProperties(map[string]string{
				"httpMethod":              method,
				"routeTemplate":           tpl,
				"normalizedPathTemplate":  tpl,
				"normalizedPathKey":       normKey,
				"methodName":              resolved.shortName,
				"frameworkFamily":         "net/http",
				"sourceSymbolId":          callerSymID,
				"sourceSymbolLanguage":    "go",
				"sourceSymbolKind":        "function",
				"sourceSymbolDisplayName": callerDisplay,
			}),
		))

	case "Do":
		// (*http.Client).Do(req) — request target is constructed elsewhere; emit bounded client boundary.
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactHttpCallDetected, model.RuleHttpClient, model.Tier2Structural, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr("net/http.Client.Do"), nil,
			safety.SanitizeProperties(map[string]string{
				"httpMethod":              "UNKNOWN",
				"methodName":              "Do",
				"frameworkFamily":         "net/http",
				"targetResolution":        "request-object",
				"sourceSymbolId":          callerSymID,
				"sourceSymbolLanguage":    "go",
				"sourceSymbolKind":        "function",
				"sourceSymbolDisplayName": callerDisplay,
			}),
		))
	}
}

func checkSQLBoundaries(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	resolved callResolution,
	res *AnalysisResult,
) {
	if resolved.pkgPath != "database/sql" {
		return
	}
	start, end := nodeLines(fset, call)
	projPtr := model.StrPtr(u.modFileRel)
	ev := model.NewEvidence(pf.item.RelativePath, start, end, "GoSqlBoundaryExtractor", model.ExtractorVersionBoundary)

	if resolved.shortName == "Open" {
		// Secret-safety boundary: NEVER inspect, store, hash, or log the DSN (call.Args[1])!
		driver := "dynamic"
		if len(call.Args) >= 1 {
			if d, ok := staticStringExpr(call.Args[0], u.info); ok && safety.UnsafeCategory(d) == "" {
				driver = d
			}
		}
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr("database/sql.Open"), nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":         "sql-connection-dsn-omitted",
				"driverName":      driver,
				"frameworkFamily": "unknown",
				"engineEvidence":  "unknown",
				"dsnRedacted":     "true",
			}),
		))
		return
	}

	var queryArgIdx int
	switch resolved.shortName {
	case "Query", "QueryRow", "Exec", "Prepare":
		queryArgIdx = 0
	case "QueryContext", "QueryRowContext", "ExecContext", "PrepareContext":
		queryArgIdx = 1
	default:
		return
	}
	if len(call.Args) <= queryArgIdx {
		return
	}
	rawSQL, ok := staticStringExpr(call.Args[queryArgIdx], u.info)
	if !ok {
		res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("DynamicSqlQuery: %s:%d", pf.item.RelativePath, start))
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr(resolved.display), nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":         "dynamic-sql-boundary",
				"sqlSourceKind":   "dynamic-boundary",
				"frameworkFamily": "unknown",
				"engineEvidence":  "unknown",
				"methodName":      resolved.shortName,
			}),
		))
		return
	}
	// Never emit raw SQL or secret-bearing literals; emit textHash + queryShapeHash only!
	textProps := map[string]string{
		"textHash":                sqlshape.TextHash(rawSQL),
		"textLength":              strconv.Itoa(len(rawSQL)),
		"sqlSourceKind":           "dbapi-execute",
		"frameworkFamily":         "unknown",
		"engineEvidence":          "unknown",
		"methodName":              resolved.shortName,
		"sourceSymbolId":          callerSymID,
		"sourceSymbolLanguage":    "go",
		"sourceSymbolKind":        "function",
		"sourceSymbolDisplayName": callerDisplay,
	}
	if op := sqlshape.OperationName(rawSQL); op != "" {
		textProps["operationName"] = op
	}
	res.Facts = append(res.Facts, model.NewFact(
		manifest, model.FactSqlTextUsed, model.RuleSqlDatabase, model.Tier2Structural, ev,
		projPtr, model.StrPtr(callerDisplay), model.StrPtr(callerDisplay), nil,
		safety.SanitizeProperties(textProps),
	))

	if sqlshape.IsSQLLike(rawSQL) {
		shapeProps := sqlshape.Properties(rawSQL, "dbapi-execute", "unknown", "unknown")
		shapeProps["methodName"] = resolved.shortName
		shapeProps["sourceSymbolId"] = callerSymID
		shapeProps["sourceSymbolLanguage"] = "go"
		shapeProps["sourceSymbolKind"] = "function"
		shapeProps["sourceSymbolDisplayName"] = callerDisplay
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactQueryPatternDetected, model.RuleSqlDatabase, model.Tier2Structural, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr(callerDisplay), model.StrPtr(shapeProps["tableName"]),
			safety.SanitizeProperties(shapeProps),
		))
	}
}

func checkGRPCBoundaries(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	resolved callResolution,
	res *AnalysisResult,
) {
	start, end := nodeLines(fset, call)
	projPtr := model.StrPtr(u.modFileRel)
	ev := model.NewEvidence(pf.item.RelativePath, start, end, "GoGrpcBoundaryExtractor", model.ExtractorVersionBoundary)

	isGrpcPkg := strings.Contains(resolved.pkgPath, "google.golang.org/grpc")
	if isGrpcPkg && (resolved.shortName == "NewServer") {
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactGrpcServiceRegistered, model.RuleGrpcSurface, model.Tier2Structural, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr("google.golang.org/grpc.Server"), nil,
			safety.SanitizeProperties(map[string]string{
				"surfaceOrigin":           "grpc-new-server",
				"methodName":              "NewServer",
				"sourceSymbolId":          callerSymID,
				"sourceSymbolLanguage":    "go",
				"sourceSymbolKind":        "function",
				"sourceSymbolDisplayName": callerDisplay,
			}),
		))
		return
	}

	if isGrpcPkg && (resolved.shortName == "Dial" || resolved.shortName == "DialContext" || resolved.shortName == "NewClient") {
		targetIdx := 0
		if resolved.shortName == "DialContext" {
			targetIdx = 1
		}
		if len(call.Args) > targetIdx {
			if target, ok := staticStringExpr(call.Args[targetIdx], u.info); ok {
				// Hash target so hostnames/credentials/local paths never leak.
				res.Facts = append(res.Facts, model.NewFact(
					manifest, model.FactGrpcClientDetected, model.RuleGrpcSurface, model.Tier2Structural, ev,
					projPtr, model.StrPtr(callerDisplay), model.StrPtr("grpc-client:"+model.SHA256Hex(target, 16)), nil,
					safety.SanitizeProperties(map[string]string{
						"methodName":              resolved.shortName,
						"targetHash":              model.SHA256Hex(target, 64),
						"targetIdentityStatus":    "hashed",
						"sourceSymbolId":          callerSymID,
						"sourceSymbolLanguage":    "go",
						"sourceSymbolKind":        "function",
						"sourceSymbolDisplayName": callerDisplay,
					}),
				))
				return
			}
		}
		res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("DynamicGrpcTarget: %s:%d", pf.item.RelativePath, start))
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr("google.golang.org/grpc."+resolved.shortName), nil,
			safety.SanitizeProperties(map[string]string{
				"gapKind":    "dynamic-grpc-boundary",
				"methodName": resolved.shortName,
			}),
		))
		return
	}

	// Register<Service>Server(grpcServer, impl)
	if strings.HasPrefix(resolved.shortName, "Register") && strings.HasSuffix(resolved.shortName, "Server") && len(call.Args) >= 2 {
		serviceName := strings.TrimSuffix(strings.TrimPrefix(resolved.shortName, "Register"), "Server")
		if serviceName != "" {
			res.Facts = append(res.Facts, model.NewFact(
				manifest, model.FactGrpcServiceRegistered, model.RuleGrpcSurface, model.Tier2Structural, ev,
				projPtr, model.StrPtr(callerDisplay), model.StrPtr(serviceName), model.StrPtr(serviceName),
				safety.SanitizeProperties(map[string]string{
					"serviceName":             serviceName,
					"registrationFunction":    resolved.display,
					"surfaceOrigin":           "go-register-server-call",
					"sourceSymbolId":          callerSymID,
					"sourceSymbolLanguage":    "go",
					"sourceSymbolKind":        "function",
					"sourceSymbolDisplayName": callerDisplay,
				}),
			))
		}
	}
}

func checkConfigBoundaries(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	resolved callResolution,
	res *AnalysisResult,
) {
	if resolved.pkgPath != "os" || (resolved.shortName != "Getenv" && resolved.shortName != "LookupEnv") {
		return
	}
	if len(call.Args) < 1 {
		return
	}
	start, end := nodeLines(fset, call)
	projPtr := model.StrPtr(u.modFileRel)
	ev := model.NewEvidence(pf.item.RelativePath, start, end, "GoConfigBoundaryExtractor", model.ExtractorVersionBoundary)

	keyName, ok := staticStringExpr(call.Args[0], u.info)
	if !ok || strings.TrimSpace(keyName) == "" {
		return
	}
	if safety.UnsafeCategory(keyName) != "" {
		return
	}
	res.Facts = append(res.Facts, model.NewFact(
		manifest, model.FactConfigKeyDeclared, model.RuleConfigSurface, model.Tier2Structural, ev,
		projPtr, model.StrPtr(callerDisplay), model.StrPtr(keyName), model.StrPtr(keyName),
		safety.SanitizeProperties(map[string]string{
			"keyPath":                 keyName,
			"name":                    keyName,
			"configOrigin":            "os-env",
			"methodName":              resolved.shortName,
			"sourceSymbolId":          callerSymID,
			"sourceSymbolLanguage":    "go",
			"sourceSymbolKind":        "function",
			"sourceSymbolDisplayName": callerDisplay,
		}),
	))
}

func formatDeclaredReceiver(recvType types.Type, pkgPathOut *string) string {
	if recvType == nil {
		return "unknown"
	}
	if named := unwrapNamed(recvType); named != nil && named.Obj() != nil {
		if named.Obj().Pkg() != nil {
			*pkgPathOut = named.Obj().Pkg().Path()
		}
		prefix := ""
		if _, isPtr := recvType.(*types.Pointer); isPtr {
			prefix = "*"
		}
		return prefix + named.Obj().Name()
	}
	return recvType.String()
}

func checkMessageBoundaries(
	manifest model.ScanManifest,
	fset *token.FileSet,
	u *packageUnit,
	pf *parsedGoFile,
	call *ast.CallExpr,
	callerDisplay, callerSymID string,
	varPkgTypes map[string]string,
	resolved callResolution,
	fileSemantic bool,
	res *AnalysisResult,
) {
	// Resolve broker provenance strictly from the call's own callee/receiver, never from unrelated file imports.
	brokerPkg := ""
	unprovenSyntaxReceiver := false
	if fileSemantic {
		brokerPkg = resolved.pkgPath
	} else if sel, ok := call.Fun.(*ast.SelectorExpr); ok {
		if id, isIdent := sel.X.(*ast.Ident); isIdent {
			if imp, isImp := pf.importAliases[id.Name]; isImp {
				brokerPkg = imp
			} else if knownPkg, hasProvenance := varPkgTypes[id.Name]; hasProvenance {
				brokerPkg = knownPkg
			} else {
				unprovenSyntaxReceiver = true
			}
		} else {
			unprovenSyntaxReceiver = true
		}
	}

	family, feature, direction, opKind, surfaceKind, destArgIdx := matchBrokerOperation(brokerPkg, resolved.shortName)
	start, end := nodeLines(fset, call)
	projPtr := model.StrPtr(u.modFileRel)
	ev := model.NewEvidence(pf.item.RelativePath, start, end, "GoMessageBoundaryExtractor", model.ExtractorVersionBoundary)

	if family == "" || direction == "" {
		// If syntax fallback saw a broker-named method on an unproven receiver in a file that imports a broker SDK,
		// emit an explicit Tier4Unknown provenance gap instead of guessing a broker family.
		if unprovenSyntaxReceiver && isBrokerMethodName(resolved.shortName) && fileImportsAnyBroker(pf.importAliases) {
			metaHash := model.SHA256Hex(strings.Join([]string{"unknown", "unknown", "unknown", resolved.shortName, "message-unknown"}, "|"), 64)
			res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("GoMessageSurfaceUnprovenReceiver: %s:%d (%s)", pf.item.RelativePath, start, resolved.shortName))
			res.Facts = append(res.Facts, model.NewFact(
				manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
				projPtr, model.StrPtr(callerDisplay), model.StrPtr(resolved.shortName), nil,
				safety.SanitizeProperties(map[string]string{
					"gapKind":                   "message-surface",
					"gapReason":                 "unproven-receiver-provenance",
					"frameworkFamily":           "unknown",
					"frameworkFeature":          "unknown",
					"operationDirection":        "unknown",
					"operationKind":             resolved.shortName,
					"surfaceKind":               "message-unknown",
					"destinationIdentityStatus": "unknown",
					"safeMetadataHash":          metaHash,
				}),
			))
		}
		return
	}

	metaHash := model.SHA256Hex(strings.Join([]string{family, feature, direction, opKind, surfaceKind}, "|"), 64)
	status := "dynamic"
	safeKey := ""
	destHash := ""

	if destArgIdx >= 0 && len(call.Args) > destArgIdx {
		if rawDest, ok := staticStringExpr(call.Args[destArgIdx], u.info); ok {
			status, safeKey, destHash = safety.ClassifyDestination(rawDest)
		}
	}

	if status == "dynamic" || status == "unknown" || status == "unsafe-omitted" {
		res.KnownGaps = append(res.KnownGaps, fmt.Sprintf("GoMessageSurfaceGap: %s:%d (%s)", pf.item.RelativePath, start, status))
		props := map[string]string{
			"gapKind":                   "message-surface",
			"gapReason":                 status + "-destination",
			"frameworkFamily":           family,
			"frameworkFeature":          feature,
			"operationDirection":        direction,
			"operationKind":             opKind,
			"surfaceKind":               surfaceKind,
			"destinationIdentityStatus": status,
			"safeMetadataHash":          metaHash,
		}
		if destHash != "" {
			props["destinationHash"] = destHash
		}
		res.Facts = append(res.Facts, model.NewFact(
			manifest, model.FactAnalysisGap, model.RuleAnalysisGap, model.Tier4Unknown, ev,
			projPtr, model.StrPtr(callerDisplay), model.StrPtr(family+":"+opKind), nil,
			safety.SanitizeProperties(props),
		))
		return
	}

	destIdentity := safeKey
	if destIdentity == "" {
		destIdentity = destHash
	}
	stableKey := "msg-" + model.SHA256Hex(strings.Join([]string{
		"message-surface/v1",
		manifest.RepoName,
		"go",
		surfaceKind,
		family,
		direction,
		opKind,
		status,
		destIdentity,
		metaHash,
	}, "|"), 32)

	factType := model.FactMessageBindingDeclared
	roleProp := ""
	switch direction {
	case "publish":
		factType = model.FactMessagePublisherSurface
		roleProp = "publisherSymbolId"
	case "consume":
		factType = model.FactMessageConsumerSurface
		roleProp = "handlerSymbolId"
	}

	props := map[string]string{
		"frameworkFamily":           family,
		"frameworkFeature":          feature,
		"operationDirection":        direction,
		"operationKind":             opKind,
		"surfaceKind":               surfaceKind,
		"destinationIdentityStatus": status,
		"destinationHash":           destHash,
		"safeMetadataHash":          metaHash,
		"stableMessageSurfaceKey":   stableKey,
	}
	if safeKey != "" {
		props["normalizedDestinationKey"] = safeKey
	}
	if roleProp != "" {
		props[roleProp] = callerSymID
	}

	target := safeKey
	if target == "" {
		target = "hash:" + destHash[:16]
	}
	res.Facts = append(res.Facts, model.NewFact(
		manifest, factType, model.RuleMessageSurface, model.Tier2Structural, ev,
		projPtr, model.StrPtr(callerDisplay), model.StrPtr(target), model.StrPtr(target),
		safety.SanitizeProperties(props),
	))
}

// staticStringExpr resolves compile-time constant strings (literals, + concatenation of literals,
// or compiler-resolved constant identifiers via go/types). Never evaluates runtime variables.
func staticStringExpr(expr ast.Expr, info *types.Info) (string, bool) {
	if info != nil {
		if tv, ok := info.Types[expr]; ok && tv.Value != nil {
			if s := tv.Value.ExactString(); strings.HasPrefix(s, `"`) {
				if unq, err := strconv.Unquote(s); err == nil {
					return unq, true
				}
			}
		}
	}
	switch e := expr.(type) {
	case *ast.BasicLit:
		if e.Kind == token.STRING {
			if unq, err := strconv.Unquote(e.Value); err == nil {
				return unq, true
			}
		}
	case *ast.BinaryExpr:
		if e.Op == token.ADD {
			l, lok := staticStringExpr(e.X, info)
			r, rok := staticStringExpr(e.Y, info)
			if lok && rok {
				return l + r, true
			}
		}
	case *ast.ParenExpr:
		return staticStringExpr(e.X, info)
	}
	return "", false
}

func matchBrokerOperation(pkgPath, methodName string) (family, feature, direction, opKind, surfaceKind string, destArgIdx int) {
	destArgIdx = -1
	switch {
	case strings.Contains(pkgPath, "nats-io/nats.go"):
		family, feature = "nats", "nats.go"
		switch methodName {
		case "Publish", "PublishMsg", "PublishRequest":
			direction, opKind, surfaceKind, destArgIdx = "publish", "publish", "message-topic", 0
		case "Subscribe", "QueueSubscribe", "SubscribeSync":
			direction, opKind, surfaceKind, destArgIdx = "consume", "subscribe", "message-subscription", 0
		}
	case strings.Contains(pkgPath, "rabbitmq/amqp091-go") || strings.Contains(pkgPath, "streadway/amqp"):
		family, feature = "amqp", "amqp091-go"
		switch methodName {
		case "Publish", "PublishWithContext":
			direction, opKind, surfaceKind = "publish", "publish", "message-exchange"
			destArgIdx = 0
			if methodName == "PublishWithContext" {
				destArgIdx = 1
			}
		case "Consume", "ConsumeWithContext":
			direction, opKind, surfaceKind = "consume", "consume", "message-queue"
			destArgIdx = 0
			if methodName == "ConsumeWithContext" {
				destArgIdx = 1
			}
		case "QueueDeclare":
			direction, opKind, surfaceKind, destArgIdx = "declare", "declare", "message-queue", 0
		}
	case strings.Contains(pkgPath, "IBM/sarama") || strings.Contains(pkgPath, "Shopify/sarama") || strings.Contains(pkgPath, "segmentio/kafka-go"):
		family, feature = "kafka", "kafka-go"
		switch methodName {
		case "SendMessage", "WriteMessages":
			direction, opKind, surfaceKind, destArgIdx = "publish", "produce", "message-topic", -1
		case "ConsumePartition", "ReadMessage":
			direction, opKind, surfaceKind, destArgIdx = "consume", "consume", "message-topic", 0
		}
	case strings.Contains(pkgPath, "cloud.google.com/go/pubsub"):
		family, feature = "gcp-pubsub", "cloud.google.com/go/pubsub"
		switch methodName {
		case "Topic":
			direction, opKind, surfaceKind, destArgIdx = "bind", "bind-topic", "message-topic", 0
		case "Subscription":
			direction, opKind, surfaceKind, destArgIdx = "bind", "bind-subscription", "message-subscription", 0
		}
	case strings.Contains(pkgPath, "aws-sdk-go-v2/service/sqs"):
		family, feature = "aws-sqs", "aws-sdk-go-v2/service/sqs"
		switch methodName {
		case "SendMessage":
			direction, opKind, surfaceKind, destArgIdx = "publish", "send", "message-queue", -1
		case "ReceiveMessage":
			direction, opKind, surfaceKind, destArgIdx = "consume", "receive", "message-queue", -1
		}
	}
	return
}

func isBrokerMethodName(name string) bool {
	switch name {
	case "Publish", "PublishMsg", "PublishRequest", "PublishWithContext",
		"Subscribe", "QueueSubscribe", "SubscribeSync",
		"Consume", "ConsumeWithContext", "QueueDeclare",
		"SendMessage", "WriteMessages", "ConsumePartition", "ReadMessage", "ReceiveMessage":
		return true
	}
	return false
}

func fileImportsAnyBroker(importAliases map[string]string) bool {
	for _, imp := range importAliases {
		if strings.Contains(imp, "nats-io/nats.go") ||
			strings.Contains(imp, "rabbitmq/amqp091-go") ||
			strings.Contains(imp, "streadway/amqp") ||
			strings.Contains(imp, "IBM/sarama") ||
			strings.Contains(imp, "Shopify/sarama") ||
			strings.Contains(imp, "segmentio/kafka-go") ||
			strings.Contains(imp, "cloud.google.com/go/pubsub") ||
			strings.Contains(imp, "aws-sdk-go-v2/service/sqs") {
			return true
		}
	}
	return false
}

func isGoBuiltin(name string) bool {
	switch name {
	case "append", "cap", "clear", "close", "complex", "copy", "delete", "imag",
		"len", "make", "max", "min", "new", "panic", "print", "println", "real", "recover":
		return true
	}
	return false
}
