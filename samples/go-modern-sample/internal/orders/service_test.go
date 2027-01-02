package orders

import (
	"context"
	"testing"
)

func TestServiceProcess(t *testing.T) {
	store := NewSQLOrderStore(nil)
	svc := NewService(store)
	order, err := svc.Process(context.Background(), "ord-test")
	if err != nil || order.ID != "ord-test" {
		t.Fatalf("unexpected order result: %+v %v", order, err)
	}
}
