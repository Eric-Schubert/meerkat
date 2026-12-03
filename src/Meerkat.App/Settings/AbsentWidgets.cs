namespace Meerkat.App.Settings;

/// <summary>
/// Keeps what the user chose for widgets that are not there at the moment, such as those of a plugin
/// that could not be loaded: storing the choices for the others must not forget theirs.
/// </summary>
public static class AbsentWidgets
{
    /// <summary>The widgets to store as disabled: those switched off now, and absent ones that were switched off before.</summary>
    public static List<string> KeepDisabled(IEnumerable<string> stored, IReadOnlyCollection<string> present, IEnumerable<string> disabled) =>
        [.. stored.Where(id => !present.Contains(id)), .. disabled];

    /// <summary>The order to store: that of the present widgets, with each absent one still behind the one it followed.</summary>
    public static List<string> KeepOrder(IEnumerable<string> stored, IEnumerable<string> present)
    {
        List<string> order = [.. present];
        var previous = -1;
        foreach (var id in stored)
        {
            var index = order.IndexOf(id);
            if (index < 0)
            {
                index = previous + 1;
                order.Insert(index, id);
            }

            previous = index;
        }

        return order;
    }
}
