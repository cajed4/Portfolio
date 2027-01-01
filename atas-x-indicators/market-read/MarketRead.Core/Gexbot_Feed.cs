// Market Read — piece 1: gamma levels. Same Gexbot endpoint and parsing as Acceptance vs Denial
// (/{ticker}/classic/{zero|one|full}, Bearer key). NDX and QQQ are kept as separate levels.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MarketRead.Core
{
    public enum Gex_Expiry_Choice { Zero, Next_Expiry, Full }
    public enum Gex_Wall_Choice { Volume, Open_Interest }

    public class Gex_Snapshot
    {
        public decimal Zero_Gamma, Call_Wall_Volume, Put_Wall_Volume, Call_Wall_Oi, Put_Wall_Oi, Spot;
        public DateTime Received_Utc = DateTime.MinValue;
        public DateTime First_Live_Utc = DateTime.MinValue;
        public string Status = "";

        public void Reset()
        {
            Zero_Gamma = Call_Wall_Volume = Put_Wall_Volume = Call_Wall_Oi = Put_Wall_Oi = Spot = 0;
            Received_Utc = DateTime.MinValue;
            First_Live_Utc = DateTime.MinValue;
        }

        /// <summary>Reads one Gexbot "classic" response. Returns false if the body isn't usable JSON.</summary>
        public bool Read_From_Json(string json_body, DateTime received_utc)
        {
            try
            {
                using var document = JsonDocument.Parse(json_body);
                var root = document.RootElement;
                decimal Number(params string[] names)
                {
                    foreach (var name in names)
                        if (root.TryGetProperty(name, out var element))
                        {
                            if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var number)) return number;
                            if (element.ValueKind == JsonValueKind.String && decimal.TryParse(element.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)) return parsed;
                        }
                    return 0;
                }
                Zero_Gamma = Number("zero_gamma");
                Call_Wall_Volume = Number("major_pos_vol");
                Put_Wall_Volume = Number("major_neg_vol");
                Call_Wall_Oi = Number("major_pos_oi");
                Put_Wall_Oi = Number("major_neg_oi");
                Spot = Number("spot", "price", "last");
                Received_Utc = received_utc;
                if (First_Live_Utc == DateTime.MinValue && Zero_Gamma > 0) First_Live_Utc = received_utc;
                return true;
            }
            catch { return false; }
        }
    }

    public class Gexbot_Feed : IDisposable
    {
        private static readonly HttpClient Gex_Http = Create_Gex_Http();
        private static HttpClient Create_Gex_Http()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MarketRead/1.0");
            return client;
        }

        private readonly object _gex_lock = new object();
        private Timer _gex_timer;
        private int _gex_busy;

        public readonly Gex_Snapshot Snapshot_A = new Gex_Snapshot();
        public readonly Gex_Snapshot Snapshot_B = new Gex_Snapshot();

        public string Api_Key = "";
        public string Ticker_A = "NQ_NDX";
        public string Ticker_B = "QQQ";
        public bool Use_Ticker_B = true;
        public Gex_Expiry_Choice Expiry = Gex_Expiry_Choice.Zero;
        public Gex_Wall_Choice Walls_By = Gex_Wall_Choice.Volume;
        public int Refresh_Seconds = 30;
        public int Stale_After_Minutes = 10;

        public bool Is_Running => _gex_timer != null;

        public void Start()
        {
            Stop();
            lock (_gex_lock) { Snapshot_A.Reset(); Snapshot_B.Reset(); }
            if (string.IsNullOrWhiteSpace(Api_Key)) { Snapshot_A.Status = "enter your Gexbot API key (settings 03)"; Snapshot_B.Status = ""; return; }
            Snapshot_A.Status = "connecting…";
            Snapshot_B.Status = Use_Ticker_B ? "connecting…" : "";
            _gex_timer = new Timer(_ => { _ = Poll_Async(); }, null, TimeSpan.Zero, TimeSpan.FromSeconds(Math.Max(5, Refresh_Seconds)));
        }

        public void Stop()
        {
            _gex_timer?.Dispose();
            _gex_timer = null;
        }

        public void Dispose() => Stop();

        private async Task Poll_Async()
        {
            if (Interlocked.Exchange(ref _gex_busy, 1) == 1) return;
            try
            {
                Snapshot_A.Status = await Fetch_Async(Ticker_A, Snapshot_A).ConfigureAwait(false);
                if (Use_Ticker_B && !string.IsNullOrWhiteSpace(Ticker_B))
                    Snapshot_B.Status = await Fetch_Async(Ticker_B, Snapshot_B).ConfigureAwait(false);
            }
            finally { Interlocked.Exchange(ref _gex_busy, 0); }
        }

        private async Task<string> Fetch_Async(string ticker, Gex_Snapshot snapshot)
        {
            try
            {
                string period = Expiry == Gex_Expiry_Choice.Full ? "full" : Expiry == Gex_Expiry_Choice.Next_Expiry ? "one" : "zero";
                var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.gexbot.com/{ticker}/classic/{period}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Api_Key);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await Gex_Http.SendAsync(request).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                int status_code = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                    return $"HTTP {status_code}" + (status_code == 401 || status_code == 403 ? " (check API key / plan)" : "");
                bool parsed_ok;
                lock (_gex_lock) parsed_ok = snapshot.Read_From_Json(body, DateTime.UtcNow);
                if (!parsed_ok) return "unreadable response";
                return snapshot.Zero_Gamma > 0 ? "ok" : "connected, no zero gamma in response";
            }
            catch (Exception error) { return "error: " + error.GetType().Name; }
        }

        public static string Short_Ticker(string ticker) => (ticker ?? "").Replace("NQ_NDX", "NDX").Replace("ES_SPX", "SPX");

        /// <summary>Ratio from the source's prices to this chart (QQQ → NQ); 1 when they already match.</summary>
        public static decimal Ratio_To_Chart(Gex_Snapshot snapshot, decimal chart_close)
        {
            if (snapshot.Spot <= 0 || chart_close <= 0) return 1m;
            decimal ratio = chart_close / snapshot.Spot;
            return Math.Abs(ratio - 1m) < 0.01m ? 1m : ratio;
        }

        /// <summary>Gamma only counts on bars from after it loaded, and only while it's fresh, so replays aren't
        /// painted with today's walls.</summary>
        public bool Is_Live_For(Gex_Snapshot snapshot, DateTime bar_time_utc, DateTime now_utc) =>
            Is_Running && snapshot.Zero_Gamma > 0
            && now_utc - snapshot.Received_Utc < TimeSpan.FromMinutes(Stale_After_Minutes)
            && bar_time_utc >= snapshot.First_Live_Utc.AddMinutes(-1);

        public List<Market_Level> Levels_For(DateTime bar_time_utc, decimal chart_close, DateTime now_utc)
        {
            var levels = new List<Market_Level>();
            lock (_gex_lock)
            {
                void Add_Source(string ticker, Gex_Snapshot snapshot)
                {
                    if (!Is_Live_For(snapshot, bar_time_utc, now_utc)) return;
                    string prefix = Short_Ticker(ticker);
                    decimal ratio = Ratio_To_Chart(snapshot, chart_close);
                    decimal call_wall = Walls_By == Gex_Wall_Choice.Volume ? snapshot.Call_Wall_Volume : snapshot.Call_Wall_Oi;
                    decimal put_wall = Walls_By == Gex_Wall_Choice.Volume ? snapshot.Put_Wall_Volume : snapshot.Put_Wall_Oi;
                    if (call_wall > 0) levels.Add(new Market_Level { Name = prefix + " call wall", Group = "Gamma", Kind = Level_Kind.Gamma_Wall, Price = call_wall * ratio, Is_Gamma_Wall = true, Gamma_Source = prefix });
                    if (put_wall > 0) levels.Add(new Market_Level { Name = prefix + " put wall", Group = "Gamma", Kind = Level_Kind.Gamma_Wall, Price = put_wall * ratio, Is_Gamma_Wall = true, Gamma_Source = prefix });
                    levels.Add(new Market_Level { Name = prefix + " gamma flip", Group = "Gamma", Kind = Level_Kind.Gamma_Flip, Price = snapshot.Zero_Gamma * ratio, Gamma_Source = prefix });
                }
                Add_Source(Ticker_A, Snapshot_A);
                if (Use_Ticker_B) Add_Source(Ticker_B, Snapshot_B);
            }
            return levels;
        }

        /// <summary>The flip used for the gamma regime: NDX first, then QQQ, then the manual value (0 = none).</summary>
        public decimal Effective_Gamma_Flip(DateTime bar_time_utc, decimal chart_close, DateTime now_utc, decimal manual_gamma_flip)
        {
            lock (_gex_lock)
            {
                if (Is_Live_For(Snapshot_A, bar_time_utc, now_utc)) return Snapshot_A.Zero_Gamma * Ratio_To_Chart(Snapshot_A, chart_close);
                if (Use_Ticker_B && Is_Live_For(Snapshot_B, bar_time_utc, now_utc)) return Snapshot_B.Zero_Gamma * Ratio_To_Chart(Snapshot_B, chart_close);
            }
            return manual_gamma_flip;
        }
    }
}
