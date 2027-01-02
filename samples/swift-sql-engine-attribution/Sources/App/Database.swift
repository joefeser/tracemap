import Foundation
import SQLite3
import GRDB

// Mixed project: the imports sit next to SQL text and resources without owning them.
enum Store {
    static func load(db: Database, fmdb: FMDatabase, rawDb: OpaquePointer?, name: String) throws {
        // Generic wrapper calls: the callee type is not established, so the engine is unknown.
        try db.execute(sql: "CREATE TABLE IF NOT EXISTS users (id INTEGER PRIMARY KEY, email TEXT)")
        _ = try Row.fetchAll(db, sql: "SELECT id, email FROM users WHERE email = ?")
        fmdb.executeUpdate("INSERT INTO audit_events (name) VALUES (?)")
        // A SQLite-only API symbol identifies the engine of this one site.
        sqlite3_prepare_v2(rawDb, "DELETE FROM sessions WHERE expires_at < ?", -1, nil, nil)
        // Dynamic text stays a gap; the gap keeps the engine basis of its site.
        try db.execute(sql: "SELECT * FROM " + name)
        sqlite3_prepare_v2(rawDb, "UPDATE tags SET label = " + name, -1, nil, nil)
    }
}

protocol Database {
    func execute(sql: String) throws
}

enum Row {
    static func fetchAll(_ db: Database, sql: String) throws -> [String] { [] }
}
