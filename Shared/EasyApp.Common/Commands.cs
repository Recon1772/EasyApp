namespace EasyApp.Common;

/// <summary>
/// An action the user can run by name: from a menu, a key, a palette or search. Apps can derive
/// from it to add their own details (the file manager adds scopes).
/// </summary>
public class Command
{
    /// <summary>Stable id, e.g. "file.copy". Saved settings (key bindings, hidden items) refer to it, so never rename one.</summary>
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Category { get; init; }
    /// <summary>Extra words for search.</summary>
    public string Keywords { get; init; } = "";
    public required Action Execute { get; init; }
    public Func<bool>? CanExecute { get; init; }
    /// <summary>Clears or resets data without asking first. Such commands can't be run from the command line or a link.</summary>
    public bool Destructive { get; init; }
    /// <summary>Built-in shortcut, e.g. "Ctrl+Shift+P". Alternatives are separated by "|". Empty = none.</summary>
    public string DefaultGesture { get; init; } = "";
    /// <summary>The shortcut in use: the user's binding if there is one, otherwise <see cref="DefaultGesture"/>.</summary>
    public string Gesture { get; set; } = "";

    public bool CanRun => CanExecute?.Invoke() ?? true;

    /// <summary>The first alternative of <see cref="Gesture"/>, for display.</summary>
    public string GestureText => Gesture.Split('|')[0];

    public IEnumerable<string> Gestures => Gesture.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// A set of commands looked up by id. Running one never throws; errors go to <see cref="OnError"/>.
/// To add an action: <c>registry.Register(new Command { Id, Title, Category, DefaultGesture, Execute })</c>.
/// </summary>
public sealed class CommandRegistry<T> where T : Command
{
    private readonly List<T> _all = new();

    public IReadOnlyList<T> All => _all;

    public Action<T, Exception>? OnError { get; set; }

    /// <summary>The user's custom shortcuts (command id -> gesture), read on every Register/ReloadBindings.</summary>
    public Func<IDictionary<string, string>>? Bindings { get; set; }

    /// <summary>Adds the command, replacing any with the same id, and applies the user's binding.</summary>
    public void Register(T c)
    {
        _all.RemoveAll(x => x.Id == c.Id);
        ApplyBinding(c);
        _all.Add(c);
    }

    public T? Get(string id) => _all.FirstOrDefault(c => c.Id == id);

    /// <summary>Removes the commands that match (for actions made from user data, such as macros).</summary>
    public int RemoveWhere(Func<T, bool> match) => _all.RemoveAll(c => match(c));

    public void Clear() => _all.Clear();

    public void ReloadBindings()
    {
        foreach (var c in _all) ApplyBinding(c);
    }

    private void ApplyBinding(T c)
    {
        var b = Bindings?.Invoke();
        c.Gesture = b != null && b.TryGetValue(c.Id, out var g) ? g : c.DefaultGesture;
    }

    /// <summary>Runs the command with this id if it exists and can run now.</summary>
    public void Run(string id)
    {
        var c = Get(id);
        if (c != null && c.CanRun) Run(c);
    }

    /// <summary>Runs the command (without checking CanExecute), reporting any exception to OnError.</summary>
    public void Run(T c)
    {
        try { c.Execute(); }
        catch (Exception ex) { OnError?.Invoke(c, ex); }
    }

    /// <summary>
    /// The first other command that already uses any of <paramref name="gesture"/>'s alternatives, or null.
    /// <paramref name="normalize"/> turns "ctrl+shift+p" and "Shift+Ctrl+P" into the same text.
    /// </summary>
    public T? FindConflict(string gesture, T? except, Func<string, string> normalize)
    {
        return _all.FirstOrDefault(c => c != except && Overlaps(c.Gesture, gesture, normalize));
    }

    /// <summary>True when two "|"-separated gesture lists share at least one key combination.</summary>
    public static bool Overlaps(string a, string b, Func<string, string> normalize)
    {
        static IEnumerable<string> Parts(string s) => s.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Parts(a).Select(normalize).Intersect(Parts(b).Select(normalize), StringComparer.OrdinalIgnoreCase).Any();
    }

    /// <summary>
    /// Commands for a palette: only those that can run now. With no query, recently used ones come
    /// first (newest first) and the rest follow by category and title. With a query, fuzzy matches
    /// on "Title Category keywords", with a small boost for recent ones.
    /// </summary>
    public List<T> Search(string query, IReadOnlyList<string> recent)
    {
        var runnable = _all.Where(c => c.CanRun).ToList();
        int RecentRank(T c) { int i = IndexOf(recent, c.Id); return i < 0 ? int.MaxValue : i; }
        query = query.Trim();
        if (query.Length == 0)
            return runnable.OrderBy(RecentRank).ThenBy(c => c.Category).ThenBy(c => c.Title).ToList();
        return Fuzzy.Filter(runnable, query, c => $"{c.Title} {c.Category} {c.Keywords}")
            .Select(x => (x.Item, Score: x.Score + (RecentRank(x.Item) == int.MaxValue ? 0 : 15 - Math.Min(RecentRank(x.Item), 10))))
            .OrderByDescending(x => x.Score).ThenBy(x => x.Item.Title)
            .Select(x => x.Item).ToList();
    }

    private static int IndexOf(IReadOnlyList<string> list, string id)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == id) return i;
        return -1;
    }
}

/// <summary>Most-recently-used command ids, newest first. The list itself lives in each app's config.</summary>
public static class RecentCommands
{
    public const int Max = 8;

    public static void Touch(List<string> recent, string id)
    {
        recent.Remove(id);
        recent.Insert(0, id);
        if (recent.Count > Max) recent.RemoveRange(Max, recent.Count - Max);
    }
}
