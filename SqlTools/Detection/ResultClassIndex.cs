using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SqlTools.Detection
{
    internal sealed class ColumnMember
    {
        /// <summary> name in the query: "spalten_id" </summary>
        public string Column;
        /// <summary> C# name: "SpaltenId" (sub item columns: "Customer.Id") </summary>
        public string Property;
        /// <summary> C# type as written: "int?", "List<string>" </summary>
        public string Type;
    }
    internal interface IClassIndexListener
    {
        void OnClassIndexChanged();
    }

    /// <summary>
    /// Knows the properties of the C# classes in a solution folder, so a query can be compared with the class its rows are
    /// read into. It reads the .cs files itself (syntax only, no Visual Studio workspace): the first request starts a
    /// background scan; until that finishes, lookups answer "unknown". A class is re-read when its file changes.
    /// </summary>
    internal sealed class ResultClassIndex
    {
        public static ResultClassIndex Instance { get; } = new ResultClassIndex();

        private static readonly string[] SkippedFolders = { "bin", "obj", ".git", ".vs", "node_modules", "packages", ".vscode", "TestResults" };
        internal const int MaxFiles = 30000;
        private const long MaxFileBytes = 2 * 1024 * 1024;
        private static readonly TimeSpan RescanAfterMiss = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan RescanAfter = TimeSpan.FromMinutes(10);
        /// <summary>Attributes whose first argument is the column name. Set from the options page.</summary>
        public static string[] ColumnAttributes = ["DbColumn"];
        /// <summary>Attributes that exclude a property from mapping.</summary>
        public static string[] SkipAttributes = ["SkipMapping"];
        private sealed class ClassInfo
        {
            public string Name;
            public string File;
            public DateTime WriteUtc;
            public string[] Bases;
            public ColumnMember[] Members;
            public string[] SubTypes;
        }

        private sealed class RootIndex
        {
            public readonly object Gate = new object();
            public Dictionary<string, List<ClassInfo>> ByName = new(StringComparer.Ordinal);
            public Dictionary<string, DateTime> Stamps = new(StringComparer.OrdinalIgnoreCase);
            public DateTime ScannedUtc = DateTime.MinValue;
            public Task Scanning;
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, RootIndex> _roots = new Dictionary<string, RootIndex>(StringComparer.OrdinalIgnoreCase);
        private readonly List<WeakReference<IClassIndexListener>> _listeners = new List<WeakReference<IClassIndexListener>>();

        public void AddListener(IClassIndexListener listener)
        {
            lock (_listeners) _listeners.Add(new WeakReference<IClassIndexListener>(listener));
        }

        /// <summary>Forget everything (after changing options, or to force a fresh read).</summary>
        public void Invalidate()
        {
            lock (_gate) _roots.Clear();
        }

        /// <summary>The folder to search: the one with the .sln above the document, else the nearest folder with a .csproj, else the document's own.</summary>
        public static string FindRoot(string documentDirectory)
        {
            if (string.IsNullOrEmpty(documentDirectory)) return null;
            try
            {
                string project = null;
                int hops = 0;
                for (var dir = new DirectoryInfo(documentDirectory); dir != null && hops < 10; dir = dir.Parent, hops++)
                {
                    if (dir.EnumerateFiles("*.sln").Any()) return dir.FullName;
                    if (project == null && dir.EnumerateFiles("*.csproj").Any()) project = dir.FullName;
                }
                return project ?? documentDirectory;
            }
            catch (Exception) { return documentDirectory; }
        }

        /// <summary>
        /// The property names of the class (including those it inherits from classes in the same folder tree), or null when the
        /// class is not known (yet). With <paramref name="waitForScan"/> the first call blocks until the scan is done (tests).
        /// </summary>
        public Dictionary<string, ColumnMember> GetMap(string documentDirectory, string typeName, bool waitForScan = false)
        {
            if (string.IsNullOrEmpty(typeName)) return null;
            string root = FindRoot(documentDirectory);
            if (root == null) return null;

            RootIndex index;
            lock (_gate)
            {
                if (!_roots.TryGetValue(root, out index)) _roots[root] = index = new RootIndex();
            }

            Task scan = null;
            lock (index.Gate)
            {
                bool never = index.ScannedUtc == DateTime.MinValue;
                bool stale = !never && DateTime.UtcNow - index.ScannedUtc > RescanAfter;
                if ((never || stale) && (index.Scanning == null || index.Scanning.IsCompleted))
                    index.Scanning = scan = Task.Run(() => Scan(root, index));
                else if (index.Scanning != null && !index.Scanning.IsCompleted)
                    scan = index.Scanning;
            }
            if (waitForScan && scan != null) { try { scan.Wait(); } catch (Exception) { } }

            lock (index.Gate)
            {
                if (index.ScannedUtc == DateTime.MinValue) return null;
            }

            var result = Collect(index, typeName, new HashSet<string>(StringComparer.Ordinal), 0);
            if (result == null)
            {
                // not found: maybe the class was just created; look again, but not on every keystroke
                lock (index.Gate)
                    if (DateTime.UtcNow - index.ScannedUtc > RescanAfterMiss && (index.Scanning == null || index.Scanning.IsCompleted))
                        index.Scanning = Task.Run(() => Scan(root, index));
                return null;
            }
            return result;
        }
        /// <summary>Column names of the class (what <see cref="SqlResultMapping.Check"/> compares with), or null when unknown.</summary>
        public ISet<string> GetProperties(string documentDirectory, string typeName, bool waitForScan = false)
        {
            var map = GetMap(documentDirectory, typeName, waitForScan);
            return map == null ? null : new HashSet<string>(map.Keys, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>column name -> property + type, or null when the class is unknown.</summary>
        public Dictionary<string, ColumnMember> GetColumnMap(string documentDirectory, string typeName) => GetMap(documentDirectory, typeName);

        /// <summary>The file a class is declared in (for a partial class: the part with the most columns), or null.</summary>
        public string FindFile(string documentDirectory, string typeName)
        {
            string root = FindRoot(documentDirectory);
            if (root == null || string.IsNullOrEmpty(typeName)) return null;
            RootIndex index;
            lock (_gate) { if (!_roots.TryGetValue(root, out index)) return null; }
            lock (index.Gate)
            {
                if (!index.ByName.TryGetValue(typeName, out var list) || list.Count == 0) return null;
                return list.OrderByDescending(c => c.Members.Length).First().File;
            }
        }
        private Dictionary<string, ColumnMember> Collect(RootIndex index, string typeName, HashSet<string> visiting, int depth)
        {
            if (depth > 6 || !visiting.Add(typeName)) return null;

            List<ClassInfo> infos;
            lock (index.Gate)
            {
                if (!index.ByName.TryGetValue(typeName, out var list)) return null;
                infos = list.ToList();
            }

            var map = new Dictionary<string, ColumnMember>(StringComparer.OrdinalIgnoreCase);
            void Merge(IEnumerable<ColumnMember> members)
            {
                foreach (var m in members) if (!map.ContainsKey(m.Column)) map[m.Column] = m;
            }

            foreach (var info in infos)
            {
                var fresh = Refresh(index, info);
                Merge(fresh.Members);
                foreach (var b in fresh.Bases)
                {
                    var inherited = Collect(index, b, visiting, depth + 1);
                    if (inherited != null) Merge(inherited.Values);
                }
                foreach (var sub in fresh.SubTypes ?? new string[0])
                {
                    var inner = Collect(index, sub, visiting, depth + 1);
                    if (inner != null) Merge(inner.Values);
                }
            }
            return map;
        }

        /// <summary>Re-reads the file of a class when it changed since the scan.</summary>
        private ClassInfo Refresh(RootIndex index, ClassInfo info)
        {
            try
            {
                var write = File.GetLastWriteTimeUtc(info.File);
                if (write == info.WriteUtc) return info;

                var parsed = ParseFile(info.File);
                lock (index.Gate)
                {
                    foreach (var list in index.ByName.Values) list.RemoveAll(c => c.File == info.File);
                    foreach (var c in parsed) Add(index.ByName, c);
                    index.ByName.TryGetValue(info.Name, out var again);
                    return again?.FirstOrDefault(c => c.File == info.File) ?? info;
                }
            }
            catch (Exception) { return info; }
        }

        // ------------------------------------------------------------------------------------------------

        private void Scan(string root, RootIndex index)
        {
            Dictionary<string, DateTime> prevStamps;
            Dictionary<string, List<ClassInfo>> prevByFile;
            lock (index.Gate)
            {
                prevStamps = index.Stamps;
                prevByFile = index.ByName.Values.SelectMany(l => l)
                    .GroupBy(c => c.File, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            }

            var byName = new Dictionary<string, List<ClassInfo>>(StringComparer.Ordinal);
            var stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            bool changed = prevStamps.Count == 0;          // the first scan always announces itself
            try
            {
                int count = 0;
                foreach (var file in EnumerateSources(root))
                {
                    if (++count > MaxFiles) break;
                    DateTime write;
                    try { write = File.GetLastWriteTimeUtc(file); } catch (Exception) { continue; }
                    stamps[file] = write;

                    if (prevStamps.TryGetValue(file, out var old) && old == write)
                    {
                        if (prevByFile.TryGetValue(file, out var kept)) foreach (var c in kept) Add(byName, c);
                        continue;                          // unchanged: no read, no parse
                    }

                    changed = true;
                    try { foreach (var c in ParseFile(file)) Add(byName, c); }
                    catch (Exception) { /* a file we can't read is not worth stopping for */ }
                }
                if (stamps.Count != prevStamps.Count) changed = true;   // files were deleted
            }
            catch (Exception) { }

            lock (index.Gate)
            {
                index.ByName = byName;
                index.Stamps = stamps;
                index.ScannedUtc = DateTime.UtcNow;
            }
            if (changed) Notify();
        }

        internal static IEnumerable<string> EnumerateSources(string root)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                IEnumerable<string> files = [];
                IEnumerable<string> subdirs = [];
                try { files = Directory.EnumerateFiles(dir, "*.cs"); subdirs = Directory.EnumerateDirectories(dir); } catch (Exception) { }

                foreach (var f in files)
                {
                    long length;
                    try { length = new FileInfo(f).Length; } catch (Exception) { continue; }
                    if (length <= MaxFileBytes) yield return f;
                }
                foreach (var sub in subdirs)
                {
                    string name = Path.GetFileName(sub);
                    if (SkippedFolders.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))) continue;
                    pending.Push(sub);
                }
            }
        }

        private static void Add(Dictionary<string, List<ClassInfo>> byName, ClassInfo info)
        {
            if (!byName.TryGetValue(info.Name, out var list)) byName[info.Name] = list = [];
            list.Add(info);
        }

        private static List<ClassInfo> ParseFile(string file)
        {
            var result = new List<ClassInfo>();
            string text = File.ReadAllText(file);
            if (text.IndexOf("class ", StringComparison.Ordinal) < 0 && text.IndexOf("record ", StringComparison.Ordinal) < 0 && text.IndexOf("struct ", StringComparison.Ordinal) < 0)
                return result;

            DateTime write = File.GetLastWriteTimeUtc(file);
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                var m = new MemberCollector();
                foreach (var member in type.Members)
                {
                    if (member is PropertyDeclarationSyntax p && p.ExplicitInterfaceSpecifier == null &&
                        p.Modifiers.Any(x => x.IsKind(SyntaxKind.PublicKeyword)) && !IsStatic(p.Modifiers))
                    {
                        m.Add(p.AttributeLists, p.Identifier.ValueText, p.Type);
                    }
                }
                if (type is RecordDeclarationSyntax rec && rec.ParameterList != null)
                    foreach (var prm in rec.ParameterList.Parameters) m.Add(prm.AttributeLists, prm.Identifier.ValueText, prm.Type);

                var bases = new List<string>();
                if (type.BaseList != null)
                {
                    foreach (var b in type.BaseList.Types)
                    {
                        string name = BaseName(b.Type);
                        if (name != null)
                        {
                            bases.Add(name);
                        }
                    }
                }

                result.Add(new ClassInfo
                {
                    Name = type.Identifier.ValueText,
                    File = file,
                    WriteUtc = write,
                    Bases = bases.ToArray(),
                    Members = m.Result(),
                    SubTypes = m.SubTypes.ToArray()
                });
            }
            return result;
        }

        private static bool IsStatic(SyntaxTokenList modifiers) =>
            modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));

        private static string BaseName(TypeSyntax t)
        {
            return t switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                QualifiedNameSyntax q => BaseName(q.Right),
                GenericNameSyntax g => g.Identifier.ValueText,
                NullableTypeSyntax nt => BaseName(nt.ElementType),
                _ => null,
            };
        }
        private sealed class MemberCollector
        {
            private readonly List<ColumnMember> _mapped = new List<ColumnMember>();
            private readonly List<ColumnMember> _plain = new List<ColumnMember>();
            private bool _attributed;
            public readonly List<string> SubTypes = new List<string>();

            public void Add(SyntaxList<AttributeListSyntax> lists, string name, TypeSyntax type)
            {
                string typeText = type?.ToString() ?? "object";
                if (FindAttribute(lists, SkipAttributes) != null) return;

                var db = FindAttribute(lists, ColumnAttributes);
                if (db == null) { _plain.Add(new ColumnMember { Column = name, Property = name, Type = typeText }); return; }
                _attributed = true;

                string column = null, map = null;
                bool subItem = false;
                if (db.ArgumentList != null)
                {
                    var args = db.ArgumentList.Arguments;
                    for (int i = 0; i < args.Count; i++)
                    {
                        var a = args[i];
                        if (a.NameEquals != null)
                        {
                            switch (a.NameEquals.Name.Identifier.ValueText)
                            {
                                case "Treatment": subItem = a.Expression.ToString().EndsWith("SubItem", StringComparison.Ordinal); break;
                                case "ColumnMap": map = Literal(a.Expression); break;
                            }
                        }
                        else if (a.NameColon != null)
                        {
                            if (a.NameColon.Name.Identifier.ValueText is "name" or "columnName" or "column") column = Literal(a.Expression);
                        }
                        else if (i == 0)
                        {
                            column = Literal(a.Expression);
                        }
                    }
                }

                if (subItem)
                {
                    if (!string.IsNullOrWhiteSpace(map))
                    {
                        foreach (var pair in map.Split(','))
                        {
                            int eq = pair.IndexOf('=');
                            string left = eq >= 0 ? pair.Substring(0, eq).Trim() : "";
                            string right = (eq >= 0 ? pair.Substring(eq + 1) : pair).Trim();
                            if (right.Length > 0)
                                _mapped.Add(new ColumnMember { Column = right, Property = name + (left.Length > 0 ? "." + left : ""), Type = typeText });
                        }
                    }
                    else
                    {
                        string sub = type is NullableTypeSyntax n ? BaseName(n.ElementType) : BaseName(type);
                        if (sub != null) SubTypes.Add(sub);
                    }
                    return;
                }

                _mapped.Add(new ColumnMember { Column = string.IsNullOrWhiteSpace(column) ? name : column, Property = name, Type = typeText });
            }

            // A class that uses [DbColumn] anywhere is attribute-driven: members without it are not mapped.
            public ColumnMember[] Result() => (_attributed ? _mapped : _plain).ToArray();
        }


        private static string Literal(ExpressionSyntax e) => (e as LiteralExpressionSyntax)?.Token.ValueText;

        internal static bool Matches(AttributeSyntax attr, string[] names)
        {
            string n = BaseName(attr.Name);
            if (n == null) return false;
            foreach (var wanted in names)
                if (string.Equals(n, wanted, StringComparison.Ordinal) || string.Equals(n, wanted + "Attribute", StringComparison.Ordinal)) return true;
            return false;
        }

        internal static AttributeSyntax FindAttribute(SyntaxList<AttributeListSyntax> lists, string[] names)
        {
            foreach (var list in lists)
                foreach (var attr in list.Attributes)
                    if (Matches(attr, names)) return attr;
            return null;
        }
        private void Notify()
        {
            var alive = new List<IClassIndexListener>();
            lock (_listeners)
            {
                for (int i = _listeners.Count - 1; i >= 0; i--)
                {
                    if (_listeners[i].TryGetTarget(out var l)) alive.Add(l);
                    else _listeners.RemoveAt(i);
                }
            }
            foreach (var l in alive)
            {
                try { l.OnClassIndexChanged(); } catch (Exception) { }
            }
        }
    }
}
