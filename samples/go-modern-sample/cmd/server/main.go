package main

import (
	"context"
	"database/sql"
	"net/http"
	"os"

	"example.com/tracemap-go-sample/internal/billing"
	"example.com/tracemap-go-sample/internal/events"
	"example.com/tracemap-go-sample/internal/orders"
)

func main() {
	port := os.Getenv("ORDER_SERVICE_PORT")
	if port == "" {
		port = "8080"
	}

	// Synthetic DSN sentinel: adapter must NEVER persist or hash this string.
	db, _ := sql.Open("pgx", "postgres://sampleuser:SYNTHETIC_DSN_SENTINEL_9911@db.example.invalid:5432/orders?sslmode=disable")
	store := orders.NewSQLOrderStore(db)
	orderSvc := orders.NewService(store)
	billingSvc := billing.NewService()

	mux := http.NewServeMux()
	mux.HandleFunc("GET /api/orders/{id}", func(w http.ResponseWriter, r *http.Request) {
		_, _ = orderSvc.Process(r.Context(), "ord-1")
		_ = billingSvc.Process("ord-1")
		_ = events.InspectType(orderSvc)
		w.WriteHeader(http.StatusOK)
	})
	mux.HandleFunc("POST /api/orders", func(w http.ResponseWriter, r *http.Request) {
		_ = orderSvc.CreateOrder(r.Context(), orders.Order{ID: "ord-2", Status: "pending"})
		w.WriteHeader(http.StatusCreated)
	})

	// Dynamic route pattern to verify explicit Tier4Unknown dynamic-http-boundary gap.
	dynamicPath := "/api/dynamic/" + port
	mux.HandleFunc(dynamicPath, func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusNoContent)
	})

	events.RegisterOrderServiceServer(nil, orderSvc)
	_ = context.Background()
}
