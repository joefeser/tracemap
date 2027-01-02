package safety

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestRedactionCorpusParity(t *testing.T) {
	corpusPath := filepath.Join("..", "..", "..", "..", "contracts", "artifacts", "redaction-corpus.v1.json")
	data, err := os.ReadFile(corpusPath)
	if err != nil {
		t.Fatalf("read redaction corpus: %v", err)
	}
	var corpus struct {
		Unsafe []struct {
			Category string   `json:"category"`
			Value    string   `json:"value"`
			Segments []string `json:"segments"`
		} `json:"unsafe"`
		Safe []string `json:"safe"`
	}
	if err := json.Unmarshal(data, &corpus); err != nil {
		t.Fatalf("parse redaction corpus: %v", err)
	}
	for _, item := range corpus.Unsafe {
		val := item.Value
		if val == "" {
			val = strings.Join(item.Segments, "")
		}
		if got := UnsafeCategory(val); got != item.Category {
			t.Fatalf("UnsafeCategory(%q) = %q, want %q", val, got, item.Category)
		}
	}
	for _, val := range corpus.Safe {
		if got := UnsafeCategory(val); got != "" {
			t.Fatalf("UnsafeCategory(%q) = %q, want empty (safe)", val, got)
		}
	}
}

func TestDestinationAndPropertySanitization(t *testing.T) {
	status, key, hash := ClassifyDestination("orders.created")
	if status != "static" || key != "orders.created" || len(hash) != 64 {
		t.Fatalf("unexpected static destination: status=%q key=%q hashLen=%d", status, key, len(hash))
	}

	status, key, hash = ClassifyDestination("amqp://admin:secret@broker.invalid/orders")
	if status != "unsafe-omitted" || key != "" || len(hash) != 64 {
		t.Fatalf("expected unsafe-omitted for credentialed broker URL, got status=%q key=%q", status, key)
	}

	cleaned := SanitizeProperties(map[string]string{
		"safeKey":  "orders",
		"dsn":      "Server=db;User Id=admin;Password=supersecret",
		"routeKey": "/api/orders",
	})
	if cleaned["safeKey"] != "orders" {
		t.Fatalf("safe property unexpectedly modified")
	}
	if _, exists := cleaned["dsn"]; exists {
		t.Fatalf("unsafe connection string was not redacted")
	}
	if cleaned["dsnRedacted"] != "true" || len(cleaned["dsnHash"]) != 32 {
		t.Fatalf("expected dsnRedacted + 32-hex dsnHash, got %+v", cleaned)
	}
}
