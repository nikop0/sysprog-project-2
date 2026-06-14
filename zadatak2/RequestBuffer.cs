using System;
using System.Net;
using System.Threading;

namespace zadatak2
{
    internal class RequestBuffer
    {
        private readonly int N;
        private readonly HttpListenerContext?[] buffer;
        private int count = 0;
        private int next_read = 0;
        private int next_write = 0;

        private readonly object _lock = new();
        private bool _completed = false;

        public RequestBuffer(int n)
        {
            this.N = n;
            this.buffer = new HttpListenerContext?[this.N];
        }

        public void Add(HttpListenerContext context)
        {
            lock (_lock)
            {
                while (count >= N && !_completed)
                {
                    Monitor.Wait(_lock);
                }

                if (_completed)
                {
                    return;
                }

                buffer[next_write] = context;
                next_write = (next_write + 1) % N;
                count++;

                Monitor.PulseAll(_lock);
            }
        }

        public HttpListenerContext? Remove()
        {
            lock (_lock)
            {
                while (count == 0 && !_completed)
                {
                    Monitor.Wait(_lock);
                }

                if (count == 0 && _completed)
                {
                    return null;
                }

                HttpListenerContext? context = buffer[next_read];
                buffer[next_read] = null;
                next_read = (next_read + 1) % N;
                count--;

                Monitor.PulseAll(_lock);

                return context;
            }
        }

        public void Complete()
        {
            lock (_lock)
            {
                _completed = true;
                Monitor.PulseAll(_lock);
            }
        }
    }
}
