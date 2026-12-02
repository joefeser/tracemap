"""Write a synthetic schema to stdout for a disposable database or offline scan."""
import argparse


def schema(dialect):
    sql_server = dialect == "sqlserver"
    namespace = "dbo" if sql_server else "public"
    text_type = "nvarchar(80)" if sql_server else "varchar(80)"
    for number in range(434):
        columns = ["    record_id integer NOT NULL"]
        columns.extend(
            f"    scheduled_inventory_inspection_attribute_{field:02}_description {text_type} NULL"
            for field in range(18)
        )
        yield f"CREATE TABLE {namespace}.inspection_{number:03} (\n" + ",\n".join(columns) + "\n);"
        if sql_server:
            yield "GO"
    if sql_server:
        yield "CREATE PROCEDURE dbo.final_inspection AS\nBEGIN\nDECLARE @n int = 0;"
        yield from ("IF @n = 0 SET @n = 1;" for _ in range(192))
        yield "SELECT record_id FROM dbo.inspection_433;\nEND;\nGO"
    else:
        yield "CREATE VIEW public.final_inspection AS SELECT record_id FROM public.inspection_433;"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dialect", choices=("sqlserver", "postgresql"))
    print("\n".join(schema(parser.parse_args().dialect)))
