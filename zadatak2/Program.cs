using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using DotNetEnv;

namespace zadatak2
{
    class Program
    {
        private static int Port;
        private static readonly int BufferSize = 10;
        private static readonly int MaxConcurrentTasks = 4;

        private static RequestBuffer _buffer = null!;
        private static SearchCache _cache = null!;
        private static FileSearcher _searcher = null!;

        private static SemaphoreSlim _concurrencyLimiter = null!;

        private static readonly ConcurrentDictionary<Task, byte> _activeTasks = new();

        private static HttpListener _listener = null!;
        private static Thread _dispatcherThread = null!;
        private static volatile bool _running = true;
        private static int _shutdownStarted = 0;

        static void Main(string[] args)
        {
            Env.Load();
            string? envPort = Environment.GetEnvironmentVariable("PORT");
            if (!int.TryParse(envPort, out Port))
            {
                Port = 5050;
            }

            string rootPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "root");
            if (!Directory.Exists(rootPath))
            {
                Directory.CreateDirectory(rootPath);
            }

            _buffer = new RequestBuffer(BufferSize);
            _cache = new SearchCache();
            _searcher = new FileSearcher(rootPath);
            _concurrencyLimiter = new SemaphoreSlim(MaxConcurrentTasks, MaxConcurrentTasks);

            _dispatcherThread = new Thread(DispatcherLoop)
            {
                IsBackground = true,
                Name = "Dispatcher"
            };
            _dispatcherThread.Start();

            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{Port}/");

            Console.CancelKeyPress += (sender, e) =>
            {
                e.Cancel = true;
                ThreadSafeLogger.Log("Primljen signal za gasenje (Ctrl+C). Pokrecem graceful shutdown...");
                _running = false;
                try { _listener.Stop(); } catch { }
            };

            try
            {
                _listener.Start();
                ThreadSafeLogger.Log($"Server pokrenut na portu {Port}...");
                ThreadSafeLogger.Log($"Root direktorijum: {rootPath}");

                while (_running)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = _listener.GetContext();
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }

                    ThreadSafeLogger.Log($"Pristigao zahtev: {context.Request.Url?.AbsolutePath}");
                    _buffer.Add(context);
                }
            }
            catch (Exception ex)
            {
                ThreadSafeLogger.LogError($"Greska u radu servera: {ex.Message}");
            }

            Shutdown();
            ThreadSafeLogger.Log("Server zaustavljen.");
        }

        private static void DispatcherLoop()
        {
            while (true)
            {
                HttpListenerContext? context = _buffer.Remove();
                if (context == null)
                {
                    break;
                }
                _concurrencyLimiter.Wait();

                Task processingTask = ProcessRequestAsync(context);
                _activeTasks.TryAdd(processingTask, 0);

                processingTask.ContinueWith(t =>
                {
                    _concurrencyLimiter.Release();
                    _activeTasks.TryRemove(t, out _);

                    if (t.IsFaulted)
                    {
                        ThreadSafeLogger.LogError(
                            $"Task obrade neuspesan: {t.Exception?.GetBaseException().Message}");
                    }
                });
            }
        }
        private static async Task ProcessRequestAsync(HttpListenerContext context)
        {
            string query = context.Request.Url?.AbsolutePath.TrimStart('/') ?? string.Empty;

            if (string.IsNullOrEmpty(query) || query == "favicon.ico")
            {
                context.Response.Close();
                return;
            }

            ThreadSafeLogger.Log($"Obrada zapoceta za upit: {query}");

            string htmlResponse = await _cache.GetOrAddAsync(query, () => _searcher.SearchAsync(query));

            byte[] buffer = System.Text.Encoding.UTF8.GetBytes(htmlResponse);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;

            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            context.Response.OutputStream.Close();

            ThreadSafeLogger.Log($"Obrada zavrsena za upit: {query}");
        }

        private static void Shutdown()
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) == 1)
            {
                return;
            }

            try { _listener.Stop(); } catch { }

            _buffer.Complete();
            _dispatcherThread.Join();

            try
            {
                Task[] pending = _activeTasks.Keys.ToArray();
                if (pending.Length > 0)
                {
                    Task.WaitAll(pending, TimeSpan.FromSeconds(30));
                }
            }
            catch { }

            _cache.Dispose();

            try { _listener.Close(); } catch { }

            ThreadSafeLogger.Log("Graceful shutdown zavrsen: dispecer, taskovi i kes zaustavljeni.");
        }
    }
}
