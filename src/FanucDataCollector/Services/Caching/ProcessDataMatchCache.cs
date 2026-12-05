using Microsoft.Extensions.Caching.Memory;

namespace FanucDataCollector.Services.Caching
{
    public sealed class ProcessDataMatchCache : IProcessDataMatchCache
    {
        private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);
        private readonly IMemoryCache _cache;
        private readonly object _gate = new();
        private readonly Dictionary<long, string> _sheetIdToDevice = new();

        public ProcessDataMatchCache(IMemoryCache cache)
        {
            _cache = cache;
        }

        private static string ProcessDeviceKey(string deviceName) =>
            $"match:process:device:{(deviceName ?? "").Trim().ToLowerInvariant()}";

        private static string SegmentKey(long id) => $"match:segment:{id}";
        private static string LookupKey(long id) => $"match:lookup:{id}";

        public bool TryGetProcessSheets(string deviceName, out ProcessSheetMatchSnapshot? snapshot)
        {
            if (_cache.TryGetValue(ProcessDeviceKey(deviceName), out ProcessSheetMatchSnapshot? hit) && hit != null)
            {
                snapshot = hit;
                return true;
            }
            snapshot = null;
            return false;
        }

        public void SetProcessSheets(string deviceName, ProcessSheetMatchSnapshot snapshot)
        {
            var key = ProcessDeviceKey(deviceName);
            _cache.Set(key, snapshot, DefaultTtl);
            lock (_gate)
            {
                foreach (var s in snapshot.Sheets)
                    _sheetIdToDevice[s.Id] = deviceName;
            }
        }

        public void InvalidateProcessSheets(string deviceName)
        {
            _cache.Remove(ProcessDeviceKey(deviceName));
            lock (_gate)
            {
                var ids = _sheetIdToDevice.Where(kv =>
                        string.Equals(kv.Value, deviceName, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Key).ToList();
                foreach (var id in ids) _sheetIdToDevice.Remove(id);
            }
        }

        public void InvalidateProcessSheet(long sheetId)
        {
            string? device;
            lock (_gate)
            {
                _sheetIdToDevice.TryGetValue(sheetId, out device);
                _sheetIdToDevice.Remove(sheetId);
            }
            if (!string.IsNullOrEmpty(device))
                InvalidateProcessSheets(device);
        }

        public bool TryGetSegmentLibrary(long libraryId, out SegmentLibraryMatchSnapshot? snapshot)
        {
            if (_cache.TryGetValue(SegmentKey(libraryId), out SegmentLibraryMatchSnapshot? hit) && hit != null)
            {
                snapshot = hit;
                return true;
            }
            snapshot = null;
            return false;
        }

        public void SetSegmentLibrary(long libraryId, SegmentLibraryMatchSnapshot snapshot)
            => _cache.Set(SegmentKey(libraryId), snapshot, DefaultTtl);

        public void InvalidateSegmentLibrary(long libraryId)
            => _cache.Remove(SegmentKey(libraryId));

        public bool TryGetLookupTable(long tableId, out LookupTableMatchSnapshot? snapshot)
        {
            if (_cache.TryGetValue(LookupKey(tableId), out LookupTableMatchSnapshot? hit) && hit != null)
            {
                snapshot = hit;
                return true;
            }
            snapshot = null;
            return false;
        }

        public void SetLookupTable(long tableId, LookupTableMatchSnapshot snapshot)
            => _cache.Set(LookupKey(tableId), snapshot, DefaultTtl);

        public void InvalidateLookupTable(long tableId)
            => _cache.Remove(LookupKey(tableId));
    }
}
