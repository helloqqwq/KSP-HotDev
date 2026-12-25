using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace KspHotDev.Loader
{
    internal sealed class CommandRequest
    {
        public readonly string Line;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public string Response;

        public CommandRequest(string line)
        {
            Line = line;
        }
    }

    /// <summary>
    /// Loopback-only, one-command-per-connection TCP control endpoint.
    /// Network threads never touch Unity APIs; work is marshalled to KSP's main thread.
    /// </summary>
    internal sealed class ControlServer : IDisposable
    {
        private readonly ConcurrentQueue<CommandRequest> _requests;
        private readonly Action<string> _logError;
        private readonly TcpListener _listener;
        private readonly Thread _acceptThread;
        private volatile bool _running;

        public int Port { get; private set; }

        public ControlServer(ConcurrentQueue<CommandRequest> requests, int port, Action<string> logError)
        {
            _requests = requests;
            _logError = logError;
            Port = port;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "KspHotDev.ControlServer";
        }

        public void Start()
        {
            _listener.Start();
            _running = true;
            _acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch (SocketException)
                {
                    if (!_running)
                    {
                        break;
                    }
                    Thread.Sleep(50);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception e)
                {
                    if (_running)
                    {
                        _logError("control server accept error: " + e.Message);
                    }
                    Thread.Sleep(100);
                }
            }
        }

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;

                    NetworkStream stream = client.GetStream();
                    UTF8Encoding encoding = new UTF8Encoding(false);

                    using (StreamReader reader = new StreamReader(stream, encoding, false, 4096, true))
                    using (StreamWriter writer = new StreamWriter(stream, encoding, 4096, true))
                    {
                        writer.NewLine = "\n";
                        string line = reader.ReadLine();
                        string response;
                        if (string.IsNullOrEmpty(line))
                        {
                            response = "ERR empty command";
                        }
                        else if (line.Length > 8192)
                        {
                            response = "ERR command too long";
                        }
                        else
                        {
                            CommandRequest request = new CommandRequest(line.Trim());
                            _requests.Enqueue(request);
                            if (!request.Done.Wait(60000))
                            {
                                response = "ERR timeout waiting for KSP main thread";
                            }
                            else
                            {
                                response = request.Response ?? "ERR empty response";
                            }
                        }

                        writer.WriteLine(Sanitize(response, 60000));
                        writer.Flush();
                    }
                }
            }
            catch (Exception e)
            {
                if (_running)
                {
                    _logError("control client error: " + e.Message);
                }
            }
        }

        internal static string Sanitize(string value, int maxLength)
        {
            if (value == null)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(Math.Min(value.Length, maxLength));
            for (int i = 0; i < value.Length && builder.Length < maxLength; i++)
            {
                char c = value[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    if (builder.Length > 0 && builder[builder.Length - 1] != ' ')
                    {
                        builder.Append(' ');
                    }
                }
                else if (!char.IsControl(c))
                {
                    builder.Append(c);
                }
            }
            return builder.ToString();
        }

        public void Dispose()
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            try
            {
                _listener.Stop();
            }
            catch
            {
                // Shutdown path.
            }

            try
            {
                if (_acceptThread != null && _acceptThread.IsAlive)
                {
                    _acceptThread.Join(1000);
                }
            }
            catch
            {
                // Shutdown path.
            }
        }
    }
}
