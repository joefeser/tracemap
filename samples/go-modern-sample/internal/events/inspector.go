package events

import "reflect"

// InspectType intentionally uses reflect to verify explicit reflection-boundary gap emission.
func InspectType(v any) string {
	if v == nil {
		return "nil"
	}
	return reflect.TypeOf(v).String()
}

// RegisterOrderServiceServer models a bounded gRPC service registration helper signature.
func RegisterOrderServiceServer(_ any, _ any) {}
