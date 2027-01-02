package safety

import (
	"net/url"
	"regexp"
	"strings"

	"github.com/joefeser/tracemap/src/go/internal/model"
)

var (
	unixPathRe         = regexp.MustCompile(`(?i)(?:^|[\s='"])/(?:Users|home|opt|var|srv|app|mnt|private|tmp)/`)
	embeddedPathRe     = regexp.MustCompile(`(?i)(?:[a-z]:[\\/]|\\\\|/(?:users|home|opt|var|srv|app|mnt|private|tmp)/)`)
	windowsPathRe      = regexp.MustCompile(`(?i)(?:^|[^A-Za-z0-9])[A-Za-z]:\\(?:Users|home|opt|var|srv|app|mnt|private|tmp)\\`)
	credentialURLRe    = regexp.MustCompile(`(?i)\b[a-z][a-z0-9+.-]*://[^\s/@:]+:[^\s/@]+@`)
	connectionStringRe = regexp.MustCompile(`(?i)(?:^|[;\s])(?:password|pwd|user\s*id|uid)\s*=`)
	privateKeyRe       = regexp.MustCompile(`-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----`)
	safeDestinationRe  = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$`)
	secretTokenHintRe  = regexp.MustCompile(`(?i)(?:password|passwd|secret|token|apikey|api_key|private[_-]?key|credential|dsn)`)
)

// UnsafeCategory classifies unsafe values matching contracts/artifacts/redaction-corpus.v1.json
// and scripts/validate-adapter-artifacts.py.
func UnsafeCategory(value string) string {
	if unixPathRe.MatchString(value) || windowsPathRe.MatchString(value) {
		return "local-absolute-path"
	}
	if credentialURLRe.MatchString(value) {
		return "credential-url"
	}
	if connectionStringRe.MatchString(value) {
		return "connection-string"
	}
	if privateKeyRe.MatchString(value) {
		return "private-key"
	}
	return ""
}

// IsUnsafeRouteValue detects both standard unsafe categories and embedded local-path segments
// matching validate-adapter-artifacts.py ROUTE_FIELDS rules.
func IsUnsafeRouteValue(value string) bool {
	return UnsafeCategory(value) != "" || embeddedPathRe.MatchString(value)
}

// StripURLCredentials strips userinfo from a remote URL if present so remotes never carry credentials.
func StripURLCredentials(raw string) string {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" {
		return ""
	}
	if UnsafeCategory(trimmed) == "local-absolute-path" {
		return ""
	}
	if strings.Contains(trimmed, "://") {
		parsed, err := url.Parse(trimmed)
		if err == nil {
			parsed.User = nil
			cleaned := parsed.String()
			if UnsafeCategory(cleaned) != "" {
				return ""
			}
			return cleaned
		}
		return ""
	}
	if UnsafeCategory(trimmed) != "" {
		return ""
	}
	return trimmed
}

// ClassifyDestination returns (status, normalizedSafeKey, fullSHA256Hash) according to the
// shared message-surface contract in docs/LANGUAGE_ADAPTER_CONTRACT.md.
func ClassifyDestination(raw string) (status string, safeKey string, fullHash string) {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" {
		return "unknown", "", ""
	}
	fullHash = model.SHA256Hex(trimmed, 64)
	if UnsafeCategory(trimmed) != "" || embeddedPathRe.MatchString(trimmed) || strings.Contains(trimmed, "://") || secretTokenHintRe.MatchString(trimmed) {
		return "unsafe-omitted", "", fullHash
	}
	if !safeDestinationRe.MatchString(trimmed) {
		return "hashed", "", fullHash
	}
	return "static", strings.ToLower(trimmed), fullHash
}

// SanitizeProperties ensures no unsafe value (local paths, credentials, connection strings,
// private keys) can ever be persisted into a CodeFact's properties.
func SanitizeProperties(props map[string]string) map[string]string {
	out := make(map[string]string, len(props))
	for k, v := range props {
		if UnsafeCategory(k) != "" {
			continue
		}
		if UnsafeCategory(v) != "" {
			out[k+"Hash"] = model.SHA256Hex(v, 32)
			out[k+"Redacted"] = "true"
			continue
		}
		if (k == "routeTemplate" || k == "normalizedPathTemplate" || k == "normalizedPathKey") && IsUnsafeRouteValue(v) {
			out[k+"Hash"] = model.SHA256Hex(v, 32)
			out[k+"Redacted"] = "true"
			continue
		}
		out[k] = v
	}
	return out
}

// SanitizeMessage strips any unsafe token from diagnostic/log strings.
func SanitizeMessage(msg string) string {
	if UnsafeCategory(msg) != "" {
		return "redacted:" + model.SHA256Hex(msg, 16)
	}
	return msg
}
