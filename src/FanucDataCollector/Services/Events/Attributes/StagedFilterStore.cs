using System.Collections.Concurrent;

namespace FanucDataCollector.Services.Events.Attributes
{
    /// <summary>
    /// 设备级查表暂存：同一设备上不同动作流/规则串执行后仍可被后续「读缝隙/下发」按名引用。
    /// </summary>
    public interface IStagedFilterStore
    {
        void Upsert(string deviceName, StagedFilterEntry entry);
        IReadOnlyList<StagedFilterEntry> List(string? deviceName = null);
        IReadOnlyList<StagedFilterEntry> Resolve(
            string deviceName,
            IEnumerable<string>? names,
            long? sheetId = null,
            long? libraryId = null);
    }

    public class StagedFilterStore : IStagedFilterStore
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, StagedFilterEntry>> _byDevice =
            new(StringComparer.OrdinalIgnoreCase);

        public void Upsert(string deviceName, StagedFilterEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Name)) return;
            var device = (deviceName ?? "").Trim();
            if (string.IsNullOrEmpty(device)) device = "_";

            var bag = _byDevice.GetOrAdd(device, _ => new ConcurrentDictionary<string, StagedFilterEntry>(StringComparer.OrdinalIgnoreCase));
            var clone = new StagedFilterEntry
            {
                Name = entry.Name.Trim(),
                Purpose = entry.Purpose,
                SheetId = entry.SheetId,
                LibraryId = entry.LibraryId,
                AttributeKey = entry.AttributeKey,
                Value = entry.Value,
                FromColumn = entry.FromColumn
            };
            bag[clone.Name] = clone;
        }

        public IReadOnlyList<StagedFilterEntry> List(string? deviceName = null)
        {
            var list = new List<StagedFilterEntry>();
            var device = (deviceName ?? "").Trim();
            if (!string.IsNullOrEmpty(device) && _byDevice.TryGetValue(device, out var bag))
            {
                list.AddRange(bag.Values);
                return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }

            foreach (var d in _byDevice.Values)
                list.AddRange(d.Values);
            return list
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Last())
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public IReadOnlyList<StagedFilterEntry> Resolve(
            string deviceName,
            IEnumerable<string>? names,
            long? sheetId = null,
            long? libraryId = null)
        {
            var nameSet = names?
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            IEnumerable<StagedFilterEntry> src = List(deviceName);
            if (nameSet != null && nameSet.Count > 0)
                src = src.Where(s => nameSet.Contains(s.Name));

            var result = new List<StagedFilterEntry>();
            foreach (var s in src)
            {
                if (sheetId is > 0 && s.SheetId is > 0 && s.SheetId != sheetId) continue;
                if (libraryId is > 0 && s.LibraryId is > 0 && s.LibraryId != libraryId) continue;
                result.Add(s);
            }
            return result;
        }
    }
}
