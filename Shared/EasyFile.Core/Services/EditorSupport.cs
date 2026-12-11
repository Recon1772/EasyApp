using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace EasyFile.Services;

/// <summary>Syntax definitions (AvalonEdit's built-ins plus YAML/Batch/INI), recoloured for the Nothing palette.</summary>
public static class HighlightingService
{
    private static bool _loaded;
    private static bool? _coloredForLight;

    public static readonly (string Label, string Definition)[] Languages =
    {
        ("Plain text", ""), ("C#", "C#"), ("C / C++", "C++"), ("Java", "Java"), ("JavaScript / TypeScript", "JavaScript"),
        ("JSON", "Json"), ("HTML", "HTML"), ("CSS", "CSS"), ("XML / XAML", "XML"), ("YAML", "YAML"), ("Markdown", "MarkDown"),
        ("PowerShell", "PowerShell"), ("Batch", "Batch"), ("Python", "Python"), ("SQL", "TSQL"), ("INI / config", "INI"),
        ("PHP", "PHP"), ("VB", "VB"), ("Diff / patch", "Patch"),
    };

    private static readonly Dictionary<string, string> ByExt = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#", [".csx"] = "C#", [".c"] = "C++", [".h"] = "C++", [".cpp"] = "C++", [".hpp"] = "C++", [".cc"] = "C++", [".cxx"] = "C++",
        [".java"] = "Java", [".kt"] = "Java", [".js"] = "JavaScript", [".mjs"] = "JavaScript", [".cjs"] = "JavaScript", [".ts"] = "JavaScript",
        [".tsx"] = "JavaScript", [".jsx"] = "JavaScript", [".json"] = "Json", [".jsonc"] = "Json", [".html"] = "HTML", [".htm"] = "HTML",
        [".css"] = "CSS", [".scss"] = "CSS", [".less"] = "CSS", [".xml"] = "XML", [".xaml"] = "XML", [".csproj"] = "XML", [".props"] = "XML",
        [".targets"] = "XML", [".config"] = "XML", [".manifest"] = "XML", [".svg"] = "XML", [".xshd"] = "XML", [".resx"] = "XML",
        [".yaml"] = "YAML", [".yml"] = "YAML", [".md"] = "MarkDown", [".markdown"] = "MarkDown", [".ps1"] = "PowerShell", [".psm1"] = "PowerShell",
        [".psd1"] = "PowerShell", [".bat"] = "Batch", [".cmd"] = "Batch", [".py"] = "Python", [".pyw"] = "Python", [".sql"] = "TSQL",
        [".ini"] = "INI", [".cfg"] = "INI", [".conf"] = "INI", [".toml"] = "INI", [".properties"] = "INI", [".editorconfig"] = "INI",
        [".inf"] = "INI", [".reg"] = "INI", [".env"] = "INI", [".gitattributes"] = "INI", [".php"] = "PHP", [".vb"] = "VB",
        [".diff"] = "Patch", [".patch"] = "Patch",
    };

    public static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        var asm = typeof(HighlightingService).Assembly;
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.EndsWith(".xshd", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var s = asm.GetManifestResourceStream(name)!;
                using var reader = new XmlTextReader(s);
                var def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                string[] exts = def.Properties.TryGetValue("extensions", out var e) ? e.Split(';') : Array.Empty<string>();
                HighlightingManager.Instance.RegisterHighlighting(def.Name, exts, def);
            }
            catch (Exception ex) { Log.Error("Loading highlighting " + name, ex); }
        }
    }

    public static string? DefinitionNameFor(string path)
    {
        if (ByExt.TryGetValue(Path.GetExtension(path), out var n)) return n;
        return null;
    }

    public static IHighlightingDefinition? Get(string? name)
    {
        EnsureLoaded();
        Recolor();
        return string.IsNullOrEmpty(name) ? null : HighlightingManager.Instance.GetDefinition(name);
    }

    /// <summary>The stock colours are for white backgrounds; map them by role onto a calm palette per theme.</summary>
    public static void Recolor()
    {
        bool light = ThemeService.IsLight;
        if (_coloredForLight == light) return;
        _coloredForLight = light;
        Color comment = light ? Color.FromRgb(0x8A, 0x8A, 0x8A) : Color.FromRgb(0x6E, 0x6E, 0x6E);
        Color str = light ? Color.FromRgb(0x2E, 0x7D, 0x32) : Color.FromRgb(0xC3, 0xE8, 0x8D);
        Color num = light ? Color.FromRgb(0xC6, 0x28, 0x28) : Color.FromRgb(0xF7, 0x8C, 0x6C);
        Color kw = light ? Colors.Black : Colors.White;
        Color type = light ? Color.FromRgb(0x15, 0x65, 0xC0) : Color.FromRgb(0x82, 0xAA, 0xFF);
        Color pre = light ? Color.FromRgb(0x6A, 0x1B, 0x9A) : Color.FromRgb(0xC7, 0x92, 0xEA);
        Color attr = light ? Color.FromRgb(0xB2, 0x6A, 0x00) : Color.FromRgb(0xFF, 0xCB, 0x6B);
        Color punct = light ? Color.FromRgb(0x6E, 0x6E, 0x6E) : Color.FromRgb(0x9A, 0x9A, 0x9A);

        foreach (var def in HighlightingManager.Instance.HighlightingDefinitions)
        {
            foreach (var c in def.NamedHighlightingColors)
            {
                string n = c.Name.ToLowerInvariant();
                Color col;
                bool bold = false, italic = false;
                if (n.Contains("comment") || n.Contains("doc")) { col = comment; italic = true; }
                else if (n.Contains("string") || n.Contains("char") || n.Contains("attributevalue") || n == "code" || n.Contains("cdata")) col = str;
                else if (n.Contains("number") || n.Contains("digit") || n.Contains("bool") || n.Contains("null") || n.Contains("truefalse") || n.Contains("literal") || n.Contains("constant") || n.Contains("value")) col = num;
                else if (n.Contains("preprocessor") || n.Contains("variable") || n.Contains("decl") || n.Contains("doctype") || n.Contains("regex")) col = pre;
                else if (n.Contains("attribute") || n.Contains("fieldname") || n.Contains("property") || n.Contains("key") && !n.Contains("keyword")) col = attr;
                else if (n.Contains("punctuation") || n.Contains("operator") || n.Contains("slash") || n.Contains("assignment") || n.Contains("curly") || n.Contains("colon")) col = punct;
                else if (n.Contains("type") || n.Contains("tag") || n.Contains("class") || n.Contains("selector") || n.Contains("method") || n.Contains("function") || n.Contains("command") || n.Contains("namespace") || n.Contains("package") || n.Contains("label") || n.Contains("section")) col = type;
                else if (n.Contains("heading")) { col = kw; bold = true; }
                else if (n.Contains("added")) col = str;
                else if (n.Contains("removed")) col = num;
                else { col = kw; bold = n.Contains("keyword") || n.Contains("modifier") || n.Contains("statement") || n.Contains("visibility") || n.Contains("this") || n.Contains("access"); }
                if (n.Contains("emphasis")) { col = kw; bold = n.Contains("strong"); italic = !bold; }
                c.Foreground = new SimpleHighlightingBrush(col);
                c.Background = null;
                c.FontWeight = bold ? System.Windows.FontWeights.SemiBold : null;
                c.FontStyle = italic ? System.Windows.FontStyles.Italic : null;
            }
        }
    }
}

/// <summary>Folds {…} and […] blocks (C-like languages, JSON, CSS, PowerShell).</summary>
public sealed class BraceFoldingStrategy
{
    public IEnumerable<NewFolding> CreateNewFoldings(TextDocument doc)
    {
        var list = new List<NewFolding>();
        var stack = new Stack<(int Offset, char Open)>();
        string text = doc.Text;
        bool inString = false, inLineComment = false, inBlockComment = false;
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (inLineComment) { if (c == '\n') inLineComment = false; continue; }
            if (inBlockComment) { if (c == '*' && next == '/') { inBlockComment = false; i++; } continue; }
            if (inString) { if (c == '\\') i++; else if (c == quote || c == '\n') inString = false; continue; }
            if (c == '/' && next == '/') { inLineComment = true; continue; }
            if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
            if (c is '"' or '\'' or '`') { inString = true; quote = c; continue; }
            if (c is '{' or '[') stack.Push((i, c));
            else if ((c == '}' || c == ']') && stack.Count > 0)
            {
                var (start, _) = stack.Pop();
                if (doc.GetLineByOffset(start).LineNumber < doc.GetLineByOffset(i).LineNumber)
                    list.Add(new NewFolding(start, i + 1));
            }
        }
        list.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return list;
    }
}

/// <summary>Folds indented blocks (Python, YAML).</summary>
public sealed class IndentFoldingStrategy
{
    public IEnumerable<NewFolding> CreateNewFoldings(TextDocument doc)
    {
        var list = new List<NewFolding>();
        var stack = new Stack<(int Indent, int Offset)>();
        DocumentLine? lastNonEmpty = null;
        foreach (var line in doc.Lines)
        {
            string t = doc.GetText(line);
            if (t.Trim().Length == 0) continue;
            int indent = t.Length - t.TrimStart().Length;
            while (stack.Count > 0 && stack.Peek().Indent >= indent)
            {
                var (_, off) = stack.Pop();
                if (lastNonEmpty != null && lastNonEmpty.EndOffset > off) list.Add(new NewFolding(off, lastNonEmpty.EndOffset));
            }
            stack.Push((indent, line.EndOffset));
            lastNonEmpty = line;
        }
        while (stack.Count > 0)
        {
            var (_, off) = stack.Pop();
            if (lastNonEmpty != null && lastNonEmpty.EndOffset > off) list.Add(new NewFolding(off, lastNonEmpty.EndOffset));
        }
        list.RemoveAll(f => doc.GetLineByOffset(f.StartOffset).LineNumber == doc.GetLineByOffset(f.EndOffset).LineNumber);
        list.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return list;
    }
}

/// <summary>Copies a file into %APPDATA%\EasyFile\backups before it is overwritten; keeps the last 20 per file.</summary>
public static class BackupService
{
    public const int Keep = 20;

    public static string? Backup(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            Directory.CreateDirectory(ConfigService.BackupDir);
            string tag = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..8].ToLowerInvariant();
            string name = Path.GetFileName(path);
            string target = Path.Combine(ConfigService.BackupDir, $"{name}.{tag}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.bak");
            File.Copy(path, target, overwrite: false);
            var old = Directory.GetFiles(ConfigService.BackupDir, $"{name}.{tag}.*.bak").OrderByDescending(f => f).Skip(Keep).ToList();
            foreach (var o in old) try { File.Delete(o); } catch { }
            return target;
        }
        catch (Exception ex)
        {
            Log.Error("Backup before save failed for " + path, ex);
            return null;
        }
    }
}
