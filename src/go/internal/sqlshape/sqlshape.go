package sqlshape

import (
	"regexp"
	"strings"

	"github.com/joefeser/tracemap/src/go/internal/model"
)

var sqlVerbs = map[string]struct{}{
	"SELECT":   {},
	"INSERT":   {},
	"UPDATE":   {},
	"DELETE":   {},
	"MERGE":    {},
	"CREATE":   {},
	"ALTER":    {},
	"DROP":     {},
	"TRUNCATE": {},
	"CALL":     {},
	"EXEC":     {},
	"EXECUTE":  {},
}

var sqlStopWords = map[string]struct{}{
	"AND": {}, "AS": {}, "ASC": {}, "BETWEEN": {}, "BY": {}, "CASE": {}, "DESC": {},
	"DISTINCT": {}, "ELSE": {}, "END": {}, "FALSE": {}, "FROM": {}, "GROUP": {},
	"HAVING": {}, "IN": {}, "IS": {}, "JOIN": {}, "LEFT": {}, "LIKE": {}, "LIMIT": {},
	"NOT": {}, "NULL": {}, "ON": {}, "OR": {}, "ORDER": {}, "RIGHT": {}, "SELECT": {},
	"SET": {}, "THEN": {}, "TRUE": {}, "VALUES": {}, "WHEN": {}, "WHERE": {},
}

var (
	lineCommentRe    = regexp.MustCompile(`--[^\n\r]*`)
	blockCommentRe   = regexp.MustCompile(`(?s)/\*.*?\*/`)
	singleQuoteRe    = regexp.MustCompile(`'(?:''|\\['"]|[^'])*'`)
	doubleQuoteRe    = regexp.MustCompile(`"(?:""|\\["']|[^"])*"`)
	whitespaceRe     = regexp.MustCompile(`\s+`)
	identRe          = regexp.MustCompile(`^[A-Za-z_][A-Za-z0-9_]*$`)
	asAliasRe        = regexp.MustCompile(`(?i)\bAS\b\s+[A-Za-z_][A-Za-z0-9_]*$`)
	fromTableRe      = regexp.MustCompile(`(?i)\bFROM\s+([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	joinTableRe      = regexp.MustCompile(`(?i)\bJOIN\s+([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	insertTableRe    = regexp.MustCompile(`(?i)\bINSERT\s+INTO\s+([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	updateTableRe    = regexp.MustCompile(`(?i)\bUPDATE\s+([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	deleteTableRe    = regexp.MustCompile(`(?i)\bDELETE\s+FROM\s+([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	createTableRe    = regexp.MustCompile(`(?i)\bCREATE\s+(?:TEMP(?:ORARY)?\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	dropTableRe      = regexp.MustCompile(`(?i)\bDROP\s+(?:TABLE\s+)?([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	truncateTableRe  = regexp.MustCompile(`(?i)\bTRUNCATE\s+(?:TABLE\s+)?([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	alterTableRe     = regexp.MustCompile(`(?i)\bALTER\s+(?:TABLE\s+)?([A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*)`)
	insertColsRe     = regexp.MustCompile(`(?i)\bINSERT\s+INTO\s+[A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*\s*\(([^)]*)\)`)
	createColsRe     = regexp.MustCompile(`(?is)\bCREATE\s+(?:TEMP(?:ORARY)?\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?[A-Za-z_][A-Za-z0-9_.$\[\]"` + "`" + `]*\s*\((.*)\)`)
	selectBetweenRe  = regexp.MustCompile(`(?is)\bSELECT\b(.*?)(?:\bFROM\b|$)`)
	setBetweenRe     = regexp.MustCompile(`(?is)\bSET\b(.*?)(?:\bWHERE\b|$)`)
)

type QueryShape struct {
	OperationName  string
	TableNames     []string
	ColumnNames    []string
	QueryShapeHash string
}

func (q QueryShape) PrimaryTable() string {
	if len(q.TableNames) == 0 {
		return ""
	}
	return q.TableNames[0]
}

func IsSQLLike(value string) bool {
	first := firstToken(value)
	if first == "WITH" {
		return true
	}
	_, ok := sqlVerbs[first]
	return ok
}

func OperationName(value string) string {
	first := firstToken(value)
	if _, ok := sqlVerbs[first]; ok {
		return first
	}
	return ""
}

func TextHash(value string) string {
	return model.SHA256Hex(value, 32)
}

func Extract(value string) QueryShape {
	normalized := normalizedSQL(value)
	op := shapeOperation(normalized)
	tables := tableNames(normalized, op)
	cols := columnNames(normalized, op)
	exportedOp := ""
	if _, ok := sqlVerbs[op]; ok {
		exportedOp = op
	}
	return QueryShape{
		OperationName:  exportedOp,
		TableNames:     tables,
		ColumnNames:    cols,
		QueryShapeHash: model.SHA256Hex(normalized, 32),
	}
}

func Properties(value, sourceKind, frameworkFamily, engineEvidence string) map[string]string {
	shape := Extract(value)
	props := map[string]string{
		"textHash":        TextHash(value),
		"queryShapeHash":  shape.QueryShapeHash,
		"sqlSourceKind":   sourceKind,
		"frameworkFamily": frameworkFamily,
		"engineEvidence":  engineEvidence,
	}
	if shape.OperationName != "" {
		props["operationName"] = shape.OperationName
	}
	if shape.PrimaryTable() != "" {
		props["tableName"] = shape.PrimaryTable()
	}
	if len(shape.TableNames) > 0 {
		props["tableNames"] = strings.Join(shape.TableNames, ";")
	}
	if len(shape.ColumnNames) > 0 {
		props["columnNames"] = strings.Join(shape.ColumnNames, ";")
		props["fieldNames"] = strings.Join(shape.ColumnNames, ";")
	}
	return props
}

func normalizedSQL(value string) string {
	v := lineCommentRe.ReplaceAllString(value, " ")
	v = blockCommentRe.ReplaceAllString(v, " ")
	v = singleQuoteRe.ReplaceAllString(v, "' '")
	v = doubleQuoteRe.ReplaceAllString(v, `" "`)
	v = whitespaceRe.ReplaceAllString(v, " ")
	v = strings.TrimSpace(v)
	v = strings.TrimRight(v, ";")
	return v
}

func shapeOperation(value string) string {
	first := firstToken(value)
	if _, ok := sqlVerbs[first]; ok {
		return first
	}
	return ""
}

func firstToken(value string) string {
	text := stripLeadingComments(value)
	if text == "" {
		return ""
	}
	fields := strings.Fields(text)
	if len(fields) == 0 {
		return ""
	}
	return strings.ToUpper(fields[0])
}

func stripLeadingComments(value string) string {
	offset := 0
	for offset < len(value) {
		for offset < len(value) && (value[offset] == ' ' || value[offset] == '\t' || value[offset] == '\n' || value[offset] == '\r') {
			offset++
		}
		if strings.HasPrefix(value[offset:], "--") {
			offset += 2
			for offset < len(value) && value[offset] != '\n' && value[offset] != '\r' {
				offset++
			}
			continue
		}
		if strings.HasPrefix(value[offset:], "/*") {
			end := strings.Index(value[offset+2:], "*/")
			if end < 0 {
				return ""
			}
			offset += 2 + end + 2
			continue
		}
		break
	}
	return value[offset:]
}

func tableNames(sqlText, op string) []string {
	var raw []string
	switch op {
	case "SELECT":
		raw = append(raw, topLevelMatches(sqlText, fromTableRe)...)
		raw = append(raw, topLevelMatches(sqlText, joinTableRe)...)
	case "INSERT":
		raw = append(raw, submatches(sqlText, insertTableRe)...)
	case "UPDATE":
		raw = append(raw, submatches(sqlText, updateTableRe)...)
	case "DELETE":
		raw = append(raw, submatches(sqlText, deleteTableRe)...)
	case "CREATE":
		raw = append(raw, submatches(sqlText, createTableRe)...)
	case "DROP":
		raw = append(raw, submatches(sqlText, dropTableRe)...)
	case "TRUNCATE":
		raw = append(raw, submatches(sqlText, truncateTableRe)...)
	case "ALTER":
		raw = append(raw, submatches(sqlText, alterTableRe)...)
	}
	return uniqueCleaned(raw)
}

func columnNames(sqlText, op string) []string {
	switch op {
	case "SELECT":
		m := selectBetweenRe.FindStringSubmatch(sqlText)
		if len(m) < 2 {
			return nil
		}
		return selectColumns(m[1])
	case "INSERT":
		m := insertColsRe.FindStringSubmatch(sqlText)
		if len(m) < 2 {
			return nil
		}
		return uniqueCleaned(splitCSV(m[1]))
	case "UPDATE":
		m := setBetweenRe.FindStringSubmatch(sqlText)
		if len(m) < 2 {
			return nil
		}
		var cols []string
		for _, part := range splitCSV(m[1]) {
			lhs, _, _ := strings.Cut(part, "=")
			cols = append(cols, lhs)
		}
		return uniqueCleaned(cols)
	case "CREATE":
		m := createColsRe.FindStringSubmatch(sqlText)
		if len(m) < 2 {
			return nil
		}
		var cols []string
		for _, part := range splitCSV(m[1]) {
			fields := strings.Fields(strings.TrimSpace(part))
			if len(fields) == 0 {
				continue
			}
			c := cleanIdent(fields[0])
			if c == "" {
				continue
			}
			upper := strings.ToUpper(c)
			if upper == "CONSTRAINT" || upper == "PRIMARY" || upper == "FOREIGN" || upper == "UNIQUE" || upper == "CHECK" || upper == "KEY" {
				continue
			}
			cols = append(cols, c)
		}
		return uniqueNonEmpty(cols)
	default:
		return nil
	}
}

func selectColumns(text string) []string {
	var cols []string
	for _, part := range splitCSV(text) {
		cleaned := asAliasRe.ReplaceAllString(strings.TrimSpace(part), "")
		token := cleaned
		if idx := strings.LastIndex(token, "."); idx >= 0 {
			token = strings.TrimSpace(token[idx+1:])
		}
		fields := strings.Fields(token)
		if len(fields) > 0 {
			token = fields[len(fields)-1]
		}
		name := cleanIdent(token)
		if name == "" || name == "*" {
			continue
		}
		if _, isStop := sqlStopWords[strings.ToUpper(name)]; isStop {
			continue
		}
		cols = append(cols, name)
	}
	return uniqueNonEmpty(cols)
}

func submatches(sqlText string, re *regexp.Regexp) []string {
	matches := re.FindAllStringSubmatch(sqlText, -1)
	out := make([]string, 0, len(matches))
	for _, m := range matches {
		if len(m) > 1 {
			out = append(out, m[1])
		}
	}
	return out
}

func topLevelMatches(sqlText string, re *regexp.Regexp) []string {
	indices := re.FindAllStringSubmatchIndex(sqlText, -1)
	var out []string
	for _, idx := range indices {
		if len(idx) >= 4 && parenDepthBefore(sqlText, idx[0]) == 0 {
			out = append(out, sqlText[idx[2]:idx[3]])
		}
	}
	return out
}

func parenDepthBefore(s string, pos int) int {
	depth := 0
	for i := 0; i < pos && i < len(s); i++ {
		if s[i] == '(' {
			depth++
		} else if s[i] == ')' && depth > 0 {
			depth--
		}
	}
	return depth
}

func splitCSV(text string) []string {
	var parts []string
	depth := 0
	start := 0
	for i := 0; i < len(text); i++ {
		switch text[i] {
		case '(':
			depth++
		case ')':
			if depth > 0 {
				depth--
			}
		case ',':
			if depth == 0 {
				parts = append(parts, strings.TrimSpace(text[start:i]))
				start = i + 1
			}
		}
	}
	if tail := strings.TrimSpace(text[start:]); tail != "" {
		parts = append(parts, tail)
	}
	return parts
}

func cleanIdent(value string) string {
	v := strings.TrimSpace(value)
	v = strings.Trim(v, ",;")
	v = strings.Trim(v, "\"`[]")
	if idx := strings.LastIndex(v, "."); idx >= 0 {
		v = strings.Trim(v[idx+1:], "\"`[]")
	}
	if v == "" || !identRe.MatchString(v) {
		return ""
	}
	return v
}

func uniqueCleaned(values []string) []string {
	out := make([]string, 0, len(values))
	for _, v := range values {
		if c := cleanIdent(v); c != "" {
			out = append(out, c)
		}
	}
	return uniqueNonEmpty(out)
}

func uniqueNonEmpty(values []string) []string {
	seen := make(map[string]struct{}, len(values))
	out := make([]string, 0, len(values))
	for _, v := range values {
		if v == "" {
			continue
		}
		if _, ok := seen[v]; !ok {
			seen[v] = struct{}{}
			out = append(out, v)
		}
	}
	return out
}
