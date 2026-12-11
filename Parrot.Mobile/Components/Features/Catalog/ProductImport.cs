using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>
/// What's being brought in (designer, 23 November 2026, step 3: posts, a post link or a photo of a price list, as the
/// web's review): one draft each, held while the person checks them on the item page and comes back to the list. It
/// lives for the app session, so going back and forth between an item and the list keeps every edit. Posts already
/// brought in and new-post notices put off are remembered here too, as the web's page does.
/// </summary>
public sealed class ProductImport
{
    public enum Kind { Posts, Link, List }

    public Kind From { get; private set; }
    public List<ReviewDraft> Drafts { get; } = [];
    public ReviewSource? Source { get; private set; }
    /// <summary>One id for everything brought in this time, so the activity log shows them as one import.</summary>
    public CatalogImportTag? Tag { get; private set; }
    /// <summary>Posts already brought in: left out the next time posts are chosen.</summary>
    public HashSet<string> Brought { get; } = [];
    /// <summary>Posts the person has seen or put off: not offered again as new.</summary>
    public HashSet<string> Seen { get; } = [];

    public bool Active => Drafts.Count > 0;
    /// <summary>One item from a link: checked and added from its page, without the list.</summary>
    public bool Single => From == Kind.Link && Drafts.Count == 1;

    public void Start(Kind from, IEnumerable<ReviewDraft> drafts, ReviewSource? source)
    {
        From = from;
        Drafts.Clear();
        Drafts.AddRange(drafts);
        Source = source;
        Tag = CatalogImportTag.For(source);
    }

    public ReviewDraft? Find(string key) => Drafts.FirstOrDefault(draft => draft.Key == key);

    /// <summary>The next included item still to check after this one, or null when they're all checked.</summary>
    public ReviewDraft? NextToReview(string after)
    {
        var index = Drafts.FindIndex(draft => draft.Key == after);
        return Drafts.Skip(index + 1).Concat(Drafts.Take(Math.Max(0, index))).FirstOrDefault(draft => draft.Include && !draft.Ready);
    }

    public ReviewDraft? Previous(string before)
    {
        var index = Drafts.FindIndex(draft => draft.Key == before);
        return index > 0 ? Drafts[index - 1] : null;
    }

    public int Number(string key) => Drafts.FindIndex(draft => draft.Key == key) + 1;

    public void Clear() { Drafts.Clear(); Source = null; }
}
