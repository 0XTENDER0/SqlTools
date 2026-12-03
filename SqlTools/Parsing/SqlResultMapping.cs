using SqlTools.Schema;
using System;
using System.Collections.Generic;
using System.Text;

namespace SqlTools.Parsing
{
    /// <summary>
    /// Connects a query to the C# class its rows are read into (GetRecordAsync&lt;dc_clFoo&gt;(sql)): finds selected columns
    /// the class has no property for, and writes a class for a query.
    /// </summary>
    internal static class SqlResultMapping
    {
        /// <summary>
        /// Columns the SELECT names explicitly (not those that come from a *) whose name matches no property of the class.
        /// Matching ignores case. Does nothing when the class' properties are unknown.
        /// </summary>
        public static List<SqlDiagnostic> Check(SqlModel model, DbSchema schema, string typeName, IEnumerable<string> properties)
        {
            var result = new List<SqlDiagnostic>();
            if (properties == null || string.IsNullOrEmpty(typeName)) return result;
            var props = new HashSet<string>(properties, StringComparer.OrdinalIgnoreCase);
            if (props.Count == 0) return result;

            var output = SqlSelectList.ReadTopLevel(model, schema);
            if (output == null) return result;

            foreach (var c in output.Columns)
            {
                if (c.FromStar || props.Contains(c.Name)) continue;

                string suggestion = Fuzzy.Closest(c.Name, props);
                var d = new SqlDiagnostic
                {
                    Start = c.Start,
                    Length = c.Length,
                    Message = "'" + c.Name + "' is selected, but " + typeName + " has no column mapping '" + c.Name + "'." +
                    (suggestion != null ? " Did you mean '" + suggestion + "'?" : "")
                };
                if (suggestion != null)
                {
                    if (c.IsAlias)
                        d.Fixes.Add(new SqlFix { Title = "Rename alias to '" + suggestion + "'", Start = c.Start, Length = c.Length, Text = suggestion });
                    else
                        d.Fixes.Add(new SqlFix { Title = "Select it as '" + suggestion + "'", Start = c.Start + c.Length, Length = 0, Text = " AS " + suggestion });
                }
                d.Fixes.Add(new SqlFix
                {
                    Title = "Add '" + c.Name + "' to " + typeName,
                    Start = c.Start,                 // anchors the fix to the squiggle
                    Length = c.Length,
                    Text = "",
                    AddProperty = new AddPropertyRequest { TypeName = typeName, Column = c.Name, CSharpType = CSharpType(c.Type, c.Nullable) }
                });
                result.Add(d);
            }
            return result;
        }

        // ------------------------------------------------------------------------------------------------

        private static readonly HashSet<string> CSharpKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
            "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
            "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
            "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte",
            "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
            "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
        };

        /// <summary>The C# type for a SQL Server type. Unknown (an expression) becomes object.</summary>
        public static string CSharpType(string sqlType, bool nullable)
        {
            if (string.IsNullOrEmpty(sqlType)) return "object";
            int paren = sqlType.IndexOf('(');
            string t = (paren >= 0 ? sqlType.Substring(0, paren) : sqlType).Trim().ToLowerInvariant();
            string type;
            bool valueType = true;
            switch (t)
            {
                case "int": type = "int"; break;
                case "bigint": type = "long"; break;
                case "smallint": type = "short"; break;
                case "tinyint": type = "byte"; break;
                case "bit": type = "bool"; break;
                case "decimal": case "numeric": case "money": case "smallmoney": type = "decimal"; break;
                case "float": type = "double"; break;
                case "real": type = "float"; break;
                case "date": case "datetime": case "datetime2": case "smalldatetime": type = "DateTime"; break;
                case "datetimeoffset": type = "DateTimeOffset"; break;
                case "time": type = "TimeSpan"; break;
                case "uniqueidentifier": type = "Guid"; break;
                case "char": case "varchar": case "nchar": case "nvarchar": case "text": case "ntext": case "xml": type = "string"; valueType = false; break;
                case "binary": case "varbinary": case "image": case "rowversion": case "timestamp": type = "byte[]"; valueType = false; break;
                default: return "object";
            }
            return valueType && nullable ? type + "?" : type;
        }

        /// <summary>A valid C# identifier for a column name.</summary>
        public static string Identifier(string name)
        {
            if (string.IsNullOrEmpty(name)) return "_";
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
            string id = sb.ToString();
            if (char.IsDigit(id[0])) id = "_" + id;
            return CSharpKeywords.Contains(id) ? "@" + id : id;
        }
        /// <summary>spalten_id -> SpaltenId, wert norm -> WertNorm, OrderId stays OrderId.</summary>
        public static string PascalCase(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            var sb = new StringBuilder(name.Length);
            bool up = true;
            foreach (char ch in name)
            {
                if (!char.IsLetterOrDigit(ch)) { up = true; continue; }
                sb.Append(up ? char.ToUpperInvariant(ch) : ch);
                up = false;
            }
            return sb.Length == 0 ? name : sb.ToString();
        }

        /// <summary>A plain class with one property per column.</summary>
        public static string GenerateClass(string className, IEnumerable<SqlSelectList.OutputColumn> columns,
                                   bool dbColumnAttributes = false, string baseType = null, string attributeName = "DbColumn")
        {
            var sb = new StringBuilder();
            sb.Append("public class ").Append(Identifier(string.IsNullOrEmpty(className) ? "QueryResult" : className));
            if (!string.IsNullOrWhiteSpace(baseType)) sb.Append(" : ").Append(baseType.Trim());
            sb.Append("\n{\n");
            foreach (var c in columns)
            {
                sb.Append("    ");
                if (dbColumnAttributes)
                    sb.Append('[').Append(attributeName).Append("(\"").Append(c.Name.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\")] ");
                string prop = dbColumnAttributes ? Identifier(PascalCase(c.Name)) : Identifier(c.Name);
                sb.Append("public ").Append(CSharpType(c.Type, c.Nullable)).Append(' ').Append(prop).Append(" { get; set; }\n");
            }
            if (baseType != null && baseType.IndexOf("IDbMappable", StringComparison.Ordinal) >= 0)
                sb.Append("    public void PostProcess() { }\n");
            sb.Append("}\n");
            return sb.ToString();
        }
    }
}
