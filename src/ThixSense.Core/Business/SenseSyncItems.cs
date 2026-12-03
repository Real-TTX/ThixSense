using MatCloud.Contract;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// ThixSense's items in the general sync of MatCloud (app "sense"), the same for every kind: one collection per <see cref="EntityKind"/>
/// (alerts, logs, computers, preferences – see <see cref="EntityKinds.Collection"/>), key = the GUID of the row, data = the record as JSON – the
/// same JSON the store keeps. The last writer wins by UpdatedAt (MatCloud's rule). No path of this computer is in an item (the CSV file of a log
/// stays in AppSettings.LogFiles).
/// </summary>
internal static class SenseSyncItems
{
    /// <summary>
    /// The item for a pending row (null when the row is gone meanwhile or too large for the cloud). A log too large with its samples goes without
    /// them ("nur auf &lt;Computer&gt;"): its name and statistics still reach every device.
    /// </summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        var collection = EntityKinds.Collection(row.Kind);
        var key = row.Id.ToString("D");
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = collection, Key = key, UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var data = SenseStore.ReadData(row.Kind, row.Id);
        if (data is not null && data.Length > SyncContract.MaxDataLength && row.Kind == EntityKind.Log)
        {
            data = WithoutSamples(data);
        }

        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = collection, Key = key, Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    public static int OrderOf(SyncItemDto item) => EntityKinds.FromCollection(item.Collection) is { } kind ? (int)kind : int.MaxValue;

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has).</summary>
    public static void Apply(SyncItemDto item)
    {
        if (EntityKinds.FromCollection(item.Collection) is not { } kind || !Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var local = SenseStore.StateOf(kind, id);
        if (local is { } known && known.Updated >= item.UpdatedAt)
        {
            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            if (local is { IsDeleted: true })
            {
                // deleted here and – later – in the cloud too: this computer's delete is settled, its tombstone goes
                SenseStore.Delete(kind, id, AppClock.Stamp(), keepTombstone: false);
                return;
            }

            if (local is not null)
            {
                SenseStore.Delete(kind, id, AppClock.Stamp(), keepTombstone: false);
                if (kind == EntityKind.Log)
                {
                    LogService.ForgetFile(id);
                }

                DataEvents.Raise(kind, id, isRemote: true);
            }

            return;
        }

        if (SenseStore.Deserialize(kind, item.Data) is not { } entity || entity.Id != id)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read");
            return;
        }

        SenseStore.Save(entity with { UpdateDate = item.UpdatedAt }, SyncState.Synced);
        DataEvents.Raise(kind, id, isRemote: true);
    }

    /// <summary>The JSON of a log without its samples (null when it cannot be read).</summary>
    private static string? WithoutSamples(string data) =>
        SenseStore.Deserialize(EntityKind.Log, data) is LogSession log ? SenseStore.Serialize(log with { Samples = null }) : null;
}
