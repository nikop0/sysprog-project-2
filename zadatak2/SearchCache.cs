using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace zadatak2
{
    internal class SearchCache : IDisposable
    {
        private readonly Dictionary<string, (string Result, DateTime Expiry)> _cache = new();

        private readonly Dictionary<string, Task<string>> _inflight = new();

        private readonly object _lock = new();

        private readonly TimeSpan _cacheDuration;
        private readonly TimeSpan _evictionInterval;

        private readonly CancellationTokenSource _cts = new();
        private readonly Task _evictionTask;

        public SearchCache()
            : this(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1))
        {
        }

        public SearchCache(TimeSpan cacheDuration, TimeSpan evictionInterval)
        {
            _cacheDuration = cacheDuration;
            _evictionInterval = evictionInterval;
            _evictionTask = EvictionLoopAsync(_cts.Token);
        }

        public Task<string> GetOrAddAsync(string query, Func<Task<string>> searchFactory)
        {
            lock (_lock)
            {
                if (_cache.TryGetValue(query, out var entry) && DateTime.Now < entry.Expiry)
                {
                    return Task.FromResult(entry.Result);
                }

                if (_inflight.TryGetValue(query, out var running))
                {
                    return running;
                }

                Task<string> compute = Task.Run(searchFactory);
                _inflight[query] = compute;

                compute.ContinueWith(t =>
                {
                    lock (_lock)
                    {
                        if (t.IsCompletedSuccessfully)
                        {
                            _cache[query] = (t.Result, DateTime.Now.Add(_cacheDuration));
                        }
                        _inflight.Remove(query);
                    }
                });

                return compute;
            }
        }

        private async Task EvictionLoopAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(_evictionInterval, token);

                    DateTime now = DateTime.Now;
                    lock (_lock)
                    {
                        var expiredKeys = new List<string>();
                        foreach (var kvp in _cache)
                        {
                            if (now >= kvp.Value.Expiry)
                            {
                                expiredKeys.Add(kvp.Key);
                            }
                        }

                        foreach (var key in expiredKeys)
                        {
                            _cache.Remove(key);
                            ThreadSafeLogger.Log($"[KES] Istekla stavka obrisana iz kesa: '{key}'");
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _evictionTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }
}
