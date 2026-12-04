using Parrot.Web.Features.Dashboard.Catalog;

namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>Step 2: managing categories, as the web's CategoryManager (their order, renaming, a rename to another's name
/// joining the two, adding one before anything is in it, and deleting, which first asks where its items go). Nothing
/// changes until Save, and then as the web's page applies it: each item moved, then the order saved.</summary>
public partial class ProductsPage
{
    private sealed class CategoryRow
    {
        public string Key { get; } = Guid.NewGuid().ToString("N");
        public string? Original { get; init; }
        public string Name { get; set; } = "";
        public bool Deleting { get; set; }
        public string MoveTo { get; set; } = "";
    }

    private List<CategoryRow> _rows = [];
    private CategoryRow? _moving;
    private bool _categoriesSaving;

    private void OpenManage()
    {
        _rows = [.. _categories.Select(category => new CategoryRow { Original = category, Name = category })];
        _sheetError = null;
        _sheet = ListSheet.Manage;
    }

    private int ItemsIn(CategoryRow row) => row.Original is { } name ? (_items ?? []).Count(item => InCategory(item, name)) : 0;

    private string RowCount(CategoryRow row) => ItemsIn(row) switch { 0 => "Empty", 1 => "1 item", var count => $"{count} items" };

    // A rename to a name another row has: the two become one (as the web).
    private string? RowNote(CategoryRow row)
    {
        var name = row.Name.Trim();
        if (name.Length == 0) return "Give it a name, or delete it";
        if (name.Length > 40 && name != row.Original) return "Keep the name to 40 characters or fewer";
        var other = _rows.FirstOrDefault(other => other != row && !other.Deleting && string.Equals(other.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase));
        if (other is null) return row.Original is not null && name != row.Original ? $"Was {row.Original}" : null;
        return _rows.IndexOf(other) < _rows.IndexOf(row) ? $"Joins {other.Name.Trim()}" : null;
    }

    private void MoveRow(int index, int by)
    {
        var to = index + by;
        if (to < 0 || to >= _rows.Count) return;
        (_rows[index], _rows[to]) = (_rows[to], _rows[index]);
    }

    // Empty or new: nothing to move, so it just goes.
    private void StartDelete(CategoryRow row)
    {
        if (ItemsIn(row) == 0) { _rows.Remove(row); return; }
        row.Deleting = true;
        row.MoveTo = string.Empty;
    }

    private void AddRow() => _rows.Add(new CategoryRow());

    private async Task SaveCategoriesAsync()
    {
        if (_categoriesSaving) return;
        if (_rows.Any(row => !row.Deleting && (string.IsNullOrWhiteSpace(row.Name) || row.Name.Trim().Length > 40 && row.Name.Trim() != row.Original)))
        { _sheetError = "Use category names of 1 to 40 characters."; return; }
        // Moves for deleted ones, renames for the rest; the order is what is left.
        var moves = new Dictionary<string, string>(StringComparer.CurrentCulture);
        foreach (var row in _rows.Where(row => row.Original is not null))
        {
            var target = row.Deleting ? row.MoveTo : row.Name.Trim();
            if (target != row.Original) moves[row.Original!] = target;
        }
        foreach (var removed in _categories.Where(category => _rows.All(row => row.Original != category))) moves[removed] = string.Empty;
        var changes = new CategoryChanges(
            [.. _rows.Where(row => !row.Deleting).Select(row => row.Name.Trim()).Where(name => name.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)],
            moves);

        _categoriesSaving = true; _sheetError = null;
        try
        {
            foreach (var item in _items ?? [])
            {
                var from = changes.Moves.Keys.FirstOrDefault(name => InCategory(item, name));
                if (from is null) continue;
                var moved = item.Copy();
                moved.Group = changes.Moves[from];
                await Store.SaveAsync(moved, _life.Token);
            }
            await Store.SaveCategoriesAsync(changes.Order, _life.Token);
            _sheet = ListSheet.None;
            Toasts.Show("Categories saved.");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _sheetError = "We couldn't save every change. Check your connection and try again.";
        }
        finally { _categoriesSaving = false; await ReadAsync(); }
    }
}
