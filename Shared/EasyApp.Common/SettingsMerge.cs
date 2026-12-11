using System.Text.Json.Nodes;

namespace EasyApp.Common;

/// <summary>
/// Puts the changes made in a settings window on top of the settings as they are now, so changes made elsewhere while
/// the window was open (palette, tray, another process) are kept. A change is found by comparing the window's JSON
/// when it opened (<c>before</c>) with its JSON at save (<c>after</c>), down to single object fields, dictionary
/// entries and list items. List items that have an "id", "key" or "name" are matched by it (an edited item is a change
/// to that item's fields); other items are matched by value. A list the window reordered is replaced as a whole.
/// When the target also differs from <c>before</c> at a changed place, the window's value wins and the place is
/// reported to <c>conflict</c>.
/// </summary>
public static class SettingsMerge
{
    private static readonly string[] IdentityNames = { "id", "key", "name" };

    /// <summary>Applies the changes from <paramref name="before"/> to <paramref name="after"/> onto <paramref name="target"/> (changed in place).</summary>
    public static void Apply(JsonObject before, JsonObject after, JsonObject target, Action<string>? conflict = null) =>
        MergeObject(before, after, target, "", conflict ?? (_ => { }));

    private static JsonNode? Merge(JsonNode? before, JsonNode? after, JsonNode? target, string path, Action<string> conflict)
    {
        if (JsonNode.DeepEquals(before, after)) return target;
        if (before is JsonObject bo && after is JsonObject ao && target is JsonObject to)
        {
            MergeObject(bo, ao, to, path, conflict);
            return to;
        }
        if (before is JsonArray ba && after is JsonArray aa && target is JsonArray ta && MergeList(ba, aa, ta, path, conflict))
            return ta;
        if (!JsonNode.DeepEquals(target, before) && !JsonNode.DeepEquals(target, after)) conflict(path);
        return after?.DeepClone();
    }

    private static void MergeObject(JsonObject before, JsonObject after, JsonObject target, string path, Action<string> conflict)
    {
        foreach (string key in before.Select(p => p.Key).Union(after.Select(p => p.Key)).ToList())
        {
            bool inBefore = before.TryGetPropertyValue(key, out var b), inAfter = after.TryGetPropertyValue(key, out var a);
            if (inBefore == inAfter && JsonNode.DeepEquals(b, a)) continue;
            string sub = path.Length == 0 ? key : path + "." + key;
            bool inTarget = target.TryGetPropertyValue(key, out var t);
            if (!inAfter) // removed in the window
            {
                if (inTarget && !JsonNode.DeepEquals(t, b)) conflict(sub);
                target.Remove(key);
            }
            else if (!inBefore || !inTarget) // added in the window, or removed elsewhere meanwhile
            {
                if (inTarget ? !JsonNode.DeepEquals(t, a) : inBefore) conflict(sub);
                target[key] = a?.DeepClone();
            }
            else
            {
                var merged = Merge(b, a, t, sub, conflict);
                if (!ReferenceEquals(merged, t)) target[key] = merged;
            }
        }
    }

    /// <summary>Item-level merge. False when the window reordered the items it kept (the caller then replaces the list).</summary>
    private static bool MergeList(JsonArray before, JsonArray after, JsonArray target, string path, Action<string> conflict)
    {
        string? id = IdentityOf(before, after, target);
        return id != null ? MergeKeyedList(before, after, target, id, path, conflict) : MergeValueList(before, after, target, path);
    }

    /// <summary>The identity field every object item in the three lists has (unique within each list), or null.</summary>
    private static string? IdentityOf(params JsonArray[] lists)
    {
        foreach (string name in IdentityNames)
            if (lists.All(l => l.All(i => KeyOf(i, name) != null) && l.Select(i => KeyOf(i, name)).Distinct(StringComparer.Ordinal).Count() == l.Count))
                return lists.Any(l => l.Count > 0) ? name : null;
        return null;
    }

    private static string? KeyOf(JsonNode? item, string name) =>
        item is JsonObject o && o.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue(out string? s) ? s : null;

    private static bool MergeKeyedList(JsonArray before, JsonArray after, JsonArray target, string id, string path, Action<string> conflict)
    {
        var beforeIds = before.Select(i => KeyOf(i, id)!).ToList();
        var afterIds = after.Select(i => KeyOf(i, id)!).ToList();
        bool reordered = !beforeIds.Where(afterIds.Contains).SequenceEqual(afterIds.Where(beforeIds.Contains));

        foreach (string gone in beforeIds.Except(afterIds))
        {
            int at = IndexOfKey(target, id, gone);
            if (at < 0) continue;
            if (!JsonNode.DeepEquals(target[at], before[beforeIds.IndexOf(gone)])) conflict($"{path}[{gone}]");
            target.RemoveAt(at);
        }
        for (int i = 0; i < after.Count; i++)
        {
            string key = afterIds[i];
            int at = IndexOfKey(target, id, key);
            int was = beforeIds.IndexOf(key);
            if (was >= 0 && at >= 0)
            {
                var merged = Merge(before[was], after[i], target[at], $"{path}[{key}]", conflict);
                if (!ReferenceEquals(merged, target[at])) { target.RemoveAt(at); target.Insert(at, merged); }
            }
            else if (at >= 0) // added in the window and elsewhere
            {
                if (!JsonNode.DeepEquals(target[at], after[i])) { conflict($"{path}[{key}]"); target[at] = after[i]?.DeepClone(); }
            }
            else
            {
                if (was >= 0) conflict($"{path}[{key}]"); // removed elsewhere, changed in the window
                target.Insert(InsertAt(target, after, i, n => IndexOfKey(target, id, KeyOf(n, id)!)), after[i]?.DeepClone());
            }
        }
        if (reordered)
        {
            // The window's order for its items; items only added elsewhere go last.
            var items = target.ToList();
            target.Clear();
            foreach (var item in items.OrderBy(n => afterIds.IndexOf(KeyOf(n, id)!) is int k and >= 0 ? k : int.MaxValue))
                target.Add(item);
        }
        return true;
    }

    private static bool MergeValueList(JsonArray before, JsonArray after, JsonArray target, string path)
    {
        // Pair up equal items (duplicates counted once each); the unpaired ones were removed or added in the window.
        var keptBefore = new bool[before.Count];
        var keptAfter = new bool[after.Count];
        for (int i = 0; i < after.Count; i++)
            for (int j = 0; j < before.Count; j++)
                if (!keptBefore[j] && JsonNode.DeepEquals(before[j], after[i])) { keptBefore[j] = keptAfter[i] = true; break; }
        var survivorsBefore = before.Where((_, j) => keptBefore[j]).ToList();
        var survivorsAfter = after.Where((_, i) => keptAfter[i]).ToList();
        if (!survivorsBefore.Zip(survivorsAfter).All(p => JsonNode.DeepEquals(p.First, p.Second))) return false; // reordered

        for (int j = 0; j < before.Count; j++)
        {
            if (keptBefore[j]) continue;
            int at = IndexOfValue(target, before[j]);
            if (at >= 0) target.RemoveAt(at); // already gone elsewhere: nothing to do
        }
        for (int i = 0; i < after.Count; i++)
        {
            if (keptAfter[i] || IndexOfValue(target, after[i]) >= 0) continue; // added elsewhere too
            target.Insert(InsertAt(target, after, i, n => IndexOfValue(target, n)), after[i]?.DeepClone());
        }
        return true;
    }

    /// <summary>Right after the nearest earlier item of <paramref name="after"/> that the target has; else first.</summary>
    private static int InsertAt(JsonArray target, JsonArray after, int i, Func<JsonNode?, int> find)
    {
        for (int k = i - 1; k >= 0; k--)
            if (find(after[k]) is int at and >= 0) return at + 1;
        return 0;
    }

    private static int IndexOfKey(JsonArray list, string id, string key)
    {
        for (int i = 0; i < list.Count; i++) if (KeyOf(list[i], id) == key) return i;
        return -1;
    }

    private static int IndexOfValue(JsonArray list, JsonNode? value)
    {
        for (int i = 0; i < list.Count; i++) if (JsonNode.DeepEquals(list[i], value)) return i;
        return -1;
    }
}

/// <summary>Saving a settings file failed; <see cref="Exception.Message"/> says why in words a user can read.</summary>
public sealed class SettingsSaveException : Exception
{
    public SettingsSaveException(string message, Exception? inner = null) : base(message, inner) { }
}
