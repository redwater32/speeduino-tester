using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TesterSpeeduino
{
    /// <summary>Kanał testera. Kolejność na liście musi być taka jak ChannelId w szkicu.</summary>
    public sealed class ChannelSpec
    {
        public readonly string Key;
        public readonly string Title;
        public readonly string Unit;
        public readonly decimal Min;
        public readonly decimal Max;
        public readonly decimal Step;
        public readonly int Decimals;
        public readonly bool Analog;

        private ChannelSpec(string key, string title, string unit, decimal min, decimal max,
            decimal step, int decimals, bool analog)
        {
            Key = key;
            Title = title;
            Unit = unit;
            Min = min;
            Max = max;
            Step = step;
            Decimals = decimals;
            Analog = analog;
        }

        public static readonly ChannelSpec[] All =
        {
            new ChannelSpec("rpm", "Obroty", "obr/min", 0m, 12000m, 50m, 0, false),
            new ChannelSpec("tps", "Przepustnica (TPS)", "%", 0m, 100m, 1m, 1, true),
            new ChannelSpec("map", "Ciśnienie (MAP)", "kPa", 10m, 260m, 1m, 0, true),
            new ChannelSpec("clt", "Temp. cieczy (CLT)", "°C", -40m, 140m, 1m, 0, true),
            new ChannelSpec("iat", "Temp. powietrza (IAT)", "°C", -40m, 140m, 1m, 0, true),
            new ChannelSpec("afr", "AFR 1", "AFR", 7.35m, 22.39m, 0.1m, 2, true),
            new ChannelSpec("afr2", "AFR 2", "AFR", 7.35m, 22.39m, 0.1m, 2, true),
            new ChannelSpec("fuel", "Ciśnienie paliwa", "bar", 0m, 10m, 0.1m, 1, true),
            new ChannelSpec("oil", "Ciśnienie oleju", "bar", 0m, 10m, 0.1m, 1, true),
            new ChannelSpec("vss", "Prędkość (VSS)", "km/h", 0m, 300m, 1m, 0, false),
            new ChannelSpec("eth", "Etanol (flex)", "%", 0m, 130m, 1m, 0, false),
            new ChannelSpec("ftemp", "Temp. paliwa (flex)", "°C", -40m, 125m, 1m, 0, false),
            new ChannelSpec("cam1", "Wałek 1 (VVT)", "° wału", -60m, 60m, 1m, 0, false),
            new ChannelSpec("cam2", "Wałek 2 (VVT)", "° wału", -60m, 60m, 1m, 0, false),
        };
    }

    /// <summary>Stan testera odczytany z linii "#D 1 ...", którą zwraca komenda "dane".</summary>
    public sealed class TesterState
    {
        public const string Prefix = "#D 1 ";
        private const int AnalogCount = 8;

        public double ActualRpm;
        public double MaxRpm;
        public bool Demo;
        public int PotMask;
        public int SweepMask;
        public int OverrideMask;
        public int ClippedMask;
        public int SwitchMask;
        public int Teeth;
        public int Missing;
        public int CamType;
        public bool OnCam;
        public bool Inverted;
        public double TesterVcc;
        public double EcuVcc;
        public double NtcSeriesOhm;
        public double[] Values;
        public double[] Volts;

        /// <summary>Numer ostatniej komendy uwzględnionej w stanie, -1 gdy kolejka nie była pusta.</summary>
        public int Version = -1;

        /// <summary>Numer ostatniej komendy wysłanej do kolejki w chwili odczytu stanu.</summary>
        public int QueuedVersion;

        public static TesterState Parse(string line)
        {
            if (!line.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return null;
            }
            string[] fields = line.Substring(Prefix.Length)
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int channelCount = ChannelSpec.All.Length;
            const int fixedCount = 16;
            if (fields.Length != fixedCount + channelCount + AnalogCount)
            {
                return null;
            }
            double[] numbers = new double[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]))
                {
                    return null;
                }
            }

            TesterState state = new TesterState();
            state.ActualRpm = numbers[0];
            state.MaxRpm = numbers[1];
            state.Demo = numbers[2] > 0;
            state.PotMask = (int)numbers[3];
            state.SweepMask = (int)numbers[4];
            state.OverrideMask = (int)numbers[5];
            state.ClippedMask = (int)numbers[6];
            state.SwitchMask = (int)numbers[7];
            state.Teeth = (int)numbers[8];
            state.Missing = (int)numbers[9];
            state.CamType = (int)numbers[10];
            state.OnCam = numbers[11] > 0;
            state.Inverted = numbers[12] > 0;
            state.TesterVcc = numbers[13];
            state.EcuVcc = numbers[14];
            state.NtcSeriesOhm = numbers[15];
            state.Values = new double[channelCount];
            Array.Copy(numbers, fixedCount, state.Values, 0, channelCount);
            // Kanały analogowe zajmują pozycje 1..8 (tps..oil).
            state.Volts = new double[channelCount];
            Array.Copy(numbers, fixedCount + channelCount, state.Volts, 1, AnalogCount);
            return state;
        }
    }

    /// <summary>Połączenie z testerem: port COM albo "tcp:host:port" (symulator).</summary>
    internal sealed class Link : IDisposable
    {
        private readonly SerialPort serial;
        private readonly TcpClient tcp;

        public Link(string address)
        {
            if (address.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = address.Split(':');
                tcp = new TcpClient(parts[1], int.Parse(parts[2], CultureInfo.InvariantCulture));
                tcp.NoDelay = true;
                return;
            }
            serial = new SerialPort(address, 115200, Parity.None, 8, StopBits.One);
            serial.WriteTimeout = 1000;
            // Bez DTR większość płytek Mega nie resetuje się przy łączeniu.
            serial.DtrEnable = false;
            serial.RtsEnable = false;
            serial.Open();
        }

        public void Write(string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            if (serial != null)
            {
                serial.Write(bytes, 0, bytes.Length);
            }
            else
            {
                tcp.GetStream().Write(bytes, 0, bytes.Length);
            }
        }

        public string ReadAvailable()
        {
            byte[] buffer = new byte[4096];
            int count = 0;
            if (serial != null)
            {
                if (serial.BytesToRead > 0)
                {
                    count = serial.Read(buffer, 0, buffer.Length);
                }
            }
            else
            {
                if (tcp.Client.Poll(0, SelectMode.SelectRead) && tcp.Available == 0)
                {
                    throw new InvalidOperationException("połączenie zamknięte");
                }
                if (tcp.Available > 0)
                {
                    count = tcp.GetStream().Read(buffer, 0, buffer.Length);
                }
            }
            return Encoding.ASCII.GetString(buffer, 0, count);
        }

        public void Dispose()
        {
            try
            {
                if (serial != null)
                {
                    serial.Dispose();
                }
                if (tcp != null)
                {
                    tcp.Close();
                }
            }
            catch (Exception)
            {
                // Port mógł zniknąć razem z odłączonym kablem USB.
            }
        }
    }

    /// <summary>
    /// Wysyła komendy pojedynczo i czeka na "OK" albo "BLAD", bo bufor odbiorczy Mega ma
    /// tylko 64 bajty. Nowsza wartość tego samego kanału zastępuje starszą w kolejce.
    /// </summary>
    public sealed class TesterClient : IDisposable
    {
        private const int PollIntervalMs = 200;
        private const int ReplyTimeoutMs = 2000;
        private const int ConnectTimeoutMs = 8000;
        private const int MaxFailures = 3;

        private sealed class Pending
        {
            public string Key;
            public string Command;
        }

        private readonly SynchronizationContext context;
        private readonly string address;
        private readonly object gate = new object();
        private readonly List<Pending> queue = new List<Pending>();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly StringBuilder received = new StringBuilder();
        private readonly Thread worker;
        private string activeKey;
        private int version;
        private readonly Dictionary<string, int> lastSent = new Dictionary<string, int>();
        private volatile bool stopping;

        public event Action Connected;
        public event Action<TesterState> StateReceived;
        public event Action<string> LineLogged;
        public event Action<string> Disconnected;

        public TesterClient(string address, SynchronizationContext context)
        {
            this.address = address;
            this.context = context;
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Name = "TesterClient";
        }

        public void Start()
        {
            worker.Start();
        }

        public void Send(string command, string key)
        {
            lock (gate)
            {
                Pending existing = key == null ? null : queue.Find(item => item.Key == key);
                if (existing != null)
                {
                    // Na koniec kolejki, żeby zachować kolejność względem innych komend.
                    queue.Remove(existing);
                }
                queue.Add(new Pending { Key = key, Command = command });
                version++;
                if (key != null)
                {
                    lastSent[key] = version;
                }
            }
            wake.Set();
        }

        /// <summary>Zatrzymanie silnika: przed wszystkim, co czeka w kolejce.</summary>
        public void SendStop()
        {
            lock (gate)
            {
                queue.Clear();
                queue.Add(new Pending { Key = "rpm", Command = "off" });
                version++;
            }
            wake.Set();
        }

        /// <summary>Czy stan pochodzi sprzed ostatniej komendy dla tego kanału.</summary>
        public bool IsPending(string key, TesterState state)
        {
            lock (gate)
            {
                int sent;
                return activeKey == key || queue.Exists(item => item.Key == key)
                    || lastSent.TryGetValue(key, out sent) && sent > state.QueuedVersion;
            }
        }

        /// <summary>Czy stan odczytano już po wykonaniu wszystkich wysłanych komend.</summary>
        public bool IsCurrent(TesterState state)
        {
            lock (gate)
            {
                return state.Version == version;
            }
        }

        public bool WaitUntilIdle(int timeoutMs)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                lock (gate)
                {
                    if (queue.Count == 0 && activeKey == null)
                    {
                        return true;
                    }
                }
                Thread.Sleep(10);
            }
            return false;
        }

        public void Dispose()
        {
            stopping = true;
            wake.Set();
            if (worker.IsAlive && Thread.CurrentThread != worker)
            {
                worker.Join(3000);
            }
        }

        private void Run()
        {
            string reason = null;
            try
            {
                using (Link link = new Link(address))
                {
                    WaitForTester(link);
                    if (!stopping)
                    {
                        Post(() => Raise(Connected));
                        Communicate(link);
                    }
                }
            }
            catch (Exception error)
            {
                reason = error.Message;
            }
            if (!stopping)
            {
                Post(() => Raise(Disconnected, reason));
            }
        }

        private void WaitForTester(Link link)
        {
            Stopwatch clock = Stopwatch.StartNew();
            link.Write("\n");
            while (!stopping && clock.ElapsedMilliseconds < ConnectTimeoutMs)
            {
                List<string> lines;
                bool? accepted = Exchange(link, "dane", 700, out lines);
                if (accepted == true && lines.Exists(line => TesterState.Parse(line) != null))
                {
                    return;
                }
                if (accepted == false || lines.Exists(line => line.StartsWith("#D ", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException(
                        "Tester odpowiada, ale ma inną wersję szkicu. Wgraj aktualny speeduino_tester.ino.");
                }
            }
            if (!stopping)
            {
                throw new TimeoutException(
                    "Brak odpowiedzi. Sprawdź port i czy na płytce jest wgrany speeduino_tester.ino.");
            }
        }

        private void Communicate(Link link)
        {
            Stopwatch sincePoll = Stopwatch.StartNew();
            bool pollNow = true;
            int failures = 0;
            while (true)
            {
                // Odczyt stanu ma pierwszeństwo co 200 ms, także gdy suwak stale dokłada komendy.
                bool pollDue = pollNow || sincePoll.ElapsedMilliseconds >= PollIntervalMs;
                Pending next = null;
                int pollVersion;
                int queuedVersion;
                lock (gate)
                {
                    if (stopping && queue.Count == 0)
                    {
                        return;
                    }
                    queuedVersion = version;
                    pollVersion = queue.Count == 0 ? version : -1;
                    if (!pollDue && queue.Count > 0)
                    {
                        next = queue[0];
                        queue.RemoveAt(0);
                        activeKey = next.Key ?? "";
                    }
                }

                if (next == null && !pollDue)
                {
                    wake.WaitOne(20);
                    continue;
                }

                string command = next == null ? "dane" : next.Command;
                List<string> lines;
                bool? accepted = Exchange(link, command, ReplyTimeoutMs, out lines);
                if (next == null)
                {
                    pollNow = false;
                    sincePoll.Restart();
                    foreach (string line in lines)
                    {
                        TesterState state = TesterState.Parse(line);
                        if (state != null)
                        {
                            state.Version = pollVersion;
                            state.QueuedVersion = queuedVersion;
                            Post(() => Raise(StateReceived, state));
                        }
                    }
                }
                else
                {
                    lock (gate)
                    {
                        activeKey = null;
                    }
                    Log("> " + command);
                    foreach (string line in lines)
                    {
                        Log(line);
                    }
                    if (accepted == null)
                    {
                        Log("(brak odpowiedzi)");
                    }
                }

                failures = accepted == null ? failures + 1 : 0;
                if (failures >= MaxFailures)
                {
                    throw new TimeoutException("Tester przestał odpowiadać.");
                }
            }
        }

        /// <returns>true = OK, false = BLAD, null = brak odpowiedzi.</returns>
        private bool? Exchange(Link link, string command, int timeoutMs, out List<string> lines)
        {
            lines = new List<string>();
            link.ReadAvailable();
            received.Length = 0;
            link.Write(command + "\n");

            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                string chunk = link.ReadAvailable();
                if (chunk.Length == 0)
                {
                    Thread.Sleep(1);
                    continue;
                }
                received.Append(chunk);
                string text = received.ToString();
                int end;
                while ((end = text.IndexOf('\n')) >= 0)
                {
                    string line = text.Substring(0, end).Trim();
                    text = text.Substring(end + 1);
                    if (line == "OK")
                    {
                        return true;
                    }
                    if (line.Length > 0)
                    {
                        lines.Add(line);
                    }
                    if (line.StartsWith("BLAD", StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                received.Length = 0;
                received.Append(text);
            }
            return null;
        }

        private void Log(string line)
        {
            Post(() => Raise(LineLogged, line));
        }

        private void Post(Action action)
        {
            context.Post(unused => action(), null);
        }

        private static void Raise(Action handler)
        {
            if (handler != null)
            {
                handler();
            }
        }

        private static void Raise<T>(Action<T> handler, T value)
        {
            if (handler != null)
            {
                handler(value);
            }
        }
    }
}
