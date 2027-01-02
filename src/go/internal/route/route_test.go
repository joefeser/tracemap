package route

import "testing"

func TestParseAndNormalizeRoutes(t *testing.T) {
	method, path := ParseGoServeMuxPattern("GET /api/Orders/{id}")
	if method != "GET" || path != "/api/Orders/{id}" {
		t.Fatalf("unexpected ServeMux split: method=%q path=%q", method, path)
	}
	tpl, key := NormalizePathKey(path)
	if tpl != "/api/Orders/{id}" || key != "/api/orders/{}" {
		t.Fatalf("unexpected normalization: tpl=%q key=%q", tpl, key)
	}

	// Strip scheme, host, port, query, and fragment
	tpl2, key2 := NormalizePathKey("https://api.example.invalid:8443/api/v1/Items/{itemId}/?sort=asc#top")
	if tpl2 != "/api/v1/Items/{itemId}" || key2 != "/api/v1/items/{}" {
		t.Fatalf("unexpected URL normalization: tpl=%q key=%q", tpl2, key2)
	}

	// Wildcard Go 1.22 ServeMux parameter {rest...}
	method3, path3 := ParseGoServeMuxPattern("POST example.com/api/files/{rest...}")
	if method3 != "POST" || path3 != "/api/files/{rest...}" {
		t.Fatalf("unexpected host+wildcard split: method=%q path=%q", method3, path3)
	}
	tpl3, key3 := NormalizePathKey(path3)
	if tpl3 != "/api/files/{rest}" || key3 != "/api/files/{}" {
		t.Fatalf("unexpected wildcard normalization: tpl=%q key=%q", tpl3, key3)
	}
}
