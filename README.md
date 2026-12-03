# Sql Tools ++

Visual Studio extension that understands SQL inside C# strings (literals, verbatim, raw and interpolated strings, concatenations).

## Features
- SQL syntax colouring in strings that are SQL (detected from variable names, APIs such as `SqlCommand` / `FromSqlRaw` / Dapper, `// language=sql`, `[StringSyntax("sql")]`, or the text itself).
- Schema-aware completion: tables, views, columns, aliases, join conditions from foreign keys, stored procedures, CTEs and derived tables.
- Warnings for unknown tables and columns, with "did you mean" quick fixes (Ctrl+.).
- Checks on interpolated C# values (`mn.sql_str` / `mn.sql_num` wrappers, type mismatches, double quoting).
- Comparison of selected columns with the result class (`GetRecordAsync<Foo>(sql)`) and "Copy C# class for this query".
- Hover info for tables and columns.

## Schema source
1. The nearest `sqltools.schema.json` above the file (see `tests/SqlTools.Tests/sqltools.schema.sample.json`), otherwise
2. the SQL Server connection string in **Tools > Options > Sql Tools ++ > General**, cached under `%LocalAppData%\SqlToolsPlusPlus`.

Refresh with **Tools > Refresh SQL Tools schema**.

## Building
Requires Visual Studio 2022. Build `SqlTools.csproj` with MSBuild or Visual Studio; the `.vsix` is produced in `bin\<Configuration>\net48\`. Debug with the experimental instance (`/rootsuffix Exp`).

Run the tests: `cd tests/SqlTools.Tests && dotnet run`

## Installing
Double-click the `.vsix`, or distribute it from the pipeline artifacts. Uninstall any other "SqlTools" extension first.

## License
MIT, see [LICENSE.md](LICENSE.md).