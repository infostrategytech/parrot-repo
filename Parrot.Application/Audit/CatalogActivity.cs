using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Application.Audit;

/// <summary>
/// A message on the catalog service's <c>catalog.events</c> topic, as much of it as the activity log reads. Named as
/// the catalog sends it (its CatalogEventMessage): <c>tenant_id</c> is the account that owns the workspace,
/// <c>workspace_id</c> the business, <c>user_id</c> who made the change.
/// </summary>
public sealed record CatalogEventMessage(
    [property: JsonPropertyName("event_id")] Guid EventId,
    [property: JsonPropertyName("tenant_id")] string? TenantId,
    [property: JsonPropertyName("workspace_id")] Guid? WorkspaceId,
    [property: JsonPropertyName("user_id")] string? UserId,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("occurred_at")] DateTime OccurredAt,
    [property: JsonPropertyName("payload")] JsonElement Payload);

/// <summary>
/// Turns the catalog's ItemActivity events (one per add, edit, publish or delete on the Products &amp; Services
/// screens) into activity log entries. Every other catalog event is about rows, not people's actions, and is skipped.
/// </summary>
public static class CatalogActivity
{
    public const string ItemActivityType = "ItemActivity";

    /// <summary>
    /// One item saved as part of an import (it carries import_id): its import, where the items came from, the item's
    /// name and whether it was added or updated. Null for a save of its own, or an action that isn't one of those.
    /// </summary>
    public static (AuditImport Entry, string Name, bool Added)? ToImportedItem(CatalogEventMessage message)
    {
        if (ToImport(message) is not { } item
            || !Guid.TryParse(Text(message.Payload, "import_id"), out Guid importId) || importId == Guid.Empty
            || item.Action is not (AuditActions.CatalogItemAdded or AuditActions.CatalogItemEdited or AuditActions.CatalogItemPublished))
        {
            return null;
        }

        return (item with { Id = importId, Action = AuditActions.CatalogItemsImported, Subject = Text(message.Payload, "import_source") ?? "an import", Changes = [] },
            item.Subject ?? "an item",
            item.Action == AuditActions.CatalogItemAdded);
    }

    /// <summary>The log entry for <paramref name="message"/>, or null when it isn't a person's action on an item.</summary>
    public static AuditImport? ToImport(CatalogEventMessage message)
    {
        if (message.Type != ItemActivityType || message.Payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement p = message.Payload;
        string? action = Text(p, "action") switch
        {
            "added" => AuditActions.CatalogItemAdded,
            "edited" => AuditActions.CatalogItemEdited,
            "published" => AuditActions.CatalogItemPublished,
            "deleted" => AuditActions.CatalogItemDeleted,
            "availability" => AuditActions.CatalogItemAvailability,
            _ => null,
        };
        if (action is null)
        {
            return null;
        }

        List<AuditChange> changes = [];
        if (p.TryGetProperty("changes", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement c in list.EnumerateArray())
            {
                if (c.ValueKind == JsonValueKind.Object && Text(c, "field") is { } field)
                {
                    changes.Add(new AuditChange(field, Text(c, "from"), Text(c, "to")));
                }
            }
        }

        return new AuditImport(
            message.EventId,
            message.OccurredAt,
            message.WorkspaceId is { } w && w != Guid.Empty ? w.ToString("D") : null,
            string.IsNullOrWhiteSpace(message.TenantId) ? null : message.TenantId,
            string.IsNullOrWhiteSpace(message.UserId) ? null : message.UserId,
            action,
            Text(p, "name") ?? "an item",
            Changes: changes,
            Client: Text(p, "client"),
            Device: Text(p, "device"));
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
