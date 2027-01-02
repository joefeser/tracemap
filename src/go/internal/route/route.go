package route

import (
	"net/url"
	"regexp"
	"strings"
)

var (
	paramRe         = regexp.MustCompile(`\{[^}/]+\}|<[^>/]+>|:[A-Za-z_][A-Za-z0-9_]*`)
	multiSlashRe    = regexp.MustCompile(`/+`)
	validHTTPMethod = map[string]struct{}{
		"GET": {}, "POST": {}, "PUT": {}, "PATCH": {}, "DELETE": {}, "HEAD": {}, "OPTIONS": {},
	}
)

// ParseGoServeMuxPattern splits a Go 1.22+ ServeMux pattern such as "GET /api/orders/{id}"
// or "POST example.com/api/orders" into (httpMethod, rawPath).
func ParseGoServeMuxPattern(pattern string) (method string, rawPath string) {
	trimmed := strings.TrimSpace(pattern)
	if trimmed == "" {
		return "", ""
	}
	if first, rest, ok := strings.Cut(trimmed, " "); ok {
		upper := strings.ToUpper(strings.TrimSpace(first))
		if _, valid := validHTTPMethod[upper]; valid {
			method = upper
			trimmed = strings.TrimSpace(rest)
		}
	}
	// Go 1.22 ServeMux allows optional host prefix before first '/': "example.com/api/orders"
	if !strings.HasPrefix(trimmed, "/") && !strings.Contains(trimmed, "://") {
		if idx := strings.Index(trimmed, "/"); idx >= 0 {
			trimmed = trimmed[idx:]
		}
	}
	return method, trimmed
}

// NormalizePathKey extracts path-only template and normalizedPathKey matching
// docs/LANGUAGE_ADAPTER_CONTRACT.md. Scheme, credentials, host, port, query, and fragment are removed.
func NormalizePathKey(raw string) (template string, key string) {
	value := strings.TrimSpace(raw)
	if value == "" {
		return "/", "/"
	}
	if strings.Contains(value, "://") {
		if parsed, err := url.Parse(value); err == nil {
			value = parsed.Path
			if value == "" {
				value = "/"
			}
		} else {
			// Fallback: drop scheme://authority safely
			if idx := strings.Index(value, "://"); idx >= 0 {
				rest := value[idx+3:]
				if slash := strings.Index(rest, "/"); slash >= 0 {
					value = rest[slash:]
				} else {
					value = "/"
				}
			}
		}
	}
	if idx := strings.IndexAny(value, "?#"); idx >= 0 {
		value = value[:idx]
	}
	if !strings.HasPrefix(value, "/") {
		value = "/" + value
	}
	value = multiSlashRe.ReplaceAllString(value, "/")
	if len(value) > 1 && strings.HasSuffix(value, "/") {
		value = strings.TrimSuffix(value, "/")
	}
	template = paramRe.ReplaceAllStringFunc(value, normalizeTemplateParam)
	key = strings.ToLower(paramRe.ReplaceAllString(value, "{}"))
	return template, key
}

func normalizeTemplateParam(token string) string {
	inner := strings.Trim(token, "{}<>:")
	inner = strings.TrimSuffix(inner, "...")
	if idx := strings.LastIndex(inner, ":"); idx >= 0 {
		inner = inner[idx+1:]
	}
	if inner == "" {
		return "{}"
	}
	return "{" + inner + "}"
}
