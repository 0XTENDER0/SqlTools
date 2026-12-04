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
The cache file is written atomically (temp file, then replace), and the folder is marked "not content indexed". It holds table and column names only, no password and no data.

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

The password is encrypted with Windows DPAPI as `DPAPI:<base64>`, so the file cannot be reused on another machine.
By default the **machine scope** is used (any account on that machine can decrypt it), which is the same format as the PowerShell script of our internal tooling, so one file works in both.
The dialog has a checkbox to use the current-user scope instead; such a file is only readable by you, and not by tools that expect the machine scope.
Create the file inside Visual Studio with **Tools > Create SQL Tools db.ini...** (asks for folder, server, database and login; it offers to set the folder option and load the schema).
Note that a file for Windows authentication has blank user and password lines; Sql Tools ++ reads it, tools that skip blank lines do not.

Because the machine scope protects the password only from other machines, not from other people on the same machine, **use a login that can only read metadata (VIEW DEFINITION), never `sa`**. See [docs/read-only-login.md](docs/read-only-login.md) for the T-SQL to create it and to check it.

Refresh with **Tools > Refresh SQL Tools schema**. Problems with a db.ini (missing folder, bad line, password that cannot be decrypted) are written to **View > Output > Sql Tools ++** and shown in the status bar; the message also says what is used instead.

## Building
Requires Visual Studio 2022. Build `SqlTools.csproj` with MSBuild or Visual Studio; the `.vsix` is produced in `bin\<Configuration>\net48\`. Debug with the experimental instance (`/rootsuffix Exp`).

Run the tests: `cd tests/SqlTools.Tests && dotnet run`

## Installing
Double-click the `.vsix`, or distribute it from the pipeline artifacts. Uninstall any other "SqlTools" extension first.

## License
MIT, see [LICENSE.md](LICENSE.md).