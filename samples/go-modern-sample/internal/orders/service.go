package orders

import (
	"context"
	"database/sql"
	"net/http"
)

type Order struct {
	ID     string `json:"id"`
	Status string `json:"status"`
}

type OrderStore interface {
	FindByID(ctx context.Context, id string) (Order, error)
	Save(ctx context.Context, order Order) error
}

type SQLOrderStore struct {
	db *sql.DB
}

func NewSQLOrderStore(db *sql.DB) *SQLOrderStore {
	s := &SQLOrderStore{db: db}
	s.db = db
	return s
}

func (s *SQLOrderStore) FindByID(ctx context.Context, id string) (Order, error) {
	if s.db == nil {
		return Order{ID: id, Status: "stub"}, nil
	}
	row := s.db.QueryRowContext(ctx, "SELECT id, status FROM orders WHERE id = $1", id)
	var out Order
	_ = row.Scan(&out.ID, &out.Status)
	return out, nil
}

func (s *SQLOrderStore) Save(ctx context.Context, order Order) error {
	if s.db == nil {
		return nil
	}
	_, err := s.db.ExecContext(ctx, "INSERT INTO orders (id, status) VALUES ($1, $2)", order.ID, order.Status)
	return err
}

func (s *SQLOrderStore) DynamicLookup(ctx context.Context, filter string) error {
	if s.db == nil {
		return nil
	}
	query := "SELECT id FROM orders WHERE status = " + filter
	_, err := s.db.QueryContext(ctx, query)
	return err
}

type Service struct {
	store OrderStore
}

func NewService(store OrderStore) *Service {
	return &Service{store: store}
}

func (s *Service) Process(ctx context.Context, orderID string) (Order, error) {
	localID := orderID
	// Outbound static HTTP call (path-only normalizedPathKey, never full URL)
	_, _ = http.Get("https://inventory.example.invalid/api/inventory/check?verbose=1")
	// Interface dispatch call -> must emit ambiguous-interface-dispatch gap!
	return s.store.FindByID(ctx, localID)
}

func (s *Service) CreateOrder(ctx context.Context, order Order) error {
	return s.store.Save(ctx, order)
}
