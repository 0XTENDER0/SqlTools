# A read-only login for Sql Tools ++

Sql Tools ++ only reads the **catalog** (table, view, column, key and stored procedure names). It never needs the data, so do not give it `sa`, `db_owner` or even `db_datareader`.
The password in `db.ini` is encrypted with DPAPI, but with the machine scope (the default) every account on that machine can decrypt it. The real protection is that the login can do almost nothing.

## What the extension reads

`sys.objects`, `sys.schemas`, `sys.columns`, `sys.types`, `sys.indexes`, `sys.index_columns`, `sys.foreign_keys`, `sys.foreign_key_columns`, `sys.procedures`, in the main database and in each additional database (`db.<n>.ini` or the "additional databases" option).
Catalog views only show objects the login may see. `VIEW DEFINITION` is the permission that makes all of them visible, without any access to rows.

## Create the login (SQL Server authentication)

Run as an administrator. Replace the names and the password.

```sql
USE [master];
CREATE LOGIN [schema_reader]
    WITH PASSWORD = N'<a long random password>',
         CHECK_POLICY = ON,
         CHECK_EXPIRATION = OFF,          -- or ON, if you can re-create db.ini when it expires
         DEFAULT_DATABASE = [master];

USE [ERP];                                -- the database in db.ini
CREATE USER [schema_reader] FOR LOGIN [schema_reader];
GRANT VIEW DEFINITION TO [schema_reader];
```

Repeat the last three statements in every additional database. Do not add the user to `db_datareader`, `db_datawriter`, `db_owner` or any other role, and do not grant `SELECT`, `EXECUTE` or `CONNECT SQL` on more than needed.

Windows authentication works the same way: `CREATE LOGIN [DOMAIN\Group] FROM WINDOWS;`, then `CREATE USER` and `GRANT VIEW DEFINITION` as above. In the dialog leave "Use SQL Server login" unticked.

## Check it

```sql
EXECUTE AS USER = 'schema_reader';
SELECT COUNT(*) FROM sys.tables;          -- must be the real number of tables, not 0 or a small subset
SELECT COUNT(*) FROM sys.procedures;
SELECT TOP 1 * FROM dbo.SomeTable;        -- must fail with "The SELECT permission was denied" (error 229)
REVERT;
```

If the counts are too low, the permission is missing in that database (or in an additional one): the extension then shows an incomplete schema and reports unknown tables.

## Things to know

- `VIEW DEFINITION` also lets the login read the **text** of views and stored procedures (`sys.sql_modules`). The extension does not read it, but the login could. If those contain secrets, grant `VIEW DEFINITION` per schema instead (`GRANT VIEW DEFINITION ON SCHEMA::[dbo] TO [schema_reader];`) and leave those schemas out.
- The login needs network access to the server only; it needs no rights on the machine that holds `db.ini`.
- Changing the password: change it on the server, then create the file again with **Tools > Create SQL Tools db.ini...** and refresh the schema.
- If someone who has the file leaves the team, change the password of the login: copying the encrypted file to another machine does not work, but the same machine still decrypts it.
- Use one such login for the whole team, or one per person if you want to see who connects (`sys.dm_exec_sessions`).
