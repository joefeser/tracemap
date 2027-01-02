package billing

// Service intentionally shares both type name and Process method name with internal/orders
// to verify full package-path and receiver identity without short-name collapse.
type Service struct {
	Currency string
}

type Summary struct {
	TotalCents int64
}

func NewService() *Service {
	return &Service{Currency: "USD"}
}

func (s *Service) Process(orderID string) string {
	return s.Currency + ":" + orderID
}

func (s Summary) Process(code string) string {
	return code
}
