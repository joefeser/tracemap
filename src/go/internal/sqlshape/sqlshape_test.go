package sqlshape

import "testing"

func TestExtractShapesAndHashes(t *testing.T) {
	q1 := "SELECT o.id, o.status AS order_status FROM orders o JOIN customers c ON c.id = o.customer_id WHERE o.status = 'open';"
	q2 := "-- comment\nSELECT o.id, o.status AS order_status FROM orders o JOIN customers c ON c.id = o.customer_id WHERE o.status = 'closed' /* trailing */"

	s1 := Extract(q1)
	s2 := Extract(q2)
	if s1.OperationName != "SELECT" {
		t.Fatalf("expected SELECT, got %q", s1.OperationName)
	}
	if s1.PrimaryTable() != "orders" {
		t.Fatalf("expected primary table orders, got %q", s1.PrimaryTable())
	}
	if len(s1.TableNames) != 2 || s1.TableNames[1] != "customers" {
		t.Fatalf("expected [orders customers], got %v", s1.TableNames)
	}
	if s1.QueryShapeHash != s2.QueryShapeHash {
		t.Fatalf("expected identical queryShapeHash after comment/string masking: %s vs %s", s1.QueryShapeHash, s2.QueryShapeHash)
	}
	if TextHash(q1) == TextHash(q2) {
		t.Fatalf("expected distinct textHash for distinct raw SQL strings")
	}
	if len(s1.QueryShapeHash) != 32 || len(TextHash(q1)) != 32 {
		t.Fatalf("expected 32-hex hashes")
	}

	// CTE WITH text: SQL-like, empty operationName, valid shape hash.
	cte := "WITH recent AS (SELECT id FROM orders) SELECT id FROM recent"
	if !IsSQLLike(cte) {
		t.Fatalf("expected WITH CTE to be SQL-like")
	}
	if OperationName(cte) != "" {
		t.Fatalf("expected empty operationName for WITH CTE, got %q", OperationName(cte))
	}
	cteShape := Extract(cte)
	if cteShape.OperationName != "" || cteShape.QueryShapeHash == "" {
		t.Fatalf("unexpected CTE shape: %+v", cteShape)
	}

	// CALL/EXEC should not put routine name in tableNames.
	callShape := Extract("CALL archive_orders('2026-01-01')")
	if callShape.OperationName != "CALL" || len(callShape.TableNames) != 0 {
		t.Fatalf("unexpected CALL shape: %+v", callShape)
	}

	// Subquery FROM should not leak into top-level SELECT tables.
	subShape := Extract("SELECT id FROM orders WHERE id IN (SELECT order_id FROM audit_log)")
	if len(subShape.TableNames) != 1 || subShape.TableNames[0] != "orders" {
		t.Fatalf("expected only top-level table [orders], got %v", subShape.TableNames)
	}
}
