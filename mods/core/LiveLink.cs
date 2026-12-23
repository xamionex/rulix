using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Rulix
{
    /// <summary>
    /// The connection to the app: one JSON object per line over a local socket.
    /// The port and a random token are written to link.json, so only programs that can read the game folder get in.
    /// </summary>
    public sealed class LiveLink
    {
        private const int MaxLine = 8 * 1024 * 1024;
        private const int MaxQueuedLines = 4000;

        private readonly string _linkFile;
        private readonly string _token;
        private readonly Action<string> _log;
        private readonly Queue<KeyValuePair<int, Dictionary<string, object>>> _incoming = new Queue<KeyValuePair<int, Dictionary<string, object>>>();
        private readonly Queue<string> _outgoing = new Queue<string>();
        private readonly object _lock = new object();
        private TcpListener _listener;
        private int _connection;
        private bool _connected;

        public LiveLink(string linkFile, Action<string> log)
        {
            _linkFile = linkFile;
            _log = log;
            var bytes = new byte[24];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            _token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        public void Start()
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                File.WriteAllText(_linkFile, JsonWriter.Write(JsonWriter.Obj("port", port, "token", _token)));
                Background(Accept, "Rulix link");
            }
            catch (Exception e)
            {
                _log("The app can't connect, rules still work: " + e.Message);
            }
        }

        public bool Connected { get { lock (_lock) return _connected; } }

        /// <summary>Send to the app. Dropped when no app is connected.</summary>
        public void Send(Dictionary<string, object> message)
        {
            lock (_lock)
            {
                if (!_connected || _outgoing.Count >= MaxQueuedLines) return;
                _outgoing.Enqueue(JsonWriter.Write(message));
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>The next message from the app, on the game thread.</summary>
        public Dictionary<string, object> Receive()
        {
            lock (_lock)
            {
                while (_incoming.Count > 0)
                {
                    var next = _incoming.Dequeue();
                    if (next.Key == _connection) return next.Value;
                }
                return null;
            }
        }

        private static void Background(ThreadStart work, string name)
        {
            new Thread(work) { IsBackground = true, Name = name }.Start();
        }

        private void Accept()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }
                client.NoDelay = true;
                Background(() => Serve(client), "Rulix app");
            }
        }

        private void Serve(TcpClient client)
        {
            int id = 0;
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    // Strangers get little time and little room to say hello.
                    stream.ReadTimeout = 5000;
                    var reader = new LineReader(stream);
                    var hello = MiniJson.AsObject(MiniJson.Parse(reader.ReadLine(1024)));
                    if (MiniJson.Str(MiniJson.Field(hello, "token")) != _token) return;
                    stream.ReadTimeout = Timeout.Infinite;
                    lock (_lock)
                    {
                        // The newest app wins, for example after a restart.
                        id = ++_connection;
                        _connected = true;
                        _outgoing.Clear();
                        _incoming.Clear();
                        _incoming.Enqueue(new KeyValuePair<int, Dictionary<string, object>>(id, JsonWriter.Obj("type", "hello")));
                        Monitor.PulseAll(_lock);
                    }
                    Background(() => Write(client, stream, id), "Rulix app writer");
                    while (true)
                    {
                        var line = reader.ReadLine(MaxLine);
                        if (line == null) return;
                        var message = MiniJson.AsObject(MiniJson.Parse(line));
                        if (message == null) continue;
                        lock (_lock)
                        {
                            if (id != _connection) return;
                            _incoming.Enqueue(new KeyValuePair<int, Dictionary<string, object>>(id, message));
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is ObjectDisposedException || e is SocketException)
            {
            }
            finally
            {
                lock (_lock)
                {
                    if (id != 0 && id == _connection) _connected = false;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        private void Write(TcpClient client, NetworkStream stream, int id)
        {
            try
            {
                while (true)
                {
                    string line;
                    lock (_lock)
                    {
                        while (_connected && id == _connection && _outgoing.Count == 0) Monitor.Wait(_lock);
                        if (!_connected || id != _connection) break;
                        line = _outgoing.Dequeue();
                    }
                    var bytes = Encoding.UTF8.GetBytes(line + "\n");
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException)
            {
            }
            client.Close();
        }

        private sealed class LineReader
        {
            private readonly Stream _stream;
            private readonly byte[] _buffer = new byte[16384];
            private int _start, _end;

            public LineReader(Stream stream) { _stream = stream; }

            public string ReadLine(int limit)
            {
                var line = new MemoryStream();
                while (true)
                {
                    if (_start == _end)
                    {
                        _start = 0;
                        _end = _stream.Read(_buffer, 0, _buffer.Length);
                        if (_end == 0) return null;
                    }
                    int newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                    int stop = newline < 0 ? _end : newline;
                    line.Write(_buffer, _start, stop - _start);
                    if (line.Length > limit) throw new IOException("line too long");
                    _start = newline < 0 ? _end : newline + 1;
                    if (newline >= 0) return Encoding.UTF8.GetString(line.ToArray());
                }
            }
        }
    }
}
