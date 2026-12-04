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
2. the database named in a `db.ini` in the **Connection folder** (see below), otherwise
3. the SQL Server connection string in **Tools > Options > Sql Tools ++ > General > Database schema**, cached under `%LocalAppData%\SqlToolsPlusPlus`.

### db.ini (connection with an encrypted password)
Set **Connection folder (db.ini)** under *Tools > Options > Sql Tools ++ > General > Database schema*. The folder holds a `db.ini` with one value per line:

```
SERVER\INSTANCE
InitialCatalog
user
DPAPI:<encrypted password>
```

Leave the user (and password) lines empty for Windows authentication. Lines starting with `#` or `;` are comments.
Extra files named `db.<name>.ini` (for example `db.archive.ini`) are used as additional databases.
Plain-text passwords are rejected on purpose.

The password is encrypted with Windows DPAPI for the current Windows user, so the file cannot be reused on another account or machine.
Everyone creates their own, either inside Visual Studio with **Tools > Create SQL Tools db.ini...** (asks for folder, server, database and login; it offers to set the folder option and load the schema), or with `tools/New-DbIni.ps1`:

```
.\tools\New-DbIni.ps1 -Server MYSERVER -Database ERP -User schema_reader -Folder C:\Users\me\SqlTools
```

Use a login that can only read metadata (VIEW DEFINITION), not `sa`.

Refresh with **Tools > Refresh SQL Tools schema**. Problems with a db.ini (missing folder, bad line, password that cannot be decrypted) are written to **View > Output > Sql Tools ++** and shown in the status bar; the message also says what is used instead.

## Building
Requires Visual Studio 2022. Build `SqlTools.csproj` with MSBuild or Visual Studio; the `.vsix` is produced in `bin\<Configuration>\net48\`. Debug with the experimental instance (`/rootsuffix Exp`).

Run the tests: `cd tests/SqlTools.Tests && dotnet run`

## Installing
Double-click the `.vsix`, or distribute it from the pipeline artifacts. Uninstall any other "SqlTools" extension first.

## License
MIT, see [LICENSE.md](LICENSE.md).