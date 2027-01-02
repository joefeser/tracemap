"""Check a completed scan of samples/webforms-reading-room against its source landmarks."""
import json
import sys
from pathlib import Path


def verify(scan):
    manifest = json.loads((scan / "scan-manifest.json").read_text())
    facts = [json.loads(line) for line in (scan / "facts.ndjson").read_text().splitlines()]
    if manifest["buildStatus"] != "Succeeded":
        raise ValueError("The sample requires a successful semantic build")

    def rows(kind, rule, location):
        matches = [f for f in facts if f["factType"] == kind and f["ruleId"] == rule
                   and f["evidence"]["filePath"] == location and f["commitSha"] == manifest["commitSha"]
                   and f["scanId"] == manifest["scanId"]]
        if not matches:
            raise ValueError(f"Missing {kind} from {location} under {rule}")
        return matches

    for action, path in [("Declared", "BundleConfig.vb"), ("Member", "BundleConfig.vb"), ("Reference", "Shelves.aspx")]:
        rows(f"WebFormsScriptBundle{action}Candidate", "legacy.webforms.script-bundles.v1", path)

    requests = rows("WebFormsClientHttpRequestCandidate", "legacy.webforms.inline-client-http-request.v1", "Shelves.aspx")
    request_ids = {f["factId"] for f in requests if f["properties"]["httpMethod"] == "POST"
                   and f["properties"]["endpointName"] == "PreviewOrder.ashx"
                   and set(f["properties"]["callbackKinds"].split(",")) == {"success", "error"}}
    bindings = rows("WebFormsClientEventBindingCandidate", "legacy.webforms.inline-client-behavior.v1", "Shelves.aspx")
    sortable_ids = {f["factId"] for f in bindings if f["properties"].get("clientEventName") == "sortable:update"
                    and f["properties"].get("selectorTarget") == "shelf-list"
                    and f["properties"].get("serverExpressionValues") == "unknown"}
    if not any(f["factId"] in request_ids and f["properties"].get("clientEventName") == "sortable:update"
               and sortable_ids.intersection(f["properties"]["supportingFactIds"].split(",")) for f in requests):
        raise ValueError("Missing sortable update registration linked to the inline POST")
    handlers = rows("WebFormsHandlerResolved", "legacy.webforms.client-http-handler-resolution.v1", "PreviewOrder.vb")
    if not any(f["evidenceTier"] == "Tier1Semantic" and f["properties"]["clientHttpRequestFactId"] in request_ids
               and f["properties"]["handlerName"] == "ProcessRequest" for f in handlers):
        raise ValueError("Missing semantic link from the inline POST to PreviewOrder.ProcessRequest")

    dll = "bin/Debug/net48/ReadingRoom.dll"
    bodies = rows("ManagedIlBodyDeclared", "dotnet.compiled.il-body.v1", dll)
    for method in ["get_ShelfMarkup", "AddHeading", "OnPreRender", "RegisterHint"]:
        if not any(f":{method}|" in f["targetSymbol"] for f in bodies):
            raise ValueError(f"Missing compiled body for {method}")
    calls = rows("ManagedIlCallObserved", "dotnet.compiled.il-call.v1", dll)
    if not any(":RegisterHint|" in f["targetSymbol"] and ":RegisterStartupScript|" in f["targetSymbol"] for f in calls):
        raise ValueError("Missing startup-script call in RegisterHint")
    print(f"Reading room baseline passed for {manifest['commitSha']} ({len(facts)} facts)")


if __name__ == "__main__":
    verify(Path(sys.argv[1]))
